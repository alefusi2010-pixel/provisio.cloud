using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.FileProviders;
using Previsio.Core.Data;
using Previsio.Core.Ifm;
using Previsio.Web;
using Previsio.Web.Berp;
using Previsio.Web.Ruffini;

var builder = WebApplication.CreateBuilder(args);

// Configurazione fuori dal repository: sul server C:\Previsio\config\appsettings.Production.json (stringa di connessione).
var cartellaConfig = builder.Configuration["CartellaConfig"] ?? (OperatingSystem.IsWindows() ? @"C:\Previsio\config" : null);
if (cartellaConfig is not null && File.Exists(Path.Combine(cartellaConfig, "appsettings.Production.json")))
    builder.Configuration.AddJsonFile(Path.Combine(cartellaConfig, "appsettings.Production.json"), optional: true, reloadOnChange: false);

var cs = builder.Configuration.GetConnectionString("Previsio")
         ?? throw new InvalidOperationException("Manca ConnectionStrings:Previsio (C:\\Previsio\\config\\appsettings.Production.json).");
builder.Services.AddSingleton(new Db(cs));
builder.Services.AddSingleton<IOperazioniIfm, SqlOperazioniIfm>();
builder.Services.AddSingleton<ITesoreriaIfm, SqlTesoreriaIfm>();
builder.Services.AddSingleton<IDatiIfm, SqlDatiIfm>();
builder.Services.AddSingleton<RuffiniClaude>();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    // BERP usa già i nomi camelCase nelle colonne: niente conversione dei nomi, date senza ora come yyyy-MM-dd
    o.SerializerOptions.PropertyNamingPolicy = null;
    o.SerializerOptions.DictionaryKeyPolicy = null;
    o.SerializerOptions.Converters.Add(new DataSenzaOra());
    o.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString;
});

// Chiavi dei cookie di accesso salvate su disco (C:\Previsio\config\chiavi-accesso): così un aggiornamento del sito o un riavvio del pool
// non fa scadere l'accesso di chi sta lavorando. Se la cartella non è scrivibile restano quelle predefinite.
if (cartellaConfig is not null && Directory.Exists(cartellaConfig))
{
    var chiavi = Path.Combine(cartellaConfig, "chiavi-accesso");
    try
    {
        Directory.CreateDirectory(chiavi);
        var prova = Path.Combine(chiavi, ".prova");
        File.WriteAllText(prova, "");
        File.Delete(prova);
        builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(chiavi)).SetApplicationName("Previsio");
    }
    catch (Exception ex) { Console.Error.WriteLine($"Chiavi di accesso non salvate su disco ({chiavi}): {ex.Message}"); }
}

builder.Services.AddAuthentication(Accesso.Schema).AddCookie(Accesso.Schema, o =>
{
    o.Cookie.Name = "previsio";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(10);
    o.SlidingExpiration = true;
    o.LoginPath = "/accedi";
    o.Events.OnRedirectToLogin = ctx =>
    {
        // le API rispondono 401 (le interfacce mostrano il login), le pagine portano alla pagina di accesso
        if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/admin/api"))
        { ctx.Response.StatusCode = 401; return Task.CompletedTask; }
        ctx.Response.Redirect(ctx.RedirectUri);
        return Task.CompletedTask;
    };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorization(o =>
{
    o.AddPolicy(Accesso.Lettura, p => p.RequireAuthenticatedUser());
    o.AddPolicy(Accesso.Scrittura, p => p.RequireRole("ADMIN", "CONTABILE"));
    o.AddPolicy(Accesso.Admin, p => p.RequireRole("ADMIN"));
    o.AddPolicy(CfoApi.Policy, p => p.RequireAssertion(c => CfoApi.EUtenteCfo(c.User) || c.User.IsInRole("ADMIN")));
});

var app = builder.Build();
CfoApi.Configura(app.Configuration);

// Dietro Cloudflare: il sito riceve http dal proxy, ma l'header X-Forwarded-Proto dice come è arrivato il visitatore.
// Se è arrivato in https il sito lo sa (cookie Secure, link corretti); se è arrivato in http lo rimanda a https.
// Le richieste dirette al server (senza header, es. il controllo di aggiorna.ps1 su localhost) restano come sono.
app.Use(async (ctx, next) =>
{
    var proto = ctx.Request.Headers["X-Forwarded-Proto"].ToString();
    if (proto.Equals("https", StringComparison.OrdinalIgnoreCase)) ctx.Request.Scheme = "https";
    else if (proto.Equals("http", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Response.Redirect($"https://{ctx.Request.Host}{ctx.Request.PathBase}{ctx.Request.Path}{ctx.Request.QueryString}", permanent: true);
        return;
    }
    if (ctx.Request.IsHttps) ctx.Response.Headers["Strict-Transport-Security"] = "max-age=31536000";
    await next();
});

app.UseAuthentication();
app.UseAuthorization();

// Le scritture via API richiedono la stessa origine (o l'header X-BERP che solo l'interfaccia di BERP manda):
// insieme al cookie SameSite=Strict blocca le richieste da altri siti. Eccezione: l'invio dei movimenti bancari dallo script
// Import-Movimenti.ps1, che non usa il cookie ma la chiave Prospetto:ChiaveMovimenti (controllata dalla rotta).
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path;
    if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
        && (p.StartsWithSegments("/api") || p.StartsWithSegments("/admin/api"))
        && !Accesso.StessaOrigine(ctx.Request) && ctx.Request.Headers["X-BERP"] != "1"
        && !(p == "/api/prospetto/movimenti/invio" && ctx.Request.Headers.ContainsKey("X-Chiave")))
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    if (p.StartsWithSegments("/api") || p.StartsWithSegments("/admin/api")) ctx.Response.Headers.CacheControl = "no-store";
    await next();
});
// Diario Ruffini (/RUFFINI): pubblico e senza accesso, come chiesto. Le scritture però solo dalla stessa origine,
// così un altro sito non può modificare date e materiali né consumare la chiave di Claude.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments(RuffiniApi.Url + "/api"))
    {
        if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method) && !Accesso.StessaOrigine(ctx.Request))
        { ctx.Response.StatusCode = 403; return; }
        ctx.Response.Headers.CacheControl = "no-store";
    }
    await next();
});

// Prospetto finanziario: anche la pagina solo dopo l'accesso (i dati stanno in prospetto.Voci e arrivano da /api/prospetto, che chiede il login)
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments(ProspettoApi.Url, StringComparison.OrdinalIgnoreCase) && ctx.User.Identity?.IsAuthenticated != true)
    {
        ctx.Response.Redirect("/accedi?ReturnUrl=" + Uri.EscapeDataString(ProspettoApi.Url + "/"));
        return;
    }
    await next();
});

// Pagina CFO: solo dopo l'accesso. L'utente del CFO (Cfo:Utente) vede solo /cfo: le altre pagine lo riportano lì, le altre API rispondono 403.
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path;
    if (p.StartsWithSegments(CfoApi.Url, StringComparison.OrdinalIgnoreCase) && ctx.User.Identity?.IsAuthenticated != true)
    {
        ctx.Response.Redirect("/accedi?ReturnUrl=" + Uri.EscapeDataString(CfoApi.Url + "/"));
        return;
    }
    if (ctx.User.Identity?.IsAuthenticated == true && CfoApi.EUtenteCfo(ctx.User) && !CfoApi.PercorsoCfo(p))
    {
        if (p.StartsWithSegments("/api") || p.StartsWithSegments("/admin/api") || p.StartsWithSegments(RuffiniApi.Url + "/api")) ctx.Response.StatusCode = 403;
        else ctx.Response.Redirect(CfoApi.Url + "/");
        return;
    }
    await next();
});

// ---------------- Interfacce statiche ----------------
var cartellaApp = new[]
{
    Path.Combine(app.Environment.ContentRootPath, "app"),                                   // sito pubblicato
    Path.Combine(AppContext.BaseDirectory, "app"),                                          // bin di dotnet run
}.FirstOrDefault(Directory.Exists);
string? Cartella(string nome)
{
    var c = cartellaApp is null ? null : Path.Combine(cartellaApp, nome);
    if (c is not null && Directory.Exists(c)) return c;
    var repo = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "..", nome)); // dal repository
    return Directory.Exists(repo) ? repo : null;
}
// vecchio indirizzo del cruscotto (tariffe.vip/IFM) → nuovo. Confronto sensibile alle maiuscole: le rotte
// MapGet non lo sono, e una rotta "/IFM/{*resto}" catturava anche "/ifm/", impediva ai file statici di rispondere
// e rimandava all'infinito a "/ifm/" (ERR_TOO_MANY_REDIRECTS).
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path.Value ?? "";
    if (p == "/IFM" || p.StartsWith("/IFM/", StringComparison.Ordinal))
    {
        ctx.Response.Redirect("/ifm/" + p[Math.Min(p.Length, 5)..] + ctx.Request.QueryString);
        return;
    }
    await next();
});
// ifm/data non si serve mai: i dati del cruscotto stanno nel database
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/ifm/data", StringComparison.OrdinalIgnoreCase)) { ctx.Response.StatusCode = 404; return; }
    await next();
});
foreach (var (nome, url) in new[] { ("ifm", "/ifm"), ("berp", "/berp"), ("ruffini", RuffiniApi.Url), ("prospetto_finanziario", ProspettoApi.Url), ("cfo", CfoApi.Url) })
{
    var dir = Cartella(nome);
    if (dir is null) continue;
    var fp = new PhysicalFileProvider(dir);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fp, RequestPath = url });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = fp,
        RequestPath = url,
        OnPrepareResponse = c =>
        {
            // in cache a lungo solo i file con l'hash nel nome (es. cbi-B3MSYIDb.js) o chiamati con ?v=:
            // gli altri (berp-app.js, berp.css...) il browser li ricontrolla, così un aggiornamento si vede subito
            var conHash = System.Text.RegularExpressions.Regex.IsMatch(c.File.Name, @"-[A-Za-z0-9_]{8}\.(js|css)$") || (c.Context.Request.Query.ContainsKey("v") && c.File.Name != "config.js");
            c.Context.Response.Headers.CacheControl = conHash ? "public, max-age=604800" : "no-cache";
        }
    });
}

// ---------------- Pagine: home e accesso ----------------
app.MapGet("/", (HttpContext ctx) => ctx.User.Identity?.IsAuthenticated == true
    ? Results.Content(Pagine.Home(ctx.User), "text/html; charset=utf-8")
    : Results.Redirect("/accedi"));
app.MapGet("/accedi", (string? ReturnUrl) => Results.Content(Pagine.Accedi(ReturnUrl), "text/html; charset=utf-8"));
app.MapGet("/esci", async (HttpContext ctx) => { await ctx.SignOutAsync(Accesso.Schema); return Results.Redirect("/accedi"); });

// ---------------- API ----------------
// controllo rapido per chi installa: risponde ok solo se il database risponde (nessun dato esposto)
app.MapGet("/salute", async (Db db) =>
{
    try { using var c = await db.ApriAsync(); await Dapper.SqlMapper.ExecuteScalarAsync<int>(c, "SELECT 1"); return Results.Json(new { stato = "ok" }); }
    catch { return Results.Json(new { stato = "database non raggiungibile" }, statusCode: 503); }
});
Accesso.Mappa(app);       // /api/auth/*, /api/utenti
IfmApi.Mappa(app);        // /admin/api/ifm/* (stessi indirizzi di prima: l'interfaccia del cruscotto non cambia)
BerpApi.Mappa(app);       // /api/* del gestionale
NewsApi.Mappa(app);       // /api/news/* box delle news fiscali e archivio
RuffiniApi.Mappa(app);    // /RUFFINI/api/* diario di interrogazioni e verifiche (pubblico)
IncassiApi.Mappa(app);    // /incassi e /api/incassi/*: simulazione dell'import degli incassi da CSV
EsercizioStoricoApi.Mappa(app); // /importa-esercizio e /api/importa-esercizio: esercizi storici di Sysdat (solo ADMIN)
PianoContiApi.Mappa(app); // /piano-conti e /api/piano-conti: piano dei conti nuovo da un esercizio in poi (solo ADMIN)
ProspettoApi.Mappa(app);  // /api/prospetto/*: prospetto finanziario 2027–2030 (pagina su /prospetto_finanziario)
CfoApi.Mappa(app);        // /api/cfo/*: pagina CFO (/cfo) con il bilancio 2025 e la simulazione del rating

app.Run();
