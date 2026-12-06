using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Importo reale di una voce dal 1° gennaio alla data (IVA inclusa). Incassi e uscite operative positivi, straordinari con il segno.</summary>
public sealed record Consuntivo(DateTime data, string codice, decimal? importo);

public sealed record ImportoReale(string codice, decimal? importo);

public sealed record SalvaConsuntivi(DateTime data, List<ImportoReale>? importi);

/// <summary>
/// Andamento reale rispetto al previsionale (prospetto.Consuntivi). Il confronto si fa nella pagina con il target dell'anno
/// dello scenario: % raggiunta = reale / |target|; atteso alla data = |target| × giorni trascorsi / giorni dell'anno.
/// </summary>
public static class Consuntivi
{
    /// <summary>Quota dell'anno trascorsa alla data compresa (31/12 = 1).</summary>
    public static decimal QuotaAnno(DateTime data) =>
        (decimal)data.DayOfYear / (DateTime.IsLeapYear(data.Year) ? 366 : 365);

    /// <summary>Importo che ci si aspetta alla data con un andamento lineare del target annuo.</summary>
    public static decimal Atteso(decimal target, DateTime data) => Math.Abs(target) * QuotaAnno(data);

    /// <summary>Percentuale del target annuo raggiunta; null se il target è zero.</summary>
    public static decimal? Percentuale(decimal reale, decimal target) => target == 0 ? null : reale / Math.Abs(target) * 100m;

    public static string? Valida(SalvaConsuntivi req, IReadOnlyList<Voce> voci, IReadOnlyList<short> anni)
    {
        if (!anni.Contains((short)req.data.Year)) return $"La data deve cadere negli anni del prospetto ({anni[0]}–{anni[^1]}).";
        var foglie = voci.Where(v => v.tipo != ProspettoFinanziario.Aggregato).ToDictionary(v => v.codice);
        foreach (var i in req.importi ?? [])
        {
            if (!foglie.TryGetValue(i.codice, out var v)) return $"Voce sconosciuta o aggregata: {i.codice}.";
            if (i.importo is not { } x) continue;
            if (Math.Abs(x) >= 1_000_000_000_000m) return $"Importo non valido per {v.nome}.";
            if (x < 0 && v.sezione != ProspettoFinanziario.Straordinari) return $"Scrivi positivo l'importo di {v.nome}: il segno lo dà la sezione.";
        }
        return null;
    }

    public static async Task<List<Consuntivo>> LeggiAsync(Db db)
    {
        using var c = await db.ApriAsync();
        return (await c.QueryAsync<Consuntivo>("SELECT data, codice, importo FROM prospetto.Consuntivi ORDER BY data, codice")).ToList();
    }

    /// <summary>Salva gli importi della data (aggiorna o aggiunge; un importo tolto diventa NULL, non si cancella nulla).</summary>
    public static async Task SalvaAsync(Db db, SalvaConsuntivi req, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        await c.ExecuteAsync(@"
            MERGE prospetto.Consuntivi AS t
            USING (SELECT @data AS data, @codice AS codice) AS s ON t.data = s.data AND t.codice = s.codice
            WHEN MATCHED THEN UPDATE SET importo = @importo, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente
            WHEN NOT MATCHED THEN INSERT (data, codice, importo, aggiornatoDa) VALUES (@data, @codice, @importo, @utente);",
            (req.importi ?? []).Select(x => new { data = req.data.Date, x.codice, x.importo, utente }), tx);
        tx.Commit();
    }
}
