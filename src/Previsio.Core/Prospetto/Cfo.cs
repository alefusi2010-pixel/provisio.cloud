using System.Text.Json;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Bilancio della pagina CFO: valori delle macrocategorie, da dove vengono (esportazione dal prospetto o salvataggio del CFO), chi e quando.</summary>
public sealed record BilancioCfo(int anno, string origine, Dictionary<string, decimal?> valori, string? settore, DateTime creatoIl, string? creatoDa);

/// <summary>Colonna della pagina CFO: id (chiave in API e pagina), anno del bilancio, titolo, se è bloccata (sola lettura), se è la simulazione.</summary>
public sealed record ColonnaCfo(string id, int anno, string titolo, bool bloccata, bool simulazione);

public sealed record SalvaCfo(Dictionary<string, decimal?>? valori, string? settore);

/// <summary>
/// Pagina CFO (/cfo, tabella prospetto.CfoBilanci, database/60_cfo.sql): bilancio 2025 compilato a mano e simulazione del rating.
/// Ogni salvataggio è una riga nuova, si legge l'ultima dell'anno; nulla si cancella.
/// </summary>
public static class Cfo
{
    /// <summary>Anno che l'esportazione dal prospetto precompila (2025).</summary>
    public const int Anno = 2025;
    /// <summary>Anni della pagina CFO (scelta di paolo: 2025 e 2026).</summary>
    public static readonly int[] Anni = [2025, 2026];
    /// <summary>
    /// Colonne della pagina, ognuna con il suo «Rating» (scelta di paolo, 10/12/2026): 2025 modificabile; 2026 bloccato con i valori
    /// già salvati (fotografia di riferimento, non si salva più); «2026 simulazione» modificabile, che parte dai valori del 2026 bloccato.
    /// </summary>
    public static readonly ColonnaCfo[] Colonne =
    [
        new("2025", 2025, "2025", false, false),
        new("2026", 2026, "2026 (bloccato)", true, false),
        new("2026-sim", 2026, "2026 simulazione", false, true),
    ];
    public static ColonnaCfo? Colonna(string id) => Colonne.FirstOrDefault(c => c.id == id);
    public const string Esportazione = "esportazione", Salvataggio = "cfo", Simulazione = "simulazione", DaSimulazione = "da-simulazione";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string? Valida(SalvaCfo req)
    {
        if (req.valori is null) return "Mancano i valori del bilancio.";
        var codici = BilancioPartenza.Macro.Select(m => m.codice).ToHashSet();
        if (req.valori.Keys.Any(k => !codici.Contains(k))) return "Macrocategoria sconosciuta nei valori.";
        if (req.valori.Values.Any(v => v is { } x && Math.Abs(x) >= 1_000_000_000_000m)) return "Importo fuori scala.";
        if (req.settore is { } s && !AnalisiRating.Settori.ContainsKey(s)) return "Settore sconosciuto.";
        return null;
    }

    public static async Task SalvaAsync(Db db, int anno, string origine, IReadOnlyDictionary<string, decimal?> valori, string? settore, string utente)
    {
        using var c = await db.ApriAsync();
        await c.ExecuteAsync("INSERT INTO prospetto.CfoBilanci (anno, origine, valori, settore, creatoDa) VALUES (@anno, @origine, @valori, @settore, @utente)",
            new { anno, origine, valori = JsonSerializer.Serialize(ArchivioRating.Normalizza(valori), Json), settore, utente });
    }

    /// <summary>Ultimo bilancio della colonna: per la simulazione le righe con origine «simulazione», per le altre le restanti.</summary>
    public static async Task<BilancioCfo?> UltimoAsync(Db db, int anno, bool simulazione = false)
    {
        using var c = await db.ApriAsync();
        var r = await c.QueryFirstOrDefaultAsync<(short anno, string origine, string valori, string? settore, DateTime creatoIl, string? creatoDa)?>(
            "SELECT TOP 1 anno, origine, valori, settore, creatoIl, creatoDa FROM prospetto.CfoBilanci WHERE anno = @anno AND (CASE WHEN origine = @sim THEN 1 ELSE 0 END) = @simulazione ORDER BY id DESC",
            new { anno, sim = Simulazione, simulazione = simulazione ? 1 : 0 });
        if (r is not { } x) return null;
        var valori = JsonSerializer.Deserialize<Dictionary<string, decimal?>>(x.valori, Json) ?? [];
        return new BilancioCfo(x.anno, x.origine, ArchivioRating.Normalizza(valori), x.settore, x.creatoIl, x.creatoDa);
    }
}
