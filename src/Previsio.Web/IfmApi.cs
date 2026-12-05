using Previsio.Core.Data;
using Previsio.Core.Ifm;

namespace Previsio.Web;

/// <summary>
/// API del cruscotto IFM, agli stessi indirizzi che aveva su tariffe.it (/admin/api/ifm/…), così l'interfaccia
/// del cruscotto non cambia. Leggono e scrivono le tabelle già esistenti dello schema ifm, senza spostarle.
/// </summary>
public static class IfmApi
{
    // il cruscotto si aspetta i nomi in camelCase (come su tariffe.it)
    static readonly System.Text.Json.JsonSerializerOptions Web = new(System.Text.Json.JsonSerializerDefaults.Web);

    public static void Mappa(WebApplication app)
    {
        // "Accedi" del cruscotto: fa entrare (o rientrare) e riporta alla pagina richiesta
        app.MapGet("/admin/ifm", (string? vai) => Results.Redirect("/ifm/index.html#" + (vai is "operazioni" or "prospettiva" ? vai : "tesoreria")))
            .RequireAuthorization(Accesso.Lettura);

        var api = app.MapGroup("/admin/api/ifm").RequireAuthorization(Accesso.Lettura);

        api.MapGet("/operazioni", async (HttpContext ctx, IOperazioniIfm ops) =>
            Results.Json(new { utente = Accesso.Utente(ctx), operazioni = await ops.ElencoAsync() }, Web));
        api.MapPost("/operazioni", async (OperazionePianificata op, HttpContext ctx, IOperazioniIfm ops) =>
        {
            var (n, errore) = RegoleOperazioniIfm.Valida(op);
            if (errore is not null) return Results.Json(new { errore }, Web, statusCode: 400);
            var salvata = await ops.SalvaAsync(n, Accesso.Utente(ctx));
            return salvata is null ? Results.NotFound(new { errore = "Operazione non trovata: forse è stata eliminata." }) : Results.Json(salvata, Web);
        }).RequireAuthorization(Accesso.Scrittura);
        api.MapDelete("/operazioni/{id:long}", async (long id, HttpContext ctx, IOperazioniIfm ops) =>
            await ops.EliminaAsync(id, Accesso.Utente(ctx)) ? Results.NoContent() : Results.NotFound()).RequireAuthorization(Accesso.Scrittura);

        api.MapGet("/tesoreria", async (HttpContext ctx, ITesoreriaIfm tes) =>
            Results.Json(new { utente = Accesso.Utente(ctx), oggi = DateTime.Today.ToString("yyyy-MM-dd"), mesiModificabili = RegoleTesoreriaIfm.MesiModificabili, celle = await tes.ElencoAsync() }, Web));
        api.MapPut("/tesoreria", async (CellaTesoreria[] celle, HttpContext ctx, ITesoreriaIfm tes) =>
        {
            var (valide, errore) = RegoleTesoreriaIfm.Valida(celle, DateTime.Today);
            if (errore is not null) return Results.Json(new { errore }, Web, statusCode: 400);
            await tes.SalvaAsync(valide, Accesso.Utente(ctx));
            return Results.Json(new { salvate = valide.Count, celle = await tes.ElencoAsync() }, Web);
        }).RequireAuthorization(Accesso.Scrittura);

        api.MapGet("/dati", async (IDatiIfm dati) =>
            Results.Json(new { tabelle = SchemaDatiIfm.Tabelle.Select(t => t.Nome), caricamenti = await dati.CaricamentiAsync() }, Web));
        api.MapGet("/dati/{tabella}", async (string tabella, IDatiIfm dati, Db db, ILoggerFactory log) =>
        {
            var t = SchemaDatiIfm.Trova(tabella);
            if (t is null) return Results.NotFound(new { errore = "Tabella sconosciuta." });
            var righe = await dati.RigheAsync(t);
            if (t.Nome is "entrate_mensili" or "costi_mensili")
            {
                // anni del prospetto finanziario: importi annui dal prospetto, mesi come in IFM (se il collegamento è attivo)
                try
                {
                    if (await ProspettoApi.CollegaIfmAsync(db, righe, t.Nome == "costi_mensili") is { } c)
                        return Results.Json(new { tabella = t.Nome, righe = c.righe, collegamento = new { c.scenario, c.anni, c.voci } }, Web);
                }
                catch (Exception ex) { log.CreateLogger("IFM").LogError(ex, "Collegamento IFM-prospetto non applicato"); }
            }
            return Results.Json(new { tabella = t.Nome, righe }, Web);
        });

        api.MapGet("/finanziamenti/modello", async (IDatiIfm dati) =>
        {
            var fin = await dati.ValoriAsync(FinanziamentiExcel.TabellaFinanziamenti);
            var rate = await dati.ValoriAsync(FinanziamentiExcel.TabellaRate);
            return Results.File(FinanziamentiExcel.Modello(fin, rate), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"finanziamenti-ifm-{DateTime.Today:yyyy-MM-dd}.xlsx");
        });
        api.MapPost("/finanziamenti/excel", async (HttpContext ctx, IDatiIfm dati, string? conferma, string? nome) =>
        {
            const long massimo = 10 * 1024 * 1024;
            var troppoGrande = Results.BadRequest(new { errori = new[] { "Il file supera 10 MB." } });
            if (ctx.Request.ContentLength is > massimo) return troppoGrande;
            using var file = new MemoryStream();
            var buffer = new byte[81920];
            int letti;
            while ((letti = await ctx.Request.Body.ReadAsync(buffer)) > 0)
            {
                file.Write(buffer, 0, letti);
                if (file.Length > massimo) return troppoGrande;
            }
            file.Position = 0;
            var tf = FinanziamentiExcel.TabellaFinanziamenti;
            var tr = FinanziamentiExcel.TabellaRate;
            var esito = FinanziamentiExcel.Elabora(file, await dati.ValoriAsync(tf), await dati.ValoriAsync(tr));
            if (esito.Errori.Count > 0) return Results.BadRequest(new { errori = esito.Errori.Take(50), altri = Math.Max(0, esito.Errori.Count - 50) });
            var salvato = false;
            if ((conferma is "1" or "true" or "True") && esito.CiSonoModifiche)
            {
                var origine = "Excel " + Path.GetFileName(string.IsNullOrWhiteSpace(nome) ? "finanziamenti.xlsx" : nome);
                await dati.SostituisciAsync([(tf, esito.Finanziamenti), (tr, esito.Rate)], origine.Length > 380 ? origine[..380] : origine, Accesso.Utente(ctx));
                salvato = true;
            }
            return Results.Json(new { salvato, modifiche = esito.CiSonoModifiche, contratti = esito.Contratti, nonNelFile = esito.NonNelFile }, Web);
        }).RequireAuthorization(Accesso.Scrittura);
    }
}
