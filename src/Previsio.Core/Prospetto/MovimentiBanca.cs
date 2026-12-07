using System.Security.Cryptography;
using System.Text;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Totale dei movimenti bancari di un tipo (TipoInterno dell'import movimenti) dal 1° gennaio alla data.
/// entrate e uscite positive; tipo vuoto = movimenti non ancora classificati.</summary>
public sealed record TotaleTipo(string? tipo, decimal entrate, decimal uscite, int movimenti);

/// <summary>Importi di un giorno (data operazione) per tipo; entrate e uscite positive, tipo vuoto = non classificati.</summary>
public sealed record GiornoTipo(DateTime? data, string? tipo, decimal entrate, decimal uscite, int movimenti);

/// <summary>Invio dello script import-movimenti: importi giorno per giorno e per tipo. Un giorno inviato di nuovo sostituisce quello di prima
/// (nessun doppione); lo script rimanda gli ultimi giorni, così prende anche i tipi corretti a mano.</summary>
public sealed record InvioMovimenti(List<GiornoTipo>? giorni);

/// <summary>A quale voce del prospetto va un tipo di movimento. escluso = non conta (es. giroconti).</summary>
public sealed record CollegamentoMovimento(string tipo, string? codice, bool escluso);

public sealed record SalvaCollegamentiMovimenti(List<CollegamentoMovimento>? collegamenti);

/// <summary>Esito dell'abbinamento: importi per voce da scrivere in prospetto.Consuntivi e cosa è rimasto fuori.</summary>
public sealed record EsitoMovimenti(List<ImportoReale> importi, List<string> nonAbbinati, List<string> esclusi, int nonClassificati, decimal nonClassificatiUscite);

public sealed record UltimoInvio(int id, DateTime ricevutoIl, DateTime dal, DateTime al, int movimenti, string? nonAbbinati);

/// <summary>
/// Andamento reale alimentato dall'import giornaliero dei movimenti bancari (script esterno Import-Movimenti.ps1).
/// Lo script manda ogni mattina gli importi giorno per giorno e per tipo (prospetto.MovimentiGiorno, un giorno rimandato sostituisce il precedente);
/// qui i totali dal 1° gennaio si abbinano alle voci del prospetto e si salvano come rilevazione dell'ultimo giorno (prospetto.Consuntivi). Abbinamento: collegamento salvato, altrimenti la voce con lo
/// stesso codice (i codici del prospetto vengono dalla stessa classificazione), con poche eccezioni predefinite.
/// </summary>
public static class MovimentiBanca
{
    public const string Utente = "import movimenti";

    /// <summary>Tipi che di norma non sono né incassi né uscite: GI giroconti tra banche dell'azienda;
    /// SBF: anticipi e presentazioni della banca, già contati dai tipi del gestionale (ANT-*).</summary>
    public static readonly IReadOnlySet<string> EsclusiPredefiniti = new HashSet<string> { "GI", "SBF" };

    /// <summary>Tipi che hanno un codice diverso dalla voce del prospetto.</summary>
    public static readonly IReadOnlyDictionary<string, string> Alias = new Dictionary<string, string> { ["SPEDIZIONI"] = "SPEDIZ", ["COMP"] = "COMM" };

    /// <summary>
    /// Abbinamento predefinito per nome della voce (i codici delle voci vengono dal file dei dati e non sono noti qui).
    /// Ogni regola: parole che devono iniziare una parola del nome della voce, "-parola" = non deve esserci. Si prova in ordine;
    /// tra più voci che vanno bene vince quella col nome più corto. Indicato da silvia il 06–07/12/2026.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> PerNome = new Dictionary<string, string[]>
    {
        ["ANT-IRIS"] = ["iris -integrativ"],
        ["VITUMA"] = ["vituma"],
        ["ANT-WHS"] = ["anticip canon whs"],
        ["INT-WHS"] = ["integrativ -iris"],
        ["ANT-SDD"] = ["anticip ordinar"],
        ["ANT-MANUALI"] = ["manual"],
        ["ZAL"] = ["zal"],
        ["INT-IRIS"] = ["integrativ iris"],
        ["SDD"] = ["sdd ordinar -anticip", "incass sdd -anticip"],
        ["SDD-DETRATTI"] = ["sdd ordinar -anticip", "incass sdd -anticip"],
        ["INSOLUTI"] = ["insolut"],
        ["PDR-RIMBORSI"] = ["rimbors"],
        ["ENO"] = ["bonific"],
        ["BONIFICI"] = ["bonific"],
        ["BONIFICI TERMINAZIONE"] = ["bonific"],
        ["COMP"] = ["competenz", "commission"],
        ["COMM"] = ["competenz", "commission"],
        ["ALT"] = ["gestione -straordinar"],
        ["FO HW"] = ["fo hw"],
        ["RATA"] = ["rate mutu"],
        ["NUOVIFIN"] = ["nuov finanziament"],
    };

    static string[] Parole(string nome) =>
        new string(nome.Normalize(NormalizationForm.FormD).Where(ch => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Select(ch => char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Voce (foglia) il cui nome va bene per la regola, o null.</summary>
    public static Voce? VocePerNome(string regola, IEnumerable<Voce> foglie)
    {
        var w = regola.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var si = w.Where(x => x[0] != '-').ToList();
        var no = w.Where(x => x[0] == '-').Select(x => x[1..]).ToList();
        return foglie.Where(v =>
        {
            var p = Parole(v.nome);
            return si.All(x => p.Any(t => t.StartsWith(x))) && !no.Any(x => p.Any(t => t.StartsWith(x)));
        }).OrderBy(v => v.nome.Length).ThenBy(v => v.ordine).FirstOrDefault();
    }

    static string Norm(string? t) => (t ?? "").Trim().ToUpperInvariant();

    /// <summary>Collegamento che vale per un tipo: quello salvato, altrimenti il predefinito: escluso (GI, SBF), voce con lo stesso codice (o alias),
    /// voce trovata per nome (<see cref="PerNome"/>); codice null se nessuna voce.</summary>
    public static CollegamentoMovimento Effettivo(string tipo, IReadOnlyList<Voce> voci, IReadOnlyList<CollegamentoMovimento> salvati)
    {
        var t = Norm(tipo);
        if (salvati.FirstOrDefault(s => Norm(s.tipo) == t) is { } s) return s with { tipo = t };
        if (EsclusiPredefiniti.Contains(t)) return new(t, null, true);
        var foglie = voci.Where(v => v.tipo != ProspettoFinanziario.Aggregato).ToList();
        var cod = Alias.GetValueOrDefault(t, t);
        var foglia = foglie.FirstOrDefault(v => string.Equals(v.codice, cod, StringComparison.OrdinalIgnoreCase));
        if (foglia is null && PerNome.TryGetValue(t, out var regole))
            foreach (var r in regole)
                if ((foglia = VocePerNome(r, foglie)) is not null) break;
        return new(t, foglia?.codice, false);
    }

    /// <summary>
    /// Importo per voce: incassi = entrate − uscite, uscite operative e rettifiche degli incassi = uscite − entrate (positivi, minimo 0),
    /// gestione straordinaria = entrate − uscite con il segno. Più tipi sulla stessa voce si sommano.
    /// </summary>
    public static EsitoMovimenti Abbina(IReadOnlyList<Voce> voci, IReadOnlyList<CollegamentoMovimento> salvati, IReadOnlyList<TotaleTipo> totali)
    {
        var foglie = voci.Where(v => v.tipo != ProspettoFinanziario.Aggregato).ToDictionary(v => v.codice);
        var netto = new Dictionary<string, decimal>();
        var nonAbbinati = new List<string>();
        var esclusi = new List<string>();
        int nc = 0; decimal ncU = 0;
        foreach (var x in totali)
        {
            var t = Norm(x.tipo);
            if (t.Length == 0) { nc += x.movimenti; ncU += x.uscite; continue; }
            var c = Effettivo(t, voci, salvati);
            if (c.escluso) { esclusi.Add(t); continue; }
            if (c.codice is null || !foglie.ContainsKey(c.codice)) { nonAbbinati.Add(t); continue; }
            netto[c.codice] = netto.GetValueOrDefault(c.codice) + x.entrate - x.uscite;
        }
        var importi = netto.Select(kv =>
        {
            var s = foglie[kv.Key].sezione;
            var v = s == ProspettoFinanziario.Uscite || Rettifica(foglie[kv.Key]) ? -kv.Value : kv.Value;
            if (s != ProspettoFinanziario.Straordinari) v = Math.Max(0m, v);
            return new ImportoReale(kv.Key, Math.Round(v, 2));
        }).OrderBy(i => foglie[i.codice].ordine).ToList();
        return new(importi, nonAbbinati.Distinct().ToList(), esclusi.Distinct().ToList(), nc, Math.Round(ncU, 2));
    }

    /// <summary>Rettifica degli incassi: voce di incasso con valore negativo (insoluti, richiami, rimborsi a clienti).
    /// L'importo reale è la parte in uscita, positivo; nella pagina si sottrae dagli incassi.</summary>
    public static bool Rettifica(Voce v) => v.sezione == ProspettoFinanziario.Incassi && v.valoreBase < 0;

    /// <summary>Anni in cui si possono salvare rilevazioni: l'anno prima del prospetto (base, es. 2026) e gli anni del prospetto.</summary>
    public static List<short> AnniRilevazione(Scenario s) =>
        Enumerable.Range(s.annoBase - 1, s.annoFine - s.annoBase + 2).Select(a => (short)a).ToList();

    public static string? Valida(InvioMovimenti req, IReadOnlyList<short> anni, DateTime oggi)
    {
        var g = req.giorni ?? [];
        if (g.Count is 0 or > 20000) return "Servono da 1 a 20.000 righe (giorno e tipo).";
        foreach (var x in g)
        {
            if (x.data is not { } d) return "Manca la data in una riga.";
            if (!anni.Contains((short)d.Year)) return $"Le date devono cadere tra il {anni[0]} e il {anni[^1]} ({d:dd/MM/yyyy}).";
            if (d.Date > oggi.Date.AddDays(1)) return $"Data nel futuro ({d:dd/MM/yyyy}).";
            if ((x.tipo ?? "").Trim().Length > 30) return "Tipo troppo lungo (massimo 30 caratteri).";
            if (x.entrate < 0 || x.uscite < 0) return $"Entrate e uscite vanno positive ({x.tipo}, {d:dd/MM/yyyy}).";
            if (x.entrate >= 1_000_000_000_000m || x.uscite >= 1_000_000_000_000m || x.movimenti < 0) return $"Importo non valido ({x.tipo}, {d:dd/MM/yyyy}).";
        }
        if (g.GroupBy(x => (x.data!.Value.Date, Norm(x.tipo))).Any(k => k.Count() > 1)) return "Lo stesso giorno e tipo compare due volte.";
        return null;
    }

    /// <summary>Totali per tipo dal 1° gennaio alla data compresa, dai giorni salvati.</summary>
    public static List<TotaleTipo> Cumula(IEnumerable<GiornoTipo> giorni, DateTime al) =>
        giorni.Where(g => g.data!.Value.Year == al.Year && g.data.Value.Date <= al.Date)
            .GroupBy(g => Norm(g.tipo))
            .Select(k => new TotaleTipo(k.Key, k.Sum(x => x.entrate), k.Sum(x => x.uscite), k.Sum(x => x.movimenti)))
            .OrderBy(t => t.tipo, StringComparer.Ordinal).ToList();

    public static string? ValidaCollegamenti(SalvaCollegamentiMovimenti req, IReadOnlyList<Voce> voci)
    {
        var foglie = voci.Where(v => v.tipo != ProspettoFinanziario.Aggregato).Select(v => v.codice).ToHashSet();
        foreach (var c in req.collegamenti ?? [])
        {
            if (Norm(c.tipo).Length is 0 or > 30) return "Tipo non valido.";
            if (!c.escluso && (c.codice is null || !foglie.Contains(c.codice))) return $"Voce sconosciuta o aggregata per il tipo {c.tipo}.";
        }
        return null;
    }

    /// <summary>Chiave dello script giusta? Confronto a tempo costante; senza chiave configurata (o troppo corta) nessun accesso.</summary>
    public static bool ChiaveValida(string? configurata, string? ricevuta)
    {
        if (string.IsNullOrEmpty(configurata) || configurata.Length < 32 || string.IsNullOrEmpty(ricevuta)) return false;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(configurata)), SHA256.HashData(Encoding.UTF8.GetBytes(ricevuta)));
    }

    public static async Task<List<CollegamentoMovimento>> CollegamentiAsync(Db db)
    {
        using var c = await db.ApriAsync();
        return (await c.QueryAsync<CollegamentoMovimento>("SELECT tipo, codice, escluso FROM prospetto.CollegamentiMovimenti ORDER BY tipo")).ToList();
    }

    public static async Task SalvaCollegamentiAsync(Db db, SalvaCollegamentiMovimenti req, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        await c.ExecuteAsync(@"
            MERGE prospetto.CollegamentiMovimenti AS t
            USING (SELECT @tipo AS tipo) AS s ON t.tipo = s.tipo
            WHEN MATCHED THEN UPDATE SET codice = @codice, escluso = @escluso, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente
            WHEN NOT MATCHED THEN INSERT (tipo, codice, escluso, aggiornatoDa) VALUES (@tipo, @codice, @escluso, @utente);",
            (req.collegamenti ?? []).Select(x => new { tipo = Norm(x.tipo), codice = x.escluso ? null : x.codice, x.escluso, utente }), tx);
        tx.Commit();
    }

    public static async Task<UltimoInvio?> UltimoAsync(Db db)
    {
        using var c = await db.ApriAsync();
        return await c.QueryFirstOrDefaultAsync<UltimoInvio>("SELECT TOP 1 id, ricevutoIl, dal, al, movimenti, nonAbbinati FROM prospetto.InviiMovimenti ORDER BY id DESC");
    }

    /// <summary>Ultimo giorno con movimenti salvati (null se nessuno).</summary>
    public static async Task<DateTime?> UltimoGiornoAsync(Db db)
    {
        using var c = await db.ApriAsync();
        return await c.ExecuteScalarAsync<DateTime?>("SELECT MAX(data) FROM prospetto.MovimentiGiorno WHERE movimenti > 0");
    }

    /// <summary>Totali per tipo dell'anno della data, dal 1° gennaio alla data compresa.</summary>
    public static async Task<List<TotaleTipo>> TotaliAsync(Db db, DateTime al)
    {
        using var c = await db.ApriAsync();
        var g = await c.QueryAsync<GiornoTipo>("SELECT data, tipo, entrate, uscite, movimenti FROM prospetto.MovimentiGiorno WHERE data >= @da AND data <= @al",
            new { da = new DateTime(al.Year, 1, 1), al = al.Date });
        return Cumula(g, al);
    }

    /// <summary>
    /// Salva i giorni ricevuti (un giorno inviato di nuovo sostituisce il precedente: i tipi che quel giorno non ci sono più vanno a zero, niente si cancella),
    /// poi per ogni anno toccato rifà la rilevazione dell'ultimo giorno con movimenti dell'anno. Restituisce l'esito dell'anno più recente.
    /// </summary>
    public static async Task<EsitoMovimenti> RegistraAsync(Db db, InvioMovimenti req, IReadOnlyList<Voce> voci)
    {
        var righe = req.giorni!.Select(g => new { data = g.data!.Value.Date, tipo = Norm(g.tipo), g.entrate, g.uscite, g.movimenti }).ToList();
        var date = righe.Select(r => r.data).Distinct().ToList();
        using (var c = await db.ApriAsync())
        using (var tx = c.BeginTransaction())
        {
            await c.ExecuteAsync(@"UPDATE prospetto.MovimentiGiorno SET entrate = 0, uscite = 0, movimenti = 0, aggiornatoIl = SYSUTCDATETIME() WHERE data = @d",
                date.Select(d => new { d }), tx);
            await c.ExecuteAsync(@"
                MERGE prospetto.MovimentiGiorno AS t
                USING (SELECT @data AS data, @tipo AS tipo) AS s ON t.data = s.data AND t.tipo = s.tipo
                WHEN MATCHED THEN UPDATE SET entrate = @entrate, uscite = @uscite, movimenti = @movimenti, aggiornatoIl = SYSUTCDATETIME()
                WHEN NOT MATCHED THEN INSERT (data, tipo, entrate, uscite, movimenti) VALUES (@data, @tipo, @entrate, @uscite, @movimenti);", righe, tx);
            tx.Commit();
        }
        var salvati = await CollegamentiAsync(db);
        EsitoMovimenti? ultimo = null;
        foreach (var anno in date.Select(d => d.Year).Distinct().Order())
        {
            DateTime? al;
            using (var c = await db.ApriAsync())
                al = await c.ExecuteScalarAsync<DateTime?>("SELECT MAX(data) FROM prospetto.MovimentiGiorno WHERE movimenti > 0 AND data >= @da AND data < @a",
                    new { da = new DateTime(anno, 1, 1), a = new DateTime(anno + 1, 1, 1) });
            if (al is null) continue;
            ultimo = Abbina(voci, salvati, await TotaliAsync(db, al.Value));
            await SalvaDataAsync(db, al.Value, ultimo);
        }
        ultimo ??= new([], [], [], 0, 0);
        using (var c = await db.ApriAsync())
            await c.ExecuteAsync(@"INSERT INTO prospetto.InviiMovimenti (dal, al, righe, movimenti, nonAbbinati) VALUES (@dal, @al, @righe, @mov, @na)",
                new { dal = date.Min(), al = date.Max(), righe = righe.Count, mov = righe.Sum(r => r.movimenti), na = ultimo.nonAbbinati.Count == 0 ? null : string.Join(", ", ultimo.nonAbbinati) });
        return ultimo;
    }

    /// <summary>Rifà la rilevazione dell'ultimo giorno con movimenti con i collegamenti di adesso (dopo una modifica dei collegamenti).</summary>
    public static async Task<EsitoMovimenti?> RicalcolaUltimoAsync(Db db, IReadOnlyList<Voce> voci)
    {
        if (await UltimoGiornoAsync(db) is not { } al) return null;
        var esito = Abbina(voci, await CollegamentiAsync(db), await TotaliAsync(db, al));
        await SalvaDataAsync(db, al, esito);
        return esito;
    }

    /// <summary>Scrive la rilevazione della data; le voci scritte prima dall'import che ora non hanno importo diventano NULL. Gli importi scritti a mano su altre voci restano.</summary>
    static async Task SalvaDataAsync(Db db, DateTime data, EsitoMovimenti esito)
    {
        List<string> prima;
        using (var c = await db.ApriAsync())
            prima = (await c.QueryAsync<string>("SELECT codice FROM prospetto.Consuntivi WHERE data = @data AND aggiornatoDa = @Utente AND importo IS NOT NULL",
                new { data, Utente })).ToList();
        var importi = esito.importi.Concat(prima.Where(p => esito.importi.All(i => i.codice != p)).Select(p => new ImportoReale(p, null))).ToList();
        await Consuntivi.SalvaAsync(db, new SalvaConsuntivi(data, importi), Utente);
    }
}
