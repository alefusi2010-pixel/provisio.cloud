using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Un pagamento previsto: n = numero di riga nel file (chiave nel lotto), voce della griglia pagamenti, data esatta.</summary>
public sealed record ScadenzaIfm(int n, string voce, DateTime data, string? descrizione, decimal importo);

/// <summary>Senza caricamentoId apre un lotto nuovo; con caricamentoId aggiunge righe a quel lotto; completo = true lo chiude e lo rende quello valido.</summary>
public sealed record CaricaScadenzeIfm(int? caricamentoId, string? fonte, List<ScadenzaIfm>? righe, bool completo);

/// <summary>
/// Scadenze con le date esatte in IFM (ifm.Scadenze, database/64_scadenze_ifm.sql; richiesta di paolo 19/12/2026).
/// Vale l'ultimo lotto completo; i precedenti restano. Nella griglia dei pagamenti, per le voci presenti nel lotto
/// vale solo il lotto (al posto di tesoreria e costi mensili di IFM); una data non lavorativa passa al primo giorno lavorativo dopo.
/// </summary>
public static class ScadenzeIfm
{
    public static string? Valida(IReadOnlyList<ScadenzaIfm> righe)
    {
        if (righe.Count > 5000) return "Al massimo 5.000 righe per invio.";
        foreach (var r in righe)
        {
            if (r.n <= 0) return "Numero di riga mancante.";
            if (!PagamentiCfo.Voci.Any(v => v.codice == r.voce)) return $"Riga {r.n}: voce «{r.voce}» sconosciuta.";
            if (r.data.Year is < 2020 or > 2060) return $"Riga {r.n}: data fuori intervallo.";
            if ((r.descrizione?.Length ?? 0) > 300) return $"Riga {r.n}: descrizione troppo lunga.";
            if (r.importo < 0 || r.importo >= 100_000_000m) return $"Riga {r.n}: importo non valido.";
        }
        return righe.GroupBy(r => r.n).Any(g => g.Count() > 1) ? "Numeri di riga ripetuti." : null;
    }

    /// <summary>Aggiunge le righe (una riga già presente nel lotto, stesso n, si salta). Restituisce lotto, inserite, già presenti.</summary>
    public static async Task<(int caricamentoId, int inserite, int giaPresenti)> CaricaAsync(Db db, CaricaScadenzeIfm req, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        int id;
        if (req.caricamentoId is { } esiste)
        {
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ifm.ScadenzeCaricamenti WHERE id = @esiste AND completo = 0", new { esiste }, tx) == 0)
                throw new InvalidOperationException("Caricamento inesistente o già chiuso.");
            id = esiste;
        }
        else id = await c.ExecuteScalarAsync<int>("INSERT INTO ifm.ScadenzeCaricamenti (fonte, caricatoDa) OUTPUT INSERTED.id VALUES (@fonte, @utente)", new { req.fonte, utente }, tx);
        int ins = 0, gia = 0;
        foreach (var r in req.righe ?? [])
        {
            var k = await c.ExecuteAsync(@"
                IF NOT EXISTS (SELECT 1 FROM ifm.Scadenze WITH (UPDLOCK, HOLDLOCK) WHERE caricamentoId = @id AND n = @n)
                    INSERT INTO ifm.Scadenze (caricamentoId, n, voce, data, descrizione, importo) VALUES (@id, @n, @voce, @data, @descrizione, @importo);",
                new { id, r.n, r.voce, data = r.data.Date, r.descrizione, r.importo }, tx);
            if (k > 0) ins++; else gia++;
        }
        if (req.completo)
            await c.ExecuteAsync("UPDATE ifm.ScadenzeCaricamenti SET completo = 1, righe = (SELECT COUNT(*) FROM ifm.Scadenze WHERE caricamentoId = @id) WHERE id = @id", new { id }, tx);
        tx.Commit();
        return (id, ins, gia);
    }

    static async Task<int?> UltimoAsync(System.Data.IDbConnection c) =>
        await c.ExecuteScalarAsync<int>("SELECT CASE WHEN OBJECT_ID(N'ifm.ScadenzeCaricamenti') IS NULL THEN 0 ELSE 1 END") == 0 ? null
        : await c.ExecuteScalarAsync<int?>("SELECT MAX(id) FROM ifm.ScadenzeCaricamenti WHERE completo = 1");

    /// <summary>Riepilogo dell'ultimo lotto: fonte, data, righe, totale per anno e voce.</summary>
    public static async Task<object?> RiepilogoAsync(Db db)
    {
        using var c = await db.ApriAsync();
        if (await UltimoAsync(c) is not { } id) return null;
        var lotto = await c.QuerySingleAsync<(string? fonte, int? righe, DateTime caricatoIl, string? caricatoDa)>(
            "SELECT fonte, righe, caricatoIl, caricatoDa FROM ifm.ScadenzeCaricamenti WHERE id = @id", new { id });
        var anni = await c.QueryAsync<(int anno, string voce, decimal totale)>(
            "SELECT YEAR(data), voce, SUM(importo) FROM ifm.Scadenze WHERE caricamentoId = @id GROUP BY YEAR(data), voce ORDER BY 1, 2", new { id });
        return new { id, lotto.fonte, lotto.righe, lotto.caricatoIl, lotto.caricatoDa, anni = anni.Select(a => new { a.anno, a.voce, a.totale }) };
    }

    /// <summary>Per il mese della griglia: voce → giorno lavorativo → dettaglio per descrizione e data. null se non c'è un lotto.</summary>
    public static async Task<Dictionary<string, Dictionary<DateTime, Dictionary<string, decimal>>>?> PerMeseAsync(Db db, DateTime mese)
    {
        using var c = await db.ApriAsync();
        if (await UltimoAsync(c) is not { } id) return null;
        var dal = new DateTime(mese.Year, mese.Month, 1);
        var voci = (await c.QueryAsync<string>("SELECT DISTINCT voce FROM ifm.Scadenze WHERE caricamentoId = @id", new { id })).ToList();
        var righe = await c.QueryAsync<(string voce, DateTime data, string? descrizione, decimal importo)>(
            "SELECT voce, data, descrizione, importo FROM ifm.Scadenze WHERE caricamentoId = @id AND data >= @da AND data < @al",
            new { id, da = dal.AddDays(-7), al = dal.AddMonths(1) });
        return Raggruppa(voci, righe, mese);
    }

    public static Dictionary<string, Dictionary<DateTime, Dictionary<string, decimal>>> Raggruppa(IEnumerable<string> voci, IEnumerable<(string voce, DateTime data, string? descrizione, decimal importo)> righe, DateTime mese)
    {
        var r = voci.Distinct().ToDictionary(v => v, _ => new Dictionary<DateTime, Dictionary<string, decimal>>());
        foreach (var s in righe)
        {
            if (s.importo == 0 || !r.TryGetValue(s.voce, out var v)) continue;
            var g = Scaricamenti.GiornoGriglia(s.data);
            if (g.Year != mese.Year || g.Month != mese.Month) continue;
            if (!v.TryGetValue(g, out var d)) v[g] = d = new();
            var chiave = $"{(string.IsNullOrWhiteSpace(s.descrizione) ? "scadenza" : s.descrizione)} ({s.data:dd/MM})";
            d[chiave] = d.GetValueOrDefault(chiave) + s.importo;
        }
        return r;
    }
}
