using System.Security.Claims;
using Dapper;
using Previsio.Core.Data;
using Previsio.Core.Prospetto;

namespace Previsio.Web;

/// <summary>
/// Pagina CFO su /cfo (cartella cfo/), API sotto /api/cfo: bilancio 2025 da compilare a mano e «Simula rating».
/// La popola «Esporta previsionale a CFO» del prospetto (POST /api/prospetto/cfo/esporta, solo ADMIN), che crea o aggiorna
/// l'utente del CFO (Cfo:Utente, predefinito «massimo») con la stessa password di chi esporta: si copia l'hash, la password non passa mai in chiaro.
/// L'utente del CFO vede solo /cfo (filtro in Program.cs).
/// </summary>
public static class CfoApi
{
    public const string Url = "/cfo";
    public const string Policy = "cfo";
    public static string Utente { get; private set; } = "massimo";

    public static void Configura(IConfiguration cfg) { if (cfg["Cfo:Utente"] is { Length: > 0 } u) Utente = u.Trim(); }

    public static bool EUtenteCfo(ClaimsPrincipal u) => string.Equals(u.Identity?.Name, Utente, StringComparison.OrdinalIgnoreCase);

    /// <summary>Percorsi che l'utente del CFO può aprire: la sua pagina, le sue API, accesso e uscita.</summary>
    public static bool PercorsoCfo(PathString p) =>
        p.StartsWithSegments(Url, StringComparison.OrdinalIgnoreCase) || p.StartsWithSegments("/api/cfo", StringComparison.OrdinalIgnoreCase)
        || p.StartsWithSegments("/api/auth", StringComparison.OrdinalIgnoreCase) || p.StartsWithSegments("/accedi", StringComparison.OrdinalIgnoreCase)
        || p.StartsWithSegments("/esci", StringComparison.OrdinalIgnoreCase) || p.StartsWithSegments("/salute", StringComparison.OrdinalIgnoreCase);

    static IResult Errore(string msg, int codice = 400) => Results.Json(new { errori = new[] { msg } }, statusCode: codice);

    /// <summary>Valori 2025 con cui l'esportazione popola la pagina: contabilità 2025 se c'è, altrimenti il bilancio 2025 inserito a mano, altrimenti l'ultimo della pagina CFO.</summary>
    static async Task<(Dictionary<string, decimal?> valori, string fonte)> ValoriEsportazioneAsync(Db db)
    {
        if (await ProspettoApi.ContabilitaAsync(db, Cfo.Anno) is { } c)
            return (BilancioPartenza.DaContabilita(c.voci, c.risultato).ToDictionary(x => x.Key, x => (decimal?)Math.Round(x.Value, 2)), "contabilità");
        var man = (await BilancioPartenza.LeggiAsync(db, Cfo.Anno)).valori;
        if (man.Values.Any(v => v is not null)) return (man.ToDictionary(x => x.Key, x => x.Value), "bilancio inserito a mano");
        if (await Cfo.UltimoAsync(db, Cfo.Anno) is { } u) return (u.valori, "pagina CFO");
        return (new(), "nessuno");
    }

    public static void Mappa(WebApplication app)
    {
        // esportazione dal prospetto: popola la pagina e prepara l'accesso del CFO
        app.MapPost("/api/prospetto/cfo/esporta", async (HttpContext ctx, Db db) =>
        {
            var chi = Accesso.Utente(ctx);
            using var c = await db.ApriAsync();
            var hash = await c.ExecuteScalarAsync<string?>("SELECT passwordHash FROM previsio.Utenti WHERE username = @u", new { u = chi });
            if (hash is null) return Errore("Utente non trovato.", 403);
            if (string.Equals(chi, Utente, StringComparison.OrdinalIgnoreCase)) return Errore("L'utente del CFO non può esportare.", 403);
            var esiste = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM previsio.Utenti WHERE username = @u", new { u = Utente }) > 0;
            if (esiste)
                await c.ExecuteAsync("UPDATE previsio.Utenti SET passwordHash = @hash, attivo = 1, tentativiFalliti = 0, bloccatoFino = NULL WHERE username = @u", new { u = Utente, hash });
            else
                await c.ExecuteAsync("INSERT INTO previsio.Utenti (username, nome, ruolo, passwordHash, attivo) VALUES (@u, @nome, 'LETTURA', @hash, 1)",
                    new { u = Utente, nome = "CFO", hash });
            var (valori, fonte) = await ValoriEsportazioneAsync(db);
            var settore = (await Cfo.UltimoAsync(db, Cfo.Anno))?.settore;
            await Cfo.SalvaAsync(db, Cfo.Anno, Cfo.Esportazione, valori, settore, chi);
            await Accesso.Registro(db, chi, "esporta-cfo", $"{Cfo.Anno}: valori da {fonte}; utente {Utente} {(esiste ? "aggiornato" : "creato")}");
            return Results.Json(new { url = Url + "/", utente = Utente, anno = Cfo.Anno, fonte, creato = !esiste });
        }).RequireAuthorization(Accesso.Admin);

        var api = app.MapGroup("/api/cfo").RequireAuthorization(Policy);

        api.MapGet("", async (Db db, HttpContext ctx) =>
        {
            var bilanci = new Dictionary<string, BilancioCfo?>();
            foreach (var a in Cfo.Anni) bilanci[a.ToString()] = await Cfo.UltimoAsync(db, a);
            return Results.Json(new
            {
                anni = Cfo.Anni, macro = BilancioPartenza.Macro, bilanci, utente = Accesso.Utente(ctx),
                settori = AnalisiRating.Settori.Select(x => new { codice = x.Key, x.Value.nome }), settorePredefinito = AnalisiRating.SettorePredefinito
            });
        });

        api.MapPut("/{anno:int}", async (int anno, SalvaCfo req, Db db, HttpContext ctx) =>
        {
            if (!Cfo.Anni.Contains(anno)) return Errore("Anno non previsto nella pagina CFO.");
            if (Cfo.Valida(req) is { } err) return Errore(err);
            await Cfo.SalvaAsync(db, anno, Cfo.Salvataggio, req.valori!, req.settore, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "cfo-bilancio", $"{anno}: {req.valori!.Count(v => v.Value is not null)} valori");
            return Results.Json(new { anno });
        });

        api.MapPost("/rating/{anno:int}", async (int anno, SalvaCfo req, Db db) =>
        {
            if (!Cfo.Anni.Contains(anno)) return Errore("Anno non previsto nella pagina CFO.");
            if (Cfo.Valida(req) is { } err) return Errore(err);
            var (r, settore) = await ProspettoApi.RatingAsync(db, anno, req.valori!, req.settore);
            return Results.Json(ProspettoApi.RatingJson(r, settore));
        });
    }
}
