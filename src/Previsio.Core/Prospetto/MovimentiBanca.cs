using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Totale dei movimenti bancari di un tipo (TipoInterno dell'import movimenti) dal 1° gennaio alla data.
/// entrate e uscite positive; tipo vuoto = movimenti non ancora classificati.</summary>
public sealed record TotaleTipo(string? tipo, decimal entrate, decimal uscite, int movimenti);

/// <summary>Invio giornaliero dello script import-movimenti: totali per tipo dal 1° gennaio alla data compresa.</summary>
public sealed record InvioMovimenti(DateTime? data, List<TotaleTipo>? totali);

/// <summary>A quale voce del prospetto va un tipo di movimento. escluso = non conta (es. giroconti).</summary>
public sealed record CollegamentoMovimento(string tipo, string? codice, bool escluso);

public sealed record SalvaCollegamentiMovimenti(List<CollegamentoMovimento>? collegamenti);

/// <summary>Esito dell'abbinamento: importi per voce da scrivere in prospetto.Consuntivi e cosa è rimasto fuori.</summary>
public sealed record EsitoMovimenti(List<ImportoReale> importi, List<string> nonAbbinati, List<string> esclusi, int nonClassificati, decimal nonClassificatiUscite);

public sealed record UltimoInvio(int id, DateTime ricevutoIl, DateTime data, int movimenti, string totali, string? nonAbbinati);

/// <summary>
/// Andamento reale alimentato dall'import giornaliero dei movimenti bancari (script esterno Import-Movimenti.ps1).
/// Lo script manda ogni mattina i totali per tipo dal 1° gennaio; qui si abbinano alle voci del prospetto e si salvano
/// come rilevazione di quella data (prospetto.Consuntivi). Abbinamento: collegamento salvato, altrimenti la voce con lo
/// stesso codice (i codici del prospetto vengono dalla stessa classificazione), con poche eccezioni predefinite.
/// </summary>
public static class MovimentiBanca
{
    public const string Utente = "import movimenti";

    /// <summary>Tipi che di norma non sono né incassi né uscite (giroconti tra banche dell'azienda).</summary>
    public static readonly IReadOnlySet<string> EsclusiPredefiniti = new HashSet<string> { "GI" };

    /// <summary>Tipi che hanno un nome diverso dalla voce del prospetto.</summary>
    public static readonly IReadOnlyDictionary<string, string> Alias = new Dictionary<string, string> { ["SPEDIZIONI"] = "SPEDIZ" };

    static string Norm(string? t) => (t ?? "").Trim().ToUpperInvariant();

    /// <summary>Collegamento che vale per un tipo: quello salvato, altrimenti il predefinito (codice null se nessuna voce).</summary>
    public static CollegamentoMovimento Effettivo(string tipo, IReadOnlyList<Voce> voci, IReadOnlyList<CollegamentoMovimento> salvati)
    {
        var t = Norm(tipo);
        if (salvati.FirstOrDefault(s => Norm(s.tipo) == t) is { } s) return s with { tipo = t };
        if (EsclusiPredefiniti.Contains(t)) return new(t, null, true);
        var cod = Alias.GetValueOrDefault(t, t);
        var foglia = voci.FirstOrDefault(v => v.tipo != ProspettoFinanziario.Aggregato && string.Equals(v.codice, cod, StringComparison.OrdinalIgnoreCase));
        return new(t, foglia?.codice, false);
    }

    /// <summary>
    /// Importo per voce: incassi = entrate − uscite, uscite operative = uscite − entrate (positivi, minimo 0),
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
            var v = s == ProspettoFinanziario.Uscite ? -kv.Value : kv.Value;
            if (s != ProspettoFinanziario.Straordinari) v = Math.Max(0m, v);
            return new ImportoReale(kv.Key, Math.Round(v, 2));
        }).OrderBy(i => foglie[i.codice].ordine).ToList();
        return new(importi, nonAbbinati.Distinct().ToList(), esclusi.Distinct().ToList(), nc, Math.Round(ncU, 2));
    }

    /// <summary>Anni in cui si possono salvare rilevazioni: l'anno prima del prospetto (base, es. 2026) e gli anni del prospetto.</summary>
    public static List<short> AnniRilevazione(Scenario s) =>
        Enumerable.Range(s.annoBase - 1, s.annoFine - s.annoBase + 2).Select(a => (short)a).ToList();

    public static string? Valida(InvioMovimenti req, IReadOnlyList<short> anni, DateTime oggi)
    {
        if (req.data is not { } d) return "Manca la data.";
        if (!anni.Contains((short)d.Year)) return $"La data deve cadere tra il {anni[0]} e il {anni[^1]}.";
        if (d.Date > oggi.Date.AddDays(1)) return "La data è nel futuro.";
        var tot = req.totali ?? [];
        if (tot.Count is 0 or > 500) return "Servono da 1 a 500 totali per tipo.";
        foreach (var t in tot)
        {
            if ((t.tipo ?? "").Length > 30) return "Tipo troppo lungo (massimo 30 caratteri).";
            if (t.entrate < 0 || t.uscite < 0) return $"Entrate e uscite vanno positive ({t.tipo}).";
            if (t.entrate >= 1_000_000_000_000m || t.uscite >= 1_000_000_000_000m || t.movimenti < 0) return $"Importo non valido ({t.tipo}).";
        }
        return null;
    }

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
        return await c.QueryFirstOrDefaultAsync<UltimoInvio>("SELECT TOP 1 id, ricevutoIl, data, movimenti, totali, nonAbbinati FROM prospetto.InviiMovimenti ORDER BY id DESC");
    }

    public static List<TotaleTipo> Totali(UltimoInvio u) => JsonSerializer.Deserialize<List<TotaleTipo>>(u.totali) ?? [];

    /// <summary>Rifà l'abbinamento dell'ultimo invio con i collegamenti di adesso (dopo una modifica dei collegamenti).
    /// Le voci scritte dall'import che ora non hanno più importo diventano NULL; gli importi scritti a mano non si toccano.</summary>
    public static async Task<EsitoMovimenti?> RicalcolaUltimoAsync(Db db, IReadOnlyList<Voce> voci)
    {
        if (await UltimoAsync(db) is not { } u) return null;
        var esito = Abbina(voci, await CollegamentiAsync(db), Totali(u));
        await SalvaDataAsync(db, u.data.Date, esito);
        return esito;
    }

    static async Task SalvaDataAsync(Db db, DateTime data, EsitoMovimenti esito)
    {
        List<string> prima;
        using (var c = await db.ApriAsync())
            prima = (await c.QueryAsync<string>("SELECT codice FROM prospetto.Consuntivi WHERE data = @data AND aggiornatoDa = @Utente AND importo IS NOT NULL",
                new { data, Utente })).ToList();
        var importi = esito.importi.Concat(prima.Where(p => esito.importi.All(i => i.codice != p)).Select(p => new ImportoReale(p, null))).ToList();
        await Consuntivi.SalvaAsync(db, new SalvaConsuntivi(data, importi), Utente);
    }

    /// <summary>Annota l'invio (totali per tipo, per rifare l'abbinamento se cambiano i collegamenti) e salva la rilevazione della data.</summary>
    public static async Task RegistraAsync(Db db, InvioMovimenti req, EsitoMovimenti esito)
    {
        var data = req.data!.Value.Date;
        await SalvaDataAsync(db, data, esito);
        using var c = await db.ApriAsync();
        await c.ExecuteAsync(@"INSERT INTO prospetto.InviiMovimenti (data, movimenti, totali, nonAbbinati) VALUES (@data, @mov, @totali, @na)",
            new { data, mov = req.totali!.Sum(t => t.movimenti), totali = JsonSerializer.Serialize(req.totali), na = esito.nonAbbinati.Count == 0 ? null : string.Join(", ", esito.nonAbbinati) });
    }
}
