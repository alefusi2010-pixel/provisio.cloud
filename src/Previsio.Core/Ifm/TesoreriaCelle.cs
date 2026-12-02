using System.Text.RegularExpressions;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Ifm;

/// <summary>
/// Cruscotto IFM, griglia di tesoreria giornaliera: una cella modificata (giorno × riga) che sostituisce
/// la previsione del foglio "Pianificazione AFC Evolution". Tabelle nello schema SQL <c>ifm</c>.
/// </summary>
public sealed record CellaTesoreria
{
    public DateTime Data { get; init; }
    public string Codice { get; init; } = "";
    /// <summary>Nuovo valore; null in una richiesta di salvataggio = ripristina la previsione.</summary>
    public decimal? Valore { get; init; }
    public string? ModificataDa { get; init; }
    public DateTime? ModificataIl { get; init; }
}

public interface ITesoreriaIfm
{
    Task<IReadOnlyList<CellaTesoreria>> ElencoAsync();
    /// <summary>Salva in un colpo solo le celle (Valore null = elimina la modifica) e registra lo storico.</summary>
    Task SalvaAsync(IReadOnlyList<CellaTesoreria> celle, string utente);
}

public static partial class RegoleTesoreriaIfm
{
    /// <summary>Mesi modificabili a partire da oggi (le celle dei giorni passati restano come sono).</summary>
    public const int MesiModificabili = 3;
    public const int MassimoCellePerSalvataggio = 5000;
    public const decimal ValoreMassimo = 1_000_000_000m;

    [GeneratedRegex("^[a-z0-9_]{1,80}$")]
    private static partial Regex CodiceValido();

    /// <summary>Normalizza le celle e restituisce l'errore da mostrare, o null se si possono salvare.</summary>
    public static (IReadOnlyList<CellaTesoreria> Celle, string? Errore) Valida(IReadOnlyList<CellaTesoreria>? celle, DateTime oggi)
    {
        if (celle is null || celle.Count == 0) return ([], "Nessuna cella da salvare.");
        if (celle.Count > MassimoCellePerSalvataggio) return ([], $"Troppe celle in un solo salvataggio (massimo {MassimoCellePerSalvataggio}).");
        var da = oggi.Date;
        var a = da.AddMonths(MesiModificabili);
        var uniche = new Dictionary<(DateTime, string), CellaTesoreria>();
        foreach (var c in celle)
        {
            var codice = (c.Codice ?? "").Trim().ToLowerInvariant();
            if (!CodiceValido().IsMatch(codice)) return ([], "Codice riga non valido.");
            var d = c.Data.Date;
            if (d < da || d > a) return ([], $"Si possono modificare solo i giorni da oggi a {MesiModificabili} mesi ({d:dd/MM/yyyy} è fuori).");
            decimal? v = c.Valore is null ? null : Math.Round(c.Valore.Value, 2);
            if (v is not null && Math.Abs(v.Value) > ValoreMassimo) return ([], "Importo fuori scala.");
            uniche[(d, codice)] = new CellaTesoreria { Data = d, Codice = codice, Valore = v };
        }
        return (uniche.Values.OrderBy(c => c.Data).ThenBy(c => c.Codice).ToList(), null);
    }
}

public sealed class SqlTesoreriaIfm : ITesoreriaIfm
{
    private readonly Db _db;
    public SqlTesoreriaIfm(Db db) => _db = db;

    public async Task<IReadOnlyList<CellaTesoreria>> ElencoAsync()
    {
        using var c = await _db.ApriAsync();
        return (await c.QueryAsync<CellaTesoreria>("SELECT Data, Codice, Valore, ModificataDa, ModificataIl FROM ifm.TesoreriaCelle ORDER BY Data, Codice")).ToList();
    }

    public async Task SalvaAsync(IReadOnlyList<CellaTesoreria> celle, string utente)
    {
        using var c = await _db.ApriAsync();
        using var tx = c.BeginTransaction();
        foreach (var cella in celle)
        {
            var p = new { cella.Data, cella.Codice, cella.Valore, utente };
            // storico solo se il valore cambia davvero
            await c.ExecuteAsync("""
                DECLARE @prima DECIMAL(15,2) = (SELECT Valore FROM ifm.TesoreriaCelle WITH (UPDLOCK, HOLDLOCK) WHERE Data = @Data AND Codice = @Codice);
                IF (@prima IS NULL AND @Valore IS NULL) OR @prima = @Valore RETURN;
                INSERT INTO ifm.TesoreriaCelleStorico (Data, Codice, ValorePrecedente, ValoreNuovo, Utente) VALUES (@Data, @Codice, @prima, @Valore, @utente);
                IF @Valore IS NULL
                    DELETE FROM ifm.TesoreriaCelle WHERE Data = @Data AND Codice = @Codice;
                ELSE
                    MERGE ifm.TesoreriaCelle AS t
                    USING (SELECT @Data AS Data, @Codice AS Codice) AS s ON t.Data = s.Data AND t.Codice = s.Codice
                    WHEN MATCHED THEN UPDATE SET Valore = @Valore, ModificataDa = @utente, ModificataIl = SYSUTCDATETIME()
                    WHEN NOT MATCHED THEN INSERT (Data, Codice, Valore, ModificataDa) VALUES (@Data, @Codice, @Valore, @utente);
                """, p, tx);
        }
        tx.Commit();
    }
}

/// <summary>Per le prove senza database (Dati:Sorgente=json): le celle restano in memoria finché il sito è acceso.</summary>
public sealed class MemoriaTesoreriaIfm : ITesoreriaIfm
{
    private readonly Dictionary<(DateTime, string), CellaTesoreria> _celle = [];
    private readonly Lock _lock = new();
    public List<(DateTime Data, string Codice, decimal? Prima, decimal? Dopo, string Utente)> Storico { get; } = [];

    public Task<IReadOnlyList<CellaTesoreria>> ElencoAsync()
    {
        lock (_lock) return Task.FromResult<IReadOnlyList<CellaTesoreria>>(_celle.Values.OrderBy(c => c.Data).ThenBy(c => c.Codice).ToList());
    }

    public Task SalvaAsync(IReadOnlyList<CellaTesoreria> celle, string utente)
    {
        lock (_lock)
            foreach (var c in celle)
            {
                var k = (c.Data.Date, c.Codice);
                decimal? prima = _celle.TryGetValue(k, out var x) ? x.Valore : null;
                if (prima == c.Valore) continue;
                Storico.Add((k.Item1, c.Codice, prima, c.Valore, utente));
                if (c.Valore is null) _celle.Remove(k);
                else _celle[k] = c with { Data = k.Item1, ModificataDa = utente, ModificataIl = DateTime.UtcNow };
            }
        return Task.CompletedTask;
    }
}
