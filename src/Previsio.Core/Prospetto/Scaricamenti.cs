using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Uno scaricamento del castelletto anticipi: data di scaricamento, data dell'anticipo (se c'è), banca, importo, tipo.</summary>
public sealed record Scaricamento(DateTime dataScarico, DateTime? dataAnticipo, string banca, decimal importo, string? tipo);

public sealed record ImportaScaricamenti(string? testo);

/// <summary>
/// Archivio degli scaricamenti dei castelletti (prospetto.CfoScaricamenti, database/63_castelletti.sql; richiesta di paolo 19/12/2026).
/// Si incolla l'elenco della banca, una riga per scaricamento: «gg/mm/aaaa [tab] gg/mm/aaaa [tab] BANCA [tab] 1.234,56 € [tab] tipo [tab] …»
/// (la data dell'anticipo può mancare). Una riga uguale già caricata (stessi campi, stessa occorrenza tra le righe uguali) si salta. Nulla si cancella.
/// Nella griglia dei pagamenti la riga «Scaricamenti castelletto» è la somma per giorno; uno scaricamento in un giorno non lavorativo va sul giorno lavorativo dopo.
/// </summary>
public static class Scaricamenti
{
    static readonly CultureInfo It = CultureInfo.GetCultureInfo("it-IT");
    static readonly Regex Data = new(@"^\d{1,2}/\d{1,2}/\d{4}$");

    static bool LeggiData(string s, out DateTime d) =>
        DateTime.TryParseExact(s.Trim(), ["d/M/yyyy", "dd/MM/yyyy"], It, DateTimeStyles.None, out d);

    public static decimal? LeggiImporto(string s)
    {
        var t = s.Replace("€", "").Replace(" ", "").Replace("\u00a0", "").Trim();
        if (t.Length == 0) return null;
        if (t.Contains(',')) t = t.Replace(".", "").Replace(",", ".");
        else if (Regex.IsMatch(t, @"^-?\d{1,3}(\.\d{3})+$")) t = t.Replace(".", "");
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? Math.Round(v, 2) : null;
    }

    /// <summary>Legge il testo incollato. Le righe vuote si saltano; le altre senza data di scaricamento, banca o importo finiscono negli errori.</summary>
    public static (List<Scaricamento> righe, List<string> errori) Leggi(string testo)
    {
        var righe = new List<Scaricamento>(); var errori = new List<string>(); var n = 0;
        foreach (var r in testo.Replace("\r", "").Split('\n'))
        {
            n++;
            if (string.IsNullOrWhiteSpace(r)) continue;
            var c = (r.Contains('\t') ? r.Split('\t') : Regex.Split(r.Trim(), @"\s{2,}|;")).Select(x => x.Trim()).ToList();
            if (c.Count < 3 || !LeggiData(c[0], out var ds)) { errori.Add($"Riga {n}: manca la data di scaricamento (gg/mm/aaaa)."); continue; }
            var i = 1; DateTime? da = null;
            if (i < c.Count && (c[i].Length == 0 || Data.IsMatch(c[i]))) { if (LeggiData(c[i], out var d2)) da = d2; i++; }
            if (i >= c.Count || c[i].Length == 0) { errori.Add($"Riga {n}: manca la banca."); continue; }
            var banca = c[i++];
            if (i >= c.Count || LeggiImporto(c[i]) is not { } imp) { errori.Add($"Riga {n}: importo non leggibile."); continue; }
            i++;
            var tipo = i < c.Count && c[i].Length > 0 ? c[i] : null;
            if (banca.Length > 60 || (tipo?.Length ?? 0) > 60 || Math.Abs(imp) >= 1_000_000_000m) { errori.Add($"Riga {n}: valori fuori misura."); continue; }
            righe.Add(new Scaricamento(ds.Date, da?.Date, banca, imp, tipo));
        }
        return (righe, errori);
    }

    /// <summary>Numera le righe uguali (1, 2, …) nell'ordine in cui arrivano: la chiave contro i doppioni è riga + occorrenza.</summary>
    public static List<(Scaricamento riga, int occorrenza)> Occorrenze(IEnumerable<Scaricamento> righe)
    {
        var visti = new Dictionary<Scaricamento, int>();
        return righe.Select(r => { visti[r] = visti.GetValueOrDefault(r) + 1; return (r, visti[r]); }).ToList();
    }

    /// <summary>Aggiunge le righe nuove; restituisce quante aggiunte e quante già presenti.</summary>
    public static async Task<(int inseriti, int giaPresenti)> ImportaAsync(Db db, IReadOnlyList<Scaricamento> righe, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        int ins = 0, gia = 0;
        foreach (var (r, occ) in Occorrenze(righe))
        {
            var n = await c.ExecuteAsync(@"
                IF NOT EXISTS (SELECT 1 FROM prospetto.CfoScaricamenti WITH (UPDLOCK, HOLDLOCK)
                               WHERE dataScarico = @dataScarico AND ISNULL(dataAnticipo, '19000101') = ISNULL(@dataAnticipo, '19000101')
                                 AND banca = @banca AND importo = @importo AND ISNULL(tipo, N'') = ISNULL(@tipo, N'') AND occorrenza = @occ)
                    INSERT INTO prospetto.CfoScaricamenti (dataScarico, dataAnticipo, banca, importo, tipo, occorrenza, caricatoDa)
                    VALUES (@dataScarico, @dataAnticipo, @banca, @importo, @tipo, @occ, @utente);",
                new { r.dataScarico, r.dataAnticipo, r.banca, r.importo, r.tipo, occ, utente }, tx);
            if (n > 0) ins++; else gia++;
        }
        tx.Commit();
        return (ins, gia);
    }

    /// <summary>Giorno della griglia di uno scaricamento: lo stesso se lavorativo, altrimenti il primo giorno lavorativo dopo.</summary>
    public static DateTime GiornoGriglia(DateTime d)
    {
        d = d.Date;
        while (!PagamentiCfo.Lavorativo(d)) d = d.AddDays(1);
        return d;
    }

    /// <summary>Totali per giorno lavorativo del mese, con il dettaglio per banca.</summary>
    public static Dictionary<DateTime, (decimal totale, Dictionary<string, decimal> banche)> PerGiorno(IEnumerable<Scaricamento> righe, DateTime mese)
    {
        var r = new Dictionary<DateTime, (decimal, Dictionary<string, decimal>)>();
        foreach (var s in righe)
        {
            var g = GiornoGriglia(s.dataScarico);
            if (g.Year != mese.Year || g.Month != mese.Month) continue;
            var (t, b) = r.TryGetValue(g, out var x) ? x : (0m, new Dictionary<string, decimal>());
            b[s.banca] = b.GetValueOrDefault(s.banca) + s.importo;
            r[g] = (t + s.importo, b);
        }
        return r;
    }

    /// <summary>Scaricamenti che cadono nel mese della griglia (compresi quelli degli ultimi giorni non lavorativi del mese prima).</summary>
    public static async Task<List<Scaricamento>> LeggiAsync(Db db, DateTime mese)
    {
        using var c = await db.ApriAsync();
        var dal = new DateTime(mese.Year, mese.Month, 1);
        return (await c.QueryAsync<Scaricamento>(
            "SELECT dataScarico, dataAnticipo, banca, importo, tipo FROM prospetto.CfoScaricamenti WHERE dataScarico >= @da AND dataScarico < @al ORDER BY dataScarico, id",
            new { da = dal.AddDays(-7), al = dal.AddMonths(1) })).ToList();
    }
}
