using System.Text.Json;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

// Prospetto finanziario (/prospetto_finanziario): flussi di cassa per voce proiettati anno per anno.
// I nomi delle proprietà sono camelCase perché il sito serializza senza conversione dei nomi.

public sealed record Voce(int id, string codice, string nome, string sezione, string tipo, string? padre,
    int ordine, decimal valoreBase, string? formulaOrigine, bool daVerificare);

public sealed record Scenario(int id, string nome, string? descrizione, short annoBase, short annoFine,
    decimal cassaIniziale, bool predefinito, DateTime aggiornatoIl, string? aggiornatoDa);

public sealed record Ipotesi(string codice, short anno, decimal? variazionePct, decimal? importoManuale);

public sealed record IpotesiSezione(string sezione, short anno, decimal? variazionePct);

/// <summary>basi: importo dell'anno prima del prospetto (es. 2026) per voce, IVA inclusa, da cui crescono le voci ricorrenti; null = valoreBase.
/// fidoCC: scoperto di c/c usato per intero nell'anno base; con un valore > 0 gli interessi su c/c (INT_CC) calano man mano che la cassa lo copre.
/// rateMutui: totale delle rate dei mutui per anno dal piano finanziamenti di IFM (positivo); dove c'è, la voce RATA vale −totale.</summary>
public sealed record DatiProspetto(Scenario scenario, IReadOnlyList<Voce> voci, IReadOnlyList<Ipotesi> ipotesi, IReadOnlyList<IpotesiSezione> sezioni,
    IReadOnlyDictionary<string, decimal>? basi = null, decimal? fidoCC = null, IReadOnlyDictionary<int, decimal>? rateMutui = null);

public sealed record TotaleAnno(short anno, decimal cassaInizio, decimal incassi, decimal usciteOperative,
    decimal cassaNetta, decimal straordinari, decimal cassaFine);

/// <summary>basi: importo dell'anno prima del prospetto per voce (aggregate comprese), da cui parte il primo anno.</summary>
public sealed record RisultatoProspetto(int scenarioId, IReadOnlyList<short> anni,
    IReadOnlyDictionary<string, IReadOnlyDictionary<short, decimal>> valori, IReadOnlyList<TotaleAnno> totali,
    IReadOnlyDictionary<string, decimal>? basi = null);

/// <summary>fidoCC: null = non cambia, 0 = nessuno scoperto.</summary>
public sealed record SalvaIpotesi(decimal? cassaIniziale, List<Ipotesi>? ipotesi, List<IpotesiSezione>? sezioni, decimal? fidoCC = null);

/// <summary>File prospetto-dati.json: voci con il valore dell'anno base, importi fissi degli anni dopo, cassa iniziale,
/// scoperto di c/c e variazioni % proposte (entrano solo dove la voce e l'anno non hanno già un'ipotesi).</summary>
public sealed record FileDati(decimal? cassaIniziale, List<VoceFile>? voci, List<ImportoFisso>? importiFissi,
    decimal? fidoCC = null, List<VariazioneFile>? variazioni = null);
public sealed record VariazioneFile(string codice, short anno, decimal variazionePct);
public sealed record VoceFile(string codice, string nome, string sezione, string tipo, string? padre, decimal valoreBase, string? formulaOrigine, bool? daVerificare);
public sealed record ImportoFisso(string codice, short anno, decimal importo);

public static class ProspettoFinanziario
{
    public const string Incassi = "INC", Uscite = "USC", Straordinari = "STR";
    public const string Aggregato = "agg", Ricorrente = "ric", Puntuale = "punt";
    /// <summary>Interessi su c/c: con lo scoperto (fidoCC) calano in proporzione alla parte di scoperto che la cassa copre.</summary>
    public const string InteressiCC = "INT_CC";
    /// <summary>Rate dei mutui: negli anni in cui IFM ha il piano dei finanziamenti valgono le rate di IFM, in ogni scenario.</summary>
    public const string RateMutui = "RATA";
    /// <summary>Riduzione delle imposte in euro per anno (uscite operative, positivo = minori imposte): nel business plan si toglie dalle imposte.</summary>
    public const string RiduzioneImposte = "RIDIMP";
    /// <summary>Leasing: sempre in % dalla base dell'anno prima, gli importi fissi non valgono (scelta di paolo).</summary>
    public const string Leasing = "LEASING";
    public static bool SoloPercentuale(string codice) => codice == Leasing;
    static readonly string[] Sezioni = [Incassi, Uscite, Straordinari];
    static readonly string[] Tipi = [Aggregato, Ricorrente, Puntuale];

    /// <summary>
    /// Stessa logica della funzione calc() in prospetto_finanziario/index.html.
    /// Primo anno: importoManuale se c'è; voce puntuale = valoreBase; voce ricorrente = base dell'anno prima (basi, altrimenti valoreBase)
    /// × (1 + (% voce + % sezione) / 100). Anni dopo: importoManuale se c'è; voce puntuale senza importo = 0;
    /// voce ricorrente = anno prima × (1 + (% voce + % sezione) / 100). Le voci aggregate sommano le figlie.
    /// Cassa fine = cassa inizio + incassi + uscite operative + straordinari; la cassa inizio è la cassa fine dell'anno prima.
    /// Leasing (SoloPercentuale): gli importi fissi non valgono, sempre % dalla base.
    /// Rate dei mutui: negli anni presenti in rateMutui la voce RATA vale −rateMutui (piano di IFM), prima di ogni ipotesi.
    /// Scoperto (fidoCC > 0): la voce INT_CC senza importo fisso vale il valore calcolato × utilizzo, con
    /// utilizzo = 1 − (cassa inizio anno − cassa iniziale) / fidoCC, tra 0 e 1 (nell'anno base lo scoperto è usato per intero).
    /// </summary>
    public static RisultatoProspetto Calcola(DatiProspetto d)
    {
        var s = d.scenario;
        var anni = Enumerable.Range(s.annoBase, s.annoFine - s.annoBase + 1).Select(a => (short)a).ToList();
        var ip = new Dictionary<(string, short), Ipotesi>();
        foreach (var i in d.ipotesi) ip[(i.codice, i.anno)] = i;
        var sez = new Dictionary<(string, short), decimal>();
        foreach (var g in d.sezioni) if (g.variazionePct is decimal p) sez[(g.sezione, g.anno)] = p;

        var valori = new Dictionary<string, IReadOnlyDictionary<short, decimal>>();
        var foglie = d.voci.Where(v => v.tipo != Aggregato).ToList();
        foreach (var v in foglie)
        {
            var serie = new Dictionary<short, decimal>();
            for (var k = 0; k < anni.Count; k++)
            {
                var anno = anni[k];
                ip.TryGetValue((v.codice, anno), out var h);
                decimal x;
                if (v.codice == RateMutui && d.rateMutui is { } rm && rm.TryGetValue(anno, out var daIfm)) x = -daIfm;
                else if (h?.importoManuale is decimal man && !SoloPercentuale(v.codice)) x = man;
                else if (v.tipo == Puntuale) x = k == 0 ? v.valoreBase : 0m;
                else
                {
                    var pct = (h?.variazionePct ?? 0m) + sez.GetValueOrDefault((v.sezione, anno));
                    var prima = k == 0 ? Base(d, v) : serie[anni[k - 1]];
                    x = prima * (1m + pct / 100m);
                }
                serie[anno] = x;
            }
            valori[v.codice] = serie;
        }
        var totali = new List<TotaleAnno>();
        var cassa = s.cassaIniziale;
        var fido = d.fidoCC ?? 0m;
        var cc = fido > 0 && valori.TryGetValue(InteressiCC, out var scc) ? (Dictionary<short, decimal>)scc : null;
        foreach (var y in anni)
        {
            if (cc is not null && !(ip.TryGetValue((InteressiCC, y), out var hc) && hc.importoManuale is not null))
                cc[y] *= Utilizzo(fido, s.cassaIniziale, cassa);
            decimal Somma(string sz) => foglie.Where(f => f.sezione == sz).Sum(f => valori[f.codice][y]);
            var inc = Somma(Incassi); var usc = Somma(Uscite); var str = Somma(Straordinari);
            var fine = cassa + inc + usc + str;
            totali.Add(new TotaleAnno(y, cassa, inc, usc, inc + usc, str, fine));
            cassa = fine;
        }
        foreach (var a in d.voci.Where(v => v.tipo == Aggregato))
            valori[a.codice] = anni.ToDictionary(y => y, y => foglie.Where(f => f.padre == a.codice).Sum(f => valori[f.codice][y]));
        var basi = foglie.ToDictionary(v => v.codice, v => Base(d, v));
        foreach (var a in d.voci.Where(v => v.tipo == Aggregato)) basi[a.codice] = foglie.Where(f => f.padre == a.codice).Sum(f => basi[f.codice]);
        return new RisultatoProspetto(s.id, anni, valori, totali, basi);
    }

    /// <summary>Quota dello scoperto ancora usata a inizio anno: 1 con la cassa iniziale, 0 quando la cassa è cresciuta di tutto il fido.</summary>
    public static decimal Utilizzo(decimal fido, decimal cassaIniziale, decimal cassaInizioAnno) =>
        fido <= 0 ? 1m : Math.Clamp(1m - (cassaInizioAnno - cassaIniziale) / fido, 0m, 1m);

    /// <summary>Importo dell'anno prima del prospetto da cui parte la voce: dalle basi (bilancio + IVA) o, se mancano, valoreBase.</summary>
    public static decimal Base(DatiProspetto d, Voce v) => d.basi is { } b && b.TryGetValue(v.codice, out var x) ? x : v.valoreBase;

    // ---------------- Database ----------------

    public static async Task<List<Scenario>> ScenariAsync(Db db)
    {
        using var c = await db.ApriAsync();
        return (await c.QueryAsync<Scenario>(@"SELECT id, nome, descrizione, annoBase, annoFine, cassaIniziale, predefinito, aggiornatoIl, aggiornatoDa
            FROM prospetto.Scenari ORDER BY predefinito DESC, id")).ToList();
    }

    public static async Task<DatiProspetto?> LeggiAsync(Db db, int? scenarioId)
    {
        using var c = await db.ApriAsync();
        var s = await c.QueryFirstOrDefaultAsync<Scenario>(@"SELECT TOP 1 id, nome, descrizione, annoBase, annoFine, cassaIniziale, predefinito, aggiornatoIl, aggiornatoDa
            FROM prospetto.Scenari WHERE (@scenarioId IS NULL OR id = @scenarioId) ORDER BY predefinito DESC, id", new { scenarioId });
        if (s is null) return null;
        var voci = (await c.QueryAsync<Voce>(@"SELECT id, codice, nome, sezione, tipo, padre, ordine, valoreBase, formulaOrigine, daVerificare
            FROM prospetto.Voci ORDER BY ordine, id")).ToList();
        var ipotesi = (await c.QueryAsync<Ipotesi>(@"SELECT v.codice, i.anno, i.variazionePct, i.importoManuale
            FROM prospetto.Ipotesi i JOIN prospetto.Voci v ON v.id = i.voceId
            WHERE i.scenarioId = @id AND i.anno BETWEEN @annoBase AND @annoFine AND (i.variazionePct IS NOT NULL OR i.importoManuale IS NOT NULL)",
            new { s.id, s.annoBase, s.annoFine })).ToList();
        var sezioni = (await c.QueryAsync<IpotesiSezione>(@"SELECT sezione, anno, variazionePct FROM prospetto.IpotesiSezioni
            WHERE scenarioId = @id AND variazionePct IS NOT NULL", new { s.id })).ToList();
        return new DatiProspetto(s, voci, ipotesi, sezioni, null, await FidoAsync(c, s.id));
    }

    /// <summary>Scoperto di c/c dello scenario (colonna di database/55_fido.sql; null se la colonna non c'è ancora).</summary>
    static Task<decimal?> FidoAsync(System.Data.IDbConnection c, int id, System.Data.IDbTransaction? tx = null) =>
        c.ExecuteScalarAsync<decimal?>(@"IF COL_LENGTH('prospetto.Scenari', 'fidoCC') IS NOT NULL
            EXEC sp_executesql N'SELECT fidoCC FROM prospetto.Scenari WHERE id = @id', N'@id INT', @id = @id", new { id }, tx);

    /// <summary>Controlla le ipotesi prima di salvarle. Restituisce l'errore o null.</summary>
    public static string? Valida(Scenario s, IReadOnlyCollection<string> codici, SalvaIpotesi req)
    {
        if (req.fidoCC is < 0 or > 1_000_000_000) return "Lo scoperto di c/c non è valido.";
        foreach (var i in req.ipotesi ?? [])
        {
            if (!codici.Contains(i.codice)) return $"Voce sconosciuta: {i.codice}";
            if (i.anno < s.annoBase || i.anno > s.annoFine) return $"Anno fuori dal prospetto: {i.anno}";
            if (i.variazionePct is < -100 or > 1000) return $"Variazione fuori misura per {i.codice} {i.anno}";
            if (i.importoManuale is { } m && Math.Abs(m) >= 1_000_000_000_000m) return $"Importo fuori misura per {i.codice} {i.anno}";
        }
        foreach (var g in req.sezioni ?? [])
        {
            if (g.sezione is not (Incassi or Uscite)) return $"Sezione non valida: {g.sezione}";
            // dal primo anno (2027) compreso: la % di sezione del primo anno si applica alla base dell'anno prima
            if (g.anno < s.annoBase || g.anno > s.annoFine) return $"Anno fuori dal prospetto: {g.anno}";
            if (g.variazionePct is < -100 or > 1000) return $"Variazione fuori misura per {g.sezione} {g.anno}";
        }
        return null;
    }

    /// <summary>
    /// Salva tutte le ipotesi dello scenario in una transazione. Niente si cancella: le ipotesi che non arrivano più
    /// restano come righe con valori NULL, le altre si aggiornano o si aggiungono.
    /// </summary>
    public static async Task SalvaAsync(Db db, int scenarioId, SalvaIpotesi req, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        await c.ExecuteAsync("UPDATE prospetto.Ipotesi SET variazionePct = NULL, importoManuale = NULL WHERE scenarioId = @scenarioId", new { scenarioId }, tx);
        await c.ExecuteAsync("UPDATE prospetto.IpotesiSezioni SET variazionePct = NULL WHERE scenarioId = @scenarioId", new { scenarioId }, tx);
        await c.ExecuteAsync(@"
            MERGE prospetto.Ipotesi AS t
            USING (SELECT @scenarioId AS scenarioId, v.id AS voceId, @anno AS anno FROM prospetto.Voci v WHERE v.codice = @codice AND v.tipo <> 'agg') AS s
               ON t.scenarioId = s.scenarioId AND t.voceId = s.voceId AND t.anno = s.anno
            WHEN MATCHED THEN UPDATE SET variazionePct = @variazionePct, importoManuale = @importoManuale
            WHEN NOT MATCHED THEN INSERT (scenarioId, voceId, anno, variazionePct, importoManuale) VALUES (s.scenarioId, s.voceId, s.anno, @variazionePct, @importoManuale);",
            (req.ipotesi ?? []).Select(i => SoloPercentuale(i.codice) ? i with { importoManuale = null } : i)
                .Where(i => i.variazionePct is not null || i.importoManuale is not null)
                .Select(i => new { scenarioId, i.codice, i.anno, i.variazionePct, i.importoManuale }), tx);
        await c.ExecuteAsync(@"
            MERGE prospetto.IpotesiSezioni AS t
            USING (SELECT @scenarioId AS scenarioId, @sezione AS sezione, @anno AS anno) AS s
               ON t.scenarioId = s.scenarioId AND t.sezione = s.sezione AND t.anno = s.anno
            WHEN MATCHED THEN UPDATE SET variazionePct = @variazionePct
            WHEN NOT MATCHED THEN INSERT (scenarioId, sezione, anno, variazionePct) VALUES (s.scenarioId, s.sezione, s.anno, @variazionePct);",
            (req.sezioni ?? []).Where(g => g.variazionePct is not null).Select(g => new { scenarioId, g.sezione, g.anno, g.variazionePct }), tx);
        await c.ExecuteAsync(@"UPDATE prospetto.Scenari SET cassaIniziale = COALESCE(@cassa, cassaIniziale), aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente
            WHERE id = @scenarioId", new { scenarioId, cassa = req.cassaIniziale, utente }, tx);
        if (req.fidoCC is decimal fido)
            await c.ExecuteAsync("UPDATE prospetto.Scenari SET fidoCC = @fido WHERE id = @scenarioId", new { scenarioId, fido }, tx);
        tx.Commit();
    }

    /// <summary>Nuovo scenario, vuoto o copiato da un altro (ipotesi comprese).</summary>
    public static async Task<int> NuovoScenarioAsync(Db db, string nome, string? descrizione, int? copiaDa, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        var id = await c.ExecuteScalarAsync<int>(@"
            INSERT INTO prospetto.Scenari (nome, descrizione, annoBase, annoFine, cassaIniziale, aggiornatoDa)
            OUTPUT INSERTED.id
            SELECT @nome, @descrizione, COALESCE(s.annoBase, 2027), COALESCE(s.annoFine, 2030), COALESCE(s.cassaIniziale, 0), @utente
            FROM (SELECT 1 AS x) d LEFT JOIN prospetto.Scenari s ON s.id = @copiaDa", new { nome, descrizione, copiaDa, utente }, tx);
        if (copiaDa is int da)
            await c.ExecuteAsync(@"
                INSERT INTO prospetto.Ipotesi (scenarioId, voceId, anno, variazionePct, importoManuale)
                SELECT @id, voceId, anno, variazionePct, importoManuale FROM prospetto.Ipotesi WHERE scenarioId = @da AND (variazionePct IS NOT NULL OR importoManuale IS NOT NULL);
                INSERT INTO prospetto.IpotesiSezioni (scenarioId, sezione, anno, variazionePct)
                SELECT @id, sezione, anno, variazionePct FROM prospetto.IpotesiSezioni WHERE scenarioId = @da AND variazionePct IS NOT NULL;",
                new { id, da }, tx);
        if (copiaDa is int f2 && await FidoAsync(c, f2, tx) is decimal fido)
            await c.ExecuteAsync("UPDATE prospetto.Scenari SET fidoCC = @fido WHERE id = @id", new { id, fido }, tx);
        tx.Commit();
        return id;
    }

    /// <summary>Controlla il file prospetto-dati.json. Restituisce gli errori trovati (vuoto = valido).</summary>
    public static List<string> ControllaFile(FileDati f)
    {
        var err = new List<string>();
        var voci = f.voci ?? [];
        if (voci.Count == 0) err.Add("Il file non contiene voci.");
        var visti = new HashSet<string>();
        foreach (var v in voci)
        {
            if (string.IsNullOrWhiteSpace(v.codice) || v.codice.Length > 30) { err.Add($"Codice non valido: '{v.codice}'"); continue; }
            if (!visti.Add(v.codice)) err.Add($"Codice ripetuto: {v.codice}");
            if (string.IsNullOrWhiteSpace(v.nome) || v.nome.Length > 100) err.Add($"Nome non valido per {v.codice}");
            if (!Sezioni.Contains(v.sezione)) err.Add($"Sezione non valida per {v.codice}: {v.sezione}");
            if (!Tipi.Contains(v.tipo)) err.Add($"Tipo non valido per {v.codice}: {v.tipo}");
            if (v.padre is not null && !visti.Contains(v.padre)) err.Add($"{v.codice}: la voce padre {v.padre} deve venire prima");
        }
        foreach (var i in f.importiFissi ?? [])
            if (!visti.Contains(i.codice)) err.Add($"Importo fisso per una voce che non c'è: {i.codice}");
        foreach (var i in f.variazioni ?? [])
            if (!visti.Contains(i.codice)) err.Add($"Variazione per una voce che non c'è: {i.codice}");
        if (f.fidoCC is < 0) err.Add("Lo scoperto di c/c non può essere negativo.");
        return err;
    }

    public static FileDati LeggiFile(string json) =>
        JsonSerializer.Deserialize<FileDati>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
        ?? throw new InvalidDataException("File vuoto.");

    /// <summary>
    /// Carica le voci dal file: aggiunge quelle che mancano e aggiorna nome, valore base e formula di quelle che ci sono.
    /// Gli importi fissi entrano in ogni scenario solo dove quella voce e quell'anno non hanno già un'ipotesi.
    /// Le variazioni % proposte entrano allo stesso modo. Lo scoperto di c/c si scrive solo negli scenari che non l'hanno.
    /// La cassa iniziale si scrive solo negli scenari dove è ancora 0. Restituisce il numero di voci caricate.
    /// </summary>
    public static async Task<int> CaricaFileAsync(Db db, FileDati f, string utente)
    {
        var err = ControllaFile(f);
        if (err.Count > 0) throw new InvalidDataException(string.Join("; ", err));
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        var ordine = 0;
        foreach (var v in f.voci!)
        {
            ordine += 10;
            await c.ExecuteAsync(@"
                IF EXISTS (SELECT 1 FROM prospetto.Voci WHERE codice = @codice)
                    UPDATE prospetto.Voci SET nome = @nome, sezione = @sezione, tipo = @tipo, padre = @padre, ordine = @ordine,
                        valoreBase = @valoreBase, formulaOrigine = @formulaOrigine, daVerificare = @daVerificare, modificatoIl = SYSUTCDATETIME()
                    WHERE codice = @codice
                ELSE
                    INSERT INTO prospetto.Voci (codice, nome, sezione, tipo, padre, ordine, valoreBase, formulaOrigine, daVerificare)
                    VALUES (@codice, @nome, @sezione, @tipo, @padre, @ordine, @valoreBase, @formulaOrigine, @daVerificare);",
                new { v.codice, v.nome, v.sezione, v.tipo, v.padre, ordine, valoreBase = v.tipo == Aggregato ? 0 : v.valoreBase, v.formulaOrigine, daVerificare = v.daVerificare ?? false }, tx);
        }
        await c.ExecuteAsync(@"
            INSERT INTO prospetto.Ipotesi (scenarioId, voceId, anno, importoManuale)
            SELECT s.id, v.id, @anno, @importo FROM prospetto.Scenari s JOIN prospetto.Voci v ON v.codice = @codice
            WHERE NOT EXISTS (SELECT 1 FROM prospetto.Ipotesi i WHERE i.scenarioId = s.id AND i.voceId = v.id AND i.anno = @anno);",
            (f.importiFissi ?? []).Select(i => new { i.codice, i.anno, i.importo }), tx);
        await c.ExecuteAsync(@"
            INSERT INTO prospetto.Ipotesi (scenarioId, voceId, anno, variazionePct)
            SELECT s.id, v.id, @anno, @variazionePct FROM prospetto.Scenari s JOIN prospetto.Voci v ON v.codice = @codice
            WHERE NOT EXISTS (SELECT 1 FROM prospetto.Ipotesi i WHERE i.scenarioId = s.id AND i.voceId = v.id AND i.anno = @anno);",
            (f.variazioni ?? []).Select(i => new { i.codice, i.anno, i.variazionePct }), tx);
        if (f.fidoCC is decimal fidoFile)
            await c.ExecuteAsync("UPDATE prospetto.Scenari SET fidoCC = @fidoFile WHERE fidoCC IS NULL", new { fidoFile }, tx);
        if (f.cassaIniziale is decimal cassa)
            await c.ExecuteAsync("UPDATE prospetto.Scenari SET cassaIniziale = @cassa, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente WHERE cassaIniziale = 0",
                new { cassa, utente }, tx);
        tx.Commit();
        return f.voci!.Count;
    }
}
