using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.SqlClient;
using Previsio.Core.Data;

namespace Previsio.Web.Berp;

/// <summary>Strumenti comuni alle API di BERP.</summary>
public static class B
{
    public static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
    public static int AnnoCorrente => DateTime.Today.Year;

    /// <summary>Righe di una query come dizionari (le colonne si chiamano già come i campi JSON).</summary>
    public static async Task<List<Dictionary<string, object?>>> Righe(Db db, string sql, object? p = null, params string[] colonneJson)
    {
        using var c = await db.ApriAsync();
        return Converti(await c.QueryAsync(sql, p, commandTimeout: 120), colonneJson);
    }

    public static async Task<Dictionary<string, object?>?> Riga(Db db, string sql, object? p = null, params string[] colonneJson) =>
        (await Righe(db, sql, p, colonneJson)).FirstOrDefault();

    public static List<Dictionary<string, object?>> Converti(IEnumerable<dynamic> righe, params string[] colonneJson)
    {
        var l = new List<Dictionary<string, object?>>();
        foreach (IDictionary<string, object?> r in righe)
        {
            var d = new Dictionary<string, object?>(r.Count);
            foreach (var (k, v) in r)
                d[k] = v is DBNull ? null : colonneJson.Contains(k) && v is string s ? JsonNode.Parse(s) : v;
            l.Add(d);
        }
        return l;
    }

    public static IResult Errore(params string[] errori) => Results.Json(new { errori }, statusCode: 400);

    public static async Task<IResult> Prova(Func<Task<IResult>> f)
    {
        try { return await f(); }
        catch (ErroreBerp e) { return Errore(e.Message); }
        catch (SqlException e) when (e.Number is 2627 or 2601) { return Errore("Esiste già un elemento con lo stesso codice."); }
        catch (SqlException e) when (e.Number == 547) { return Errore("L'elemento è usato altrove: non si può eliminare, si può solo disattivare."); }
    }

    public static string? S(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) && v.ValueKind != JsonValueKind.Null ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : null;
    public static decimal D(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) ? v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDecimal(),
            JsonValueKind.String when decimal.TryParse(v.GetString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var x) => x,
            _ => 0
        } : 0;
    public static int? I(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) ? v.ValueKind switch
        {
            JsonValueKind.Number => v.GetInt32(),
            JsonValueKind.String when int.TryParse(v.GetString(), out var x) => x,
            _ => null
        } : null;
    public static bool? Bo(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
}

public sealed class ErroreBerp(string messaggio) : Exception(messaggio);

/// <summary>Tutte le API di BERP sotto /api. Le letture richiedono l'accesso, le scritture il ruolo ADMIN o CONTABILE.</summary>
public static class BerpApi
{
    public static void Mappa(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization(Accesso.Lettura);
        var scrivi = app.MapGroup("/api").RequireAuthorization(Accesso.Scrittura);
        var admin = app.MapGroup("/api").RequireAuthorization(Accesso.Admin);
        BerpTabelle.Mappa(api, scrivi, admin);
        BerpContabilita.Mappa(api, scrivi);
        BerpSezioniContrapposte.Mappa(api);
        BerpDocumenti.Mappa(api, scrivi);
        BerpDettaglioFatture.Mappa(api, scrivi);
        BerpBanche.Mappa(api, scrivi);
        BerpFinanziamenti.Mappa(api, scrivi);
        BerpIva.Mappa(api, scrivi);
        BerpImport.Mappa(api, scrivi, admin);
        BerpOperazioni.Mappa(api, scrivi);
    }
}
