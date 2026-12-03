using System.IO.Compression;
using System.Net;
using System.Text;
using Dapper;
using Previsio.Core.Berp;
using Previsio.Core.Data;

namespace Previsio.Web;

/// <summary>
/// Pagina «Incassi da CSV» (/incassi, ruoli ADMIN e CONTABILE): si carica il CSV delle fatture pagate e si vede la simulazione
/// dell'import (IncassiFatture), con il report riga per riga da scaricare. Solo simulazione: nel database non si scrive nulla.
/// Il browser manda il file compresso (gzip): un CSV di 30 MB diventa pochi MB e resta sotto il limite di IIS.
/// I report stanno nella cartella temporanea del server e si scaricano per un giorno.
/// </summary>
public static class IncassiApi
{
    static string CartellaReport => Path.Combine(Path.GetTempPath(), "previsio-incassi");

    public static void Mappa(WebApplication app)
    {
        app.MapGet("/incassi", async (HttpContext ctx, Db db) =>
        {
            using var c = await db.ApriAsync();
            var banche = (await c.QueryAsync<(int id, string codice, string descrizione, string? iban, int? contoId, bool attivo)>(
                "SELECT id, codice, descrizione, iban, contoId, attivo FROM berp.Banche ORDER BY descrizione")).ToList();
            var casse = (await c.QueryAsync<(string codice, string descrizione)>(
                "SELECT codice, descrizione FROM berp.Conti WHERE movimentabile = 1 AND attivo = 1 AND descrizione LIKE N'%cassa%' ORDER BY codice")).ToList();
            return Results.Content(Pagina(banche, casse), "text/html; charset=utf-8");
        }).RequireAuthorization(Accesso.Scrittura);

        app.MapPost("/api/incassi/simula", async (HttpContext ctx, Db db, string? banca, string? bancaCarte, string? contoCassa) =>
        {
            Directory.CreateDirectory(CartellaReport);
            foreach (var vecchio in Directory.EnumerateFiles(CartellaReport, "*.csv").Where(f => File.GetCreationTimeUtc(f) < DateTime.UtcNow.AddDays(-1)))
                try { File.Delete(vecchio); } catch (IOException) { }
            var id = Guid.NewGuid();
            var log = new List<string>();
            try
            {
                // il corpo si legge tutto in memoria in modo asincrono (Kestrel non permette letture sincrone), poi si analizza
                var dati = new MemoryStream();
                if (ctx.Request.Headers["X-Gzip"] == "1")
                {
                    await using var gz = new GZipStream(ctx.Request.Body, CompressionMode.Decompress, leaveOpen: true);
                    await gz.CopyToAsync(dati);
                }
                else await ctx.Request.Body.CopyToAsync(dati);
                if (dati.Length == 0) return Results.Json(new { errori = new[] { "Il file è vuoto." } }, statusCode: 400);
                dati.Position = 0;
                using var csv = new StreamReader(dati, Encoding.UTF8);
                int n;
                await using (var w = new StreamWriter(Path.Combine(CartellaReport, $"{id}.csv"), false, new UTF8Encoding(true)))
                    n = await IncassiFatture.SimulaAsync(db, csv, w, Vuoto(banca), Vuoto(bancaCarte), Vuoto(contoCassa), log.Add);
                await Accesso.Registro(db, Accesso.Utente(ctx), "simulazione incassi", $"{n} da registrare");
                return Results.Json(new { righe = log, report = id, daRegistrare = n });
            }
            catch (Exception e) when (e is ArgumentException or InvalidDataException or FormatException or FileNotFoundException)
            {
                return Results.Json(new { errori = new[] { e.Message }, righe = log }, statusCode: 400);
            }
            catch (Exception e)
            {
                return Results.Json(new { errori = new[] { $"Simulazione non riuscita: {e.Message}" }, righe = log }, statusCode: 500);
            }
        }).RequireAuthorization(Accesso.Scrittura).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(200_000_000));

        app.MapGet("/api/incassi/report/{id:guid}", (Guid id) =>
        {
            var f = Path.Combine(CartellaReport, $"{id}.csv");
            return File.Exists(f) ? Results.File(f, "text/csv; charset=utf-8", $"incassi_simulazione_{DateTime.Now:yyyyMMdd_HHmm}.csv") : Results.NotFound();
        }).RequireAuthorization(Accesso.Scrittura);
    }

    static string? Vuoto(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    static string Pagina(List<(int id, string codice, string descrizione, string? iban, int? contoId, bool attivo)> banche, List<(string codice, string descrizione)> casse)
    {
        var opzioniCassa = "<option value=\"\">(nessuno: restano da decidere)</option>" + string.Concat(casse.Select((k, i) =>
            $"<option value=\"{WebUtility.HtmlEncode(k.codice)}\"{(i == 0 ? " selected" : "")}>" + WebUtility.HtmlEncode($"{k.codice} · {k.descrizione}") + "</option>"));
        string Opzioni(string? preferita) => "<option value=\"\">(nessuna: restano da decidere)</option>" + string.Concat(banche.Where(b => b.attivo).Select(b =>
            $"<option value=\"{b.id}\"{(preferita is not null && (b.iban ?? "").Replace(" ", "").Equals(preferita, StringComparison.OrdinalIgnoreCase) ? " selected" : "")}>" +
            WebUtility.HtmlEncode($"{b.descrizione} · {b.iban}{(b.contoId is null ? " (senza conto contabile)" : "")}") + "</option>"));
        return $$"""
            <!doctype html><html lang="it"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Previsio · Incassi da CSV</title>{{Pagine.Stile}}
            <style>main{max-width:980px}form{max-width:none}select{width:100%;padding:10px;border:1px solid var(--bordo);border-radius:8px;background:var(--sfondo);color:var(--testo);font:inherit}
            button{width:auto;padding:11px 22px}button:disabled{opacity:.6;cursor:wait}
            pre{background:var(--carta);border:1px solid var(--bordo);border-radius:12px;padding:16px;overflow-x:auto;font:13px/1.45 ui-monospace,Consolas,monospace;white-space:pre}
            .nota{color:var(--tenue);font-size:14px}.ok{margin:16px 0}.ok a{color:var(--accento);font-weight:600}</style></head><body><main>
            <h1>Incassi da CSV</h1>
            <p class="sotto">Simulazione dell'import dei pagamenti delle fatture attive. <b>Non scrive nulla nel database.</b></p>
            <form id="f">
              <label for="file">File CSV delle fatture pagate (separatore «;», 16 o 23 colonne)</label>
              <input id="file" type="file" accept=".csv,text/csv" required>
              <label for="carte">Banca dei pagamenti con carta</label>
              <select id="carte">{{Opzioni("IT29T0103014500000002794414")}}</select>
              <label for="cassa">Conto di cassa per PayPal e contanti</label>
              <select id="cassa">{{opzioniCassa}}</select>
              <label for="banca">Banca per gli altri incassi senza banca (mai usata per PayPal, carta e contanti)</label>
              <select id="banca">{{Opzioni(null)}}</select>
              <button id="vai">Avvia la simulazione</button>
              <div class="errore" id="e"></div>
              <p class="nota">Un file di 120.000 righe richiede circa un minuto. Le righe escluse o da decidere si possono importare più avanti: le fatture già incassate vengono saltate.</p>
            </form>
            <div id="esito"></div>
            <p class="piede"><a href="/">Torna a Previsio</a></p>
            <script>
            document.getElementById('f').addEventListener('submit', async ev => {
              ev.preventDefault();
              const file = document.getElementById('file').files[0], bottone = document.getElementById('vai'), err = document.getElementById('e'), esito = document.getElementById('esito');
              if (!file) return;
              err.textContent = ''; esito.innerHTML = ''; bottone.disabled = true; bottone.textContent = 'Simulazione in corso…';
              try {
                let corpo = file, intestazioni = {'X-BERP': '1', 'Content-Type': 'text/csv'};
                if ('CompressionStream' in window) {
                  corpo = await new Response(file.stream().pipeThrough(new CompressionStream('gzip'))).blob();
                  intestazioni['X-Gzip'] = '1';
                }
                const q = new URLSearchParams({bancaCarte: document.getElementById('carte').value, contoCassa: document.getElementById('cassa').value, banca: document.getElementById('banca').value});
                const r = await fetch('/api/incassi/simula?' + q, {method: 'POST', headers: intestazioni, body: corpo});
                let d = {}; try { d = await r.json(); } catch {}
                if (!r.ok) { err.textContent = (d.errori && d.errori[0]) || ('Errore ' + r.status + (r.status === 413 ? ': file troppo grande' : '')); }
                const pre = document.createElement('pre'); pre.textContent = (d.righe || []).join('\n');
                if (d.report) {
                  const ok = document.createElement('p'); ok.className = 'ok';
                  ok.innerHTML = '<a href="/api/incassi/report/' + d.report + '">Scarica il report riga per riga (CSV)</a>';
                  esito.appendChild(ok);
                }
                if (pre.textContent) esito.appendChild(pre);
              } catch (x) { err.textContent = 'Simulazione non riuscita: ' + x.message; }
              finally { bottone.disabled = false; bottone.textContent = 'Avvia la simulazione'; }
            });
            </script></main></body></html>
            """;
    }
}
