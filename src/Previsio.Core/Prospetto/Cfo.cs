using System.Text.Json;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Bilancio della pagina CFO: valori delle macrocategorie, da dove vengono (esportazione dal prospetto o salvataggio del CFO), chi e quando.</summary>
public sealed record BilancioCfo(int anno, string origine, Dictionary<string, decimal?> valori, string? settore, DateTime creatoIl, string? creatoDa);

public sealed record SalvaCfo(Dictionary<string, decimal?>? valori, string? settore);

/// <summary>
/// Pagina CFO (/cfo, tabella prospetto.CfoBilanci, database/60_cfo.sql): bilancio 2025 compilato a mano e simulazione del rating.
/// Ogni salvataggio è una riga nuova, si legge l'ultima dell'anno; nulla si cancella.
/// </summary>
public static class Cfo
{
    /// <summary>Anno che l'esportazione dal prospetto precompila (2025).</summary>
    public const int Anno = 2025;
    /// <summary>Anni della pagina CFO, uno per colonna, ognuno con il suo «Rating» (scelta di paolo: 2025 e 2026).</summary>
    public static readonly int[] Anni = [2025, 2026];
    public const string Esportazione = "esportazione", Salvataggio = "cfo";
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

    public static async Task<BilancioCfo?> UltimoAsync(Db db, int anno)
    {
        using var c = await db.ApriAsync();
        var r = await c.QueryFirstOrDefaultAsync<(short anno, string origine, string valori, string? settore, DateTime creatoIl, string? creatoDa)?>(
            "SELECT TOP 1 anno, origine, valori, settore, creatoIl, creatoDa FROM prospetto.CfoBilanci WHERE anno = @anno ORDER BY id DESC", new { anno });
        if (r is not { } x) return null;
        var valori = JsonSerializer.Deserialize<Dictionary<string, decimal?>>(x.valori, Json) ?? [];
        return new BilancioCfo(x.anno, x.origine, ArchivioRating.Normalizza(valori), x.settore, x.creatoIl, x.creatoDa);
    }
}
