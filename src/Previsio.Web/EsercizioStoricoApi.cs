using System.IO.Compression;
using Previsio.Core.Berp;
using Previsio.Core.Data;

namespace Previsio.Web;

/// <summary>
/// Pagina «Importa esercizio» (/importa-esercizio, solo ADMIN): carica un esercizio storico del gestionale precedente da un file
/// preparato fuori dal sito (JSON, anche compresso .json.gz). Prima la simulazione (stessi controlli, nessuna scrittura), poi
/// «Registra l'esercizio» con conferma. Si aggiunge solo ciò che manca; un esercizio già presente non si ricarica (EsercizioStorico).
/// Con la casella «solo finanziamenti» completa i finanziamenti di un esercizio già caricato (EsercizioStorico.CompletaFinanziamentiAsync).
/// </summary>
public static class EsercizioStoricoApi
{
    public static void Mappa(WebApplication app)
    {
        app.MapGet("/importa-esercizio", () => Results.Content(Pagina(), "text/html; charset=utf-8")).RequireAuthorization(Accesso.Admin);

        app.MapPost("/api/importa-esercizio", async (HttpContext ctx, Db db, bool? simulazione, int? conferma, bool? soloFinanziamenti) =>
        {
            try
            {
                // il corpo si legge tutto in memoria in modo asincrono; compresso (gzip) se lo dice l'header o se inizia con 1F 8B
                var dati = new MemoryStream();
                await ctx.Request.Body.CopyToAsync(dati);
                if (dati.Length == 0) return Results.Json(new { errori = new[] { "Il file è vuoto." } }, statusCode: 400);
                dati.Position = 0;
                var buf = dati.GetBuffer();
                Stream json = dati;
                if (ctx.Request.Headers["X-Gzip"] == "1" || (dati.Length > 2 && buf[0] == 0x1F && buf[1] == 0x8B))
                {
                    var chiaro = new MemoryStream();
                    await using (var gz = new GZipStream(dati, CompressionMode.Decompress, leaveOpen: true)) await gz.CopyToAsync(chiaro);
                    chiaro.Position = 0;
                    json = chiaro;
                }
                var contenuto = await EsercizioStorico.LeggiAsync(json);
                var errori = EsercizioStorico.Controlla(contenuto);
                if (errori.Count > 0) return Results.Json(new { errori }, statusCode: 400);
                var sim = simulazione != false;
                if (!sim && conferma != contenuto.anno)
                    return Results.Json(new { errori = new[] { $"Per registrare serve la conferma dell'esercizio {contenuto.anno}." } }, statusCode: 400);
                var utente = ctx.User.Identity?.Name ?? "?";
                var solo = soloFinanziamenti == true;
                var esito = solo ? await EsercizioStorico.CompletaFinanziamentiAsync(db, contenuto, sim, utente)
                                 : await EsercizioStorico.CaricaAsync(db, contenuto, sim, utente);
                return Results.Json(new { esito.anno, esito.simulazione, esito.righe, fonte = contenuto.fonte, soloFinanziamenti = solo });
            }
            catch (InvalidDataException ex) { return Results.Json(new { errori = new[] { ex.Message } }, statusCode: 400); }
            catch (System.Text.Json.JsonException ex) { return Results.Json(new { errori = new[] { "Il file non è un JSON valido: " + ex.Message } }, statusCode: 400); }
        }).RequireAuthorization(Accesso.Admin);
    }

    static string Pagina() => $$"""
        <!doctype html><html lang="it"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>Previsio · Importa esercizio</title>{{Pagine.Stile}}
        <style>main{max-width:980px}form{max-width:none}button{width:auto;padding:11px 22px}button:disabled{opacity:.6;cursor:wait}
        pre{background:var(--carta);border:1px solid var(--bordo);border-radius:12px;padding:16px;overflow-x:auto;font:13px/1.45 ui-monospace,Consolas,monospace;white-space:pre-wrap}
        .nota{color:var(--tenue);font-size:14px}.conferma{border:1px solid var(--bordo);border-radius:12px;padding:16px;margin:16px 0;background:var(--carta)}
        .conferma button+button{margin-left:8px}
        .casella{display:flex;gap:8px;align-items:flex-start;font-weight:400;margin:10px 0 14px}.casella input{width:auto;margin-top:3px}</style></head><body><main>
        <h1>Importa esercizio</h1>
        <p class="sotto">Carica un esercizio passato del gestionale precedente (giornale Sysdat) preparato con gli strumenti in <code>strumenti/import-sysdat</code>.
        Si aggiungono solo conti, causali e registri che mancano; un esercizio già presente non viene ricaricato e <b>non si cancella niente</b>.</p>
        <form id="f">
          <label for="file">File dell'esercizio (.json o .json.gz)</label>
          <input id="file" type="file" accept=".json,.gz,application/json,application/gzip" required>
          <label class="casella"><input id="soloFin" type="checkbox"> Esercizio già caricato: completa solo i finanziamenti
            (crea quelli che mancano, anche estinti, con stock e movimenti dell'anno)</label>
          <button id="vai">Avvia la simulazione</button>
          <div class="errore" id="e"></div>
          <p class="nota">La simulazione fa tutti i controlli e il caricamento completo, poi annulla: nel database non resta niente.</p>
        </form>
        <div id="conferma" class="conferma" style="display:none"></div>
        <div id="esito"></div>
        <p class="piede"><a href="/">Torna a Previsio</a></p>
        <script>
        let ultimo = null;
        async function invia(simulazione, anno) {
          const file = document.getElementById('file').files[0];
          let corpo = file, h = {'X-BERP': '1', 'Content-Type': 'application/octet-stream'};
          if (/\.gz$/i.test(file.name)) h['X-Gzip'] = '1';
          else if ('CompressionStream' in window) { corpo = await new Response(file.stream().pipeThrough(new CompressionStream('gzip'))).blob(); h['X-Gzip'] = '1'; }
          const q = new URLSearchParams({simulazione: simulazione ? 'true' : 'false'}); if (anno) q.set('conferma', anno);
          if (document.getElementById('soloFin').checked) q.set('soloFinanziamenti', 'true');
          const r = await fetch('/api/importa-esercizio?' + q, {method: 'POST', headers: h, body: corpo});
          let d = {}; try { d = await r.json(); } catch {}
          return {ok: r.ok, stato: r.status, d};
        }
        function mostra(d) {
          const esito = document.getElementById('esito'); esito.innerHTML = '';
          const pre = document.createElement('pre');
          pre.textContent = (d.fonte ? d.fonte + '\n\n' : '') + (d.righe || []).join('\n');
          esito.appendChild(pre);
        }
        function chiediConferma(anno, soloFin) {
          const cosa = soloFin ? 'i finanziamenti dell\'esercizio ' + anno : 'l\'esercizio ' + anno;
          const box = document.getElementById('conferma');
          box.innerHTML = '';
          const p = document.createElement('p'); p.innerHTML = 'La simulazione è andata a buon fine. Vuoi <b>registrare ' + cosa + '</b> nel database?';
          const si = document.createElement('button'); si.textContent = 'Sì, registra ' + cosa;
          const no = document.createElement('button'); no.textContent = 'Annulla'; no.className = 'secondario';
          no.onclick = () => { box.style.display = 'none'; };
          si.onclick = async () => {
            si.disabled = true; no.disabled = true; si.textContent = 'Registrazione in corso…';
            const err = document.getElementById('e'); err.textContent = '';
            try {
              const x = await invia(false, anno);
              if (!x.ok) { err.textContent = (x.d.errori && x.d.errori[0]) || ('Errore ' + x.stato); }
              else { mostra(x.d); box.innerHTML = soloFin ? '<p><b>Finanziamenti dell\'esercizio ' + anno + ' registrati.</b> Li trovi in BERP nella pagina Finanziamenti.</p>'
                : '<p><b>Esercizio ' + anno + ' registrato.</b> Lo trovi in BERP scegliendo l\'esercizio ' + anno + '.</p>'; return; }
            } catch (z) { err.textContent = 'Registrazione non riuscita: ' + z.message; }
            si.disabled = false; no.disabled = false; si.textContent = 'Sì, registra ' + cosa;
          };
          box.append(p, si, no); box.style.display = 'block';
        }
        document.getElementById('f').addEventListener('submit', async ev => {
          ev.preventDefault();
          const bottone = document.getElementById('vai'), err = document.getElementById('e');
          if (!document.getElementById('file').files[0]) return;
          err.textContent = ''; document.getElementById('esito').innerHTML = ''; document.getElementById('conferma').style.display = 'none';
          bottone.disabled = true; bottone.textContent = 'Simulazione in corso…';
          try {
            const x = await invia(true);
            if (!x.ok) { err.textContent = (x.d.errori && x.d.errori.join(' ')) || ('Errore ' + x.stato + (x.stato === 413 ? ': file troppo grande' : '')); }
            else { mostra(x.d); chiediConferma(x.d.anno, !!x.d.soloFinanziamenti); }
          } catch (z) { err.textContent = 'Simulazione non riuscita: ' + z.message; }
          finally { bottone.disabled = false; bottone.textContent = 'Avvia la simulazione'; }
        });
        </script>
        </main></body></html>
        """;
}
