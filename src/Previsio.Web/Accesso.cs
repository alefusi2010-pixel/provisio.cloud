using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Previsio.Core.Berp;
using Previsio.Core.Data;

namespace Previsio.Web;

/// <summary>Accesso unico a IFM e BERP: utenti nella tabella previsio.Utenti, cookie "previsio".</summary>
public static class Accesso
{
    public const string Schema = "previsio";
    public const string Lettura = "lettura";
    public const string Scrittura = "scrittura";
    public const string Admin = "admin";

    public static string Utente(HttpContext ctx) => ctx.User.Identity?.Name ?? "?";

    public static bool StessaOrigine(HttpRequest r)
    {
        var o = r.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(o)) o = r.Headers.Referer.ToString();
        return Uri.TryCreate(o, UriKind.Absolute, out var u) && string.Equals(u.Authority, r.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    public sealed record Login(string? username, string? password);
    public sealed record NuovoUtente(int? id, string? username, string? nome, string? email, string? ruolo, string? password, bool? attivo);

    static object Profilo(ClaimsPrincipal u) => new
    {
        username = u.Identity?.Name,
        nome = u.FindFirst("nome")?.Value,
        ruolo = u.FindFirst(ClaimTypes.Role)?.Value,
    };

    public static void Mappa(WebApplication app)
    {
        app.MapPost("/api/auth/login", async (Login req, HttpContext ctx, Db db) =>
        {
            var errore = Results.Json(new { errori = new[] { "Nome utente o password non validi." } }, statusCode: 401);
            if (string.IsNullOrWhiteSpace(req.username) || string.IsNullOrEmpty(req.password)) return errore;
            using var c = await db.ApriAsync();
            var u = await c.QueryFirstOrDefaultAsync<(int id, string username, string? nome, string ruolo, string passwordHash, bool attivo, DateTime? bloccatoFino, int tentativiFalliti)>(
                "SELECT id, username, nome, ruolo, passwordHash, attivo, bloccatoFino, tentativiFalliti FROM previsio.Utenti WHERE username = @u", new { u = req.username.Trim() });
            if (u.id == 0 || !u.attivo) return errore;
            if (u.bloccatoFino is { } b && b > DateTime.UtcNow)
                return Results.Json(new { errori = new[] { "Troppi tentativi sbagliati: riprova tra qualche minuto." } }, statusCode: 429);
            if (!Password.Verifica(req.password, u.passwordHash))
            {
                // dopo 5 errori di fila l'utente resta bloccato 15 minuti
                await c.ExecuteAsync(@"UPDATE previsio.Utenti SET tentativiFalliti = tentativiFalliti + 1,
                    bloccatoFino = CASE WHEN tentativiFalliti + 1 >= 5 THEN DATEADD(MINUTE, 15, SYSUTCDATETIME()) ELSE bloccatoFino END WHERE id = @id", new { u.id });
                return errore;
            }
            await c.ExecuteAsync("UPDATE previsio.Utenti SET tentativiFalliti = 0, bloccatoFino = NULL, ultimoAccesso = SYSUTCDATETIME() WHERE id = @id", new { u.id });
            var id = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, u.username), new Claim("nome", u.nome ?? u.username), new Claim(ClaimTypes.Role, u.ruolo),
                new Claim(ClaimTypes.Email, u.username),
            }, Schema);
            var p = new ClaimsPrincipal(id);
            await ctx.SignInAsync(Schema, p, new AuthenticationProperties { IsPersistent = false });
            await Registro(db, u.username, "accesso", null);
            return Results.Json(Profilo(p));
        });
        app.MapPost("/api/auth/logout", async (HttpContext ctx) => { await ctx.SignOutAsync(Schema); return Results.Json(new { }); });
        app.MapGet("/api/auth/me", (HttpContext ctx) => Results.Json(Profilo(ctx.User))).RequireAuthorization(Lettura);

        app.MapGet("/api/utenti", async (Db db) =>
        {
            using var c = await db.ApriAsync();
            return Results.Json(await c.QueryAsync("SELECT id, username, nome, email, ruolo, attivo, ultimoAccesso FROM previsio.Utenti ORDER BY username"));
        }).RequireAuthorization(Admin);
        app.MapPost("/api/utenti", async (NuovoUtente u, HttpContext ctx, Db db) =>
        {
            var (ok, errore) = await SalvaUtenteAsync(db, u);
            if (!ok) return Results.BadRequest(new { errori = new[] { errore } });
            await Registro(db, Utente(ctx), "utente salvato", u.username);
            return Results.Json(new { });
        }).RequireAuthorization(Admin);
        app.MapPut("/api/utenti/{id:int}", async (int id, NuovoUtente u, HttpContext ctx, Db db) =>
        {
            var (ok, errore) = await SalvaUtenteAsync(db, u with { id = id });
            if (!ok) return Results.BadRequest(new { errori = new[] { errore } });
            await Registro(db, Utente(ctx), "utente salvato", u.username);
            return Results.Json(new { });
        }).RequireAuthorization(Admin);
    }

    public static async Task<(bool, string?)> SalvaUtenteAsync(Db db, NuovoUtente u)
    {
        var ruolo = (u.ruolo ?? "LETTURA").ToUpperInvariant();
        if (ruolo is not ("ADMIN" or "CONTABILE" or "LETTURA")) return (false, "Ruolo non valido.");
        if (string.IsNullOrWhiteSpace(u.username)) return (false, "Il nome utente è obbligatorio.");
        if (u.password is { Length: > 0 and < 10 }) return (false, "La password deve avere almeno 10 caratteri.");
        using var c = await db.ApriAsync();
        if (u.id is null or 0)
        {
            if (string.IsNullOrEmpty(u.password)) return (false, "Per un nuovo utente serve la password.");
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM previsio.Utenti WHERE username = @n", new { n = u.username.Trim() }) > 0)
                return (false, "Esiste già un utente con questo nome.");
            await c.ExecuteAsync("INSERT INTO previsio.Utenti (username, nome, email, ruolo, passwordHash, attivo) VALUES (@n, @nome, @email, @ruolo, @h, @att)",
                new { n = u.username.Trim(), u.nome, u.email, ruolo, h = Password.Hash(u.password), att = u.attivo ?? true });
        }
        else
        {
            await c.ExecuteAsync(@"UPDATE previsio.Utenti SET nome = @nome, email = @email, ruolo = @ruolo, attivo = @att,
                passwordHash = COALESCE(@h, passwordHash) WHERE id = @id",
                new { u.id, u.nome, u.email, ruolo, att = u.attivo ?? true, h = string.IsNullOrEmpty(u.password) ? null : Password.Hash(u.password) });
        }
        return (true, null);
    }

    public static async Task Registro(Db db, string? utente, string azione, string? dettaglio)
    {
        try
        {
            using var c = await db.ApriAsync();
            await c.ExecuteAsync("INSERT INTO previsio.Registro (utente, azione, dettaglio) VALUES (@utente, @azione, @dettaglio)",
                new { utente, azione, dettaglio = dettaglio is { Length: > 2000 } ? dettaglio[..2000] : dettaglio });
        }
        catch { /* il registro non deve mai bloccare l'operazione */ }
    }
}

/// <summary>Le date senza ora escono come "yyyy-MM-dd" (come le usa BERP), le altre in ISO senza fuso.</summary>
public sealed class DataSenzaOra : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        DateTime.Parse(reader.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.TimeOfDay == TimeSpan.Zero ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
}
