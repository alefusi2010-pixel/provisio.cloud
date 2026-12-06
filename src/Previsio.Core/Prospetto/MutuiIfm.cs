using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Un finanziamento di IFM: debito residuo a una data e tasso annuo (frazione, 0,04 = 4%).</summary>
public sealed record FinanziamentoIfm(string id, decimal tasso, decimal residuo, DateTime dataResiduo);

/// <summary>Una rata del piano di IFM; interessi e capitale null = da stimare.</summary>
public sealed record RataIfm(string id, DateTime mese, decimal rata, decimal? interessi, decimal? capitale);

/// <summary>Totali di un anno dei mutui: interessi, quota capitale, rate e debito residuo a fine anno (tutti positivi).</summary>
public sealed record MutuiAnno(decimal interessi, decimal capitale, decimal rate, decimal residuoFine);

/// <summary>
/// Andamento dei mutui dal piano dei finanziamenti di IFM (ifm.Finanziamenti e ifm.RateFinanziamenti), con la stessa logica del cruscotto IFM:
/// dopo la data del debito residuo, ogni rata usa interessi e quota capitale del piano della banca se ci sono,
/// altrimenti interessi = residuo × tasso / 12 (non oltre la rata) e quota capitale = rata − interessi.
/// </summary>
public static class MutuiIfm
{
    public static Dictionary<int, MutuiAnno> Calcola(IReadOnlyList<FinanziamentoIfm> fin, IReadOnlyList<RataIfm> rate)
    {
        static DateTime M(DateTime d) => new(d.Year, d.Month, 1);
        var anni = new Dictionary<int, (decimal i, decimal q, decimal r)>();
        var residuoFine = new Dictionary<int, decimal>();
        var mesi = rate.Select(r => M(r.mese)).Distinct().OrderBy(m => m).ToList();
        foreach (var f in fin)
        {
            var mie = rate.Where(r => r.id == f.id).GroupBy(r => M(r.mese)).ToDictionary(g => g.Key, g => (
                rata: g.Sum(x => Math.Abs(x.rata)),
                i: g.All(x => x.interessi is not null && x.capitale is not null) ? g.Sum(x => Math.Abs(x.interessi!.Value)) : (decimal?)null,
                q: g.All(x => x.interessi is not null && x.capitale is not null) ? g.Sum(x => Math.Abs(x.capitale!.Value)) : (decimal?)null));
            var deb = Math.Max(f.residuo, 0);
            var inizio = M(f.dataResiduo);
            foreach (var m in mesi)
            {
                if (m > inizio && mie.TryGetValue(m, out var r))
                {
                    var i = r.i ?? Math.Min(deb * f.tasso / 12m, r.rata);
                    var q = r.q ?? Math.Min(Math.Max(0, r.rata - i), deb);
                    deb = Math.Max(0, deb - q);
                    var t = anni.GetValueOrDefault(m.Year);
                    anni[m.Year] = (t.i + i, t.q + q, t.r + r.rata);
                }
                // debito residuo a fine anno: quello dopo l'ultimo mese del piano di quell'anno
                if (m.Month == 12 || m == mesi[^1] || mesi[mesi.IndexOf(m) + 1].Year != m.Year)
                    residuoFine[m.Year] = residuoFine.GetValueOrDefault(m.Year) + deb;
            }
        }
        return anni.ToDictionary(x => x.Key, x => new MutuiAnno(x.Value.i, x.Value.q, x.Value.r, residuoFine.GetValueOrDefault(x.Key)));
    }

    /// <summary>Totale delle rate di ogni anno del piano di IFM (ifm.RateFinanziamenti, in valore assoluto); vuoto se non ci sono.</summary>
    public static async Task<Dictionary<int, decimal>> RatePerAnnoAsync(Db db)
    {
        using var c = await db.ApriAsync();
        if (await c.ExecuteScalarAsync<int>("SELECT CASE WHEN OBJECT_ID(N'ifm.RateFinanziamenti') IS NULL THEN 0 ELSE 1 END") == 0) return [];
        return (await c.QueryAsync<(int anno, decimal totale)>(
            "SELECT YEAR(mese), SUM(ABS(rata)) FROM ifm.RateFinanziamenti WHERE mese IS NOT NULL AND rata IS NOT NULL GROUP BY YEAR(mese)"))
            .ToDictionary(x => x.anno, x => Math.Round(x.totale, 2));
    }

    /// <summary>Legge il piano dei finanziamenti di IFM; vuoto se le tabelle non ci sono o non hanno dati.</summary>
    public static async Task<Dictionary<int, MutuiAnno>> LeggiAsync(Db db)
    {
        using var c = await db.ApriAsync();
        if (await c.ExecuteScalarAsync<int>("SELECT CASE WHEN OBJECT_ID(N'ifm.Finanziamenti') IS NULL OR OBJECT_ID(N'ifm.RateFinanziamenti') IS NULL THEN 0 ELSE 1 END") == 0) return [];
        var fin = (await c.QueryAsync<(string id, decimal? tasso, decimal? residuo, DateTime? data)>(
            "SELECT id, tasso_annuo, debito_residuo, data_residuo FROM ifm.Finanziamenti")).Where(x => x.residuo is not null)
            .Select(x => new FinanziamentoIfm(x.id, x.tasso is > 1 ? x.tasso.Value / 100m : x.tasso ?? 0m, x.residuo!.Value, x.data ?? new DateTime(2026, 7, 31))).ToList();
        var rate = (await c.QueryAsync<(string? id, DateTime? mese, decimal? rata, decimal? i, decimal? q)>(
            "SELECT id_finanziamento, mese, rata, quota_interessi, quota_capitale FROM ifm.RateFinanziamenti")).Where(x => x.id is not null && x.mese is not null && x.rata is not null)
            .Select(x => new RataIfm(x.id!, x.mese!.Value, x.rata!.Value, x.i, x.q)).ToList();
        return fin.Count == 0 || rate.Count == 0 ? [] : Calcola(fin, rate);
    }
}
