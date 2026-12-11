using System.IO.Compression;
using Dapper;
using Previsio.Core.Berp;
using Previsio.Core.Data;

namespace Previsio.Web;

/// <summary>
/// Pagina «Piano dei conti nuovo» (/piano-conti, solo ADMIN): applica un piano dei conti da un esercizio in poi, da un file
/// preparato con strumenti/import-sysdat/piano_conti.py (JSON, anche .json.gz). Prima la simulazione, poi «Applica» con la
/// conferma dell'esercizio. Ricaricando un file con il raccordo corretto, le righe si spostano di nuovo (PianoConti).
/// GET /api/piano-conti/raccordo: il raccordo in uso, con le descrizioni, da scaricare e controllare.
/// </summary>
public static class PianoContiApi
{
    public static void Mappa(WebApplication app)
    {
        app.MapGet("/piano-conti", () => Results.Content(Pagina(), "text/html; charset=utf-8")).RequireAuthorization(Accesso.Admin);

        app.MapGet("/api/piano-conti/raccordo", async (Db db) =>
        {
            await using var c = await db.ApriAsync();
            var righe = await c.QueryAsync(@"SELECT rc.codiceVecchio, kv.descrizione AS descrizioneVecchio, rc.codiceNuovo, kn.descrizione AS descrizioneNuovo,
                    rc.dal, rc.criterio, rc.aggiornatoIl, rc.aggiornatoDa
                FROM berp.RaccordoConti rc LEFT JOIN berp.Conti kv ON kv.codice = rc.codiceVecchio LEFT JOIN berp.Conti kn ON kn.codice = rc.codiceNuovo
                ORDER BY rc.codiceVecchio");
            return Results.Json(righe);
        }).RequireAuthorization(Accesso.Admin);

        app.MapPost("/api/piano-conti", async (HttpContext ctx, Db db, bool? simulazione, int? conferma) =>
        {
            try
            {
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
                var contenuto = await PianoConti.LeggiAsync(json);
                var errori = PianoConti.Controlla(contenuto);
                if (errori.Count > 0) return Results.Json(new { errori }, statusCode: 400);
                var sim = simulazione != false;
                if (!sim && conferma != contenuto.dal)
                    return Results.Json(new { errori = new[] { $"Per applicare il piano serve la conferma dell'esercizio {contenuto.dal}." } }, statusCode: 400);
                var esito = await PianoConti.EseguiAsync(db, contenuto, sim, ctx.User.Identity?.Name ?? "?");
                if (!sim && esito.bloccanti.Count > 0) return Results.Json(new { errori = esito.bloccanti, esito.righe }, statusCode: 400);
                return Results.Json(new { esito.dal, esito.simulazione, esito.righe, esito.bloccanti, nome = contenuto.nome, fonte = contenuto.fonte });
            }
            catch (InvalidDataException ex) { return Results.Json(new { errori = new[] { ex.Message } }, statusCode: 400); }
            catch (System.Text.Json.JsonException ex) { return Results.Json(new { errori = new[] { "Il file non è un JSON valido: " + ex.Message } }, statusCode: 400); }
        }).RequireAuthorization(Accesso.Admin);
    }

    static string Pagina() => $$"""
        <!doctype html><html lang="it"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>Previsio · Piano dei conti nuovo</title>{{Pagine.Stile}}
        <style>main{max-width:1080px}form{max-width:none}button{width:auto;padding:11px 22px}button:disabled{opacity:.6;cursor:wait}
        pre{background:var(--carta);border:1px solid var(--bordo);border-radius:12px;padding:16px;overflow-x:auto;font:13px/1.45 ui-monospace,Consolas,monospace;white-space:pre-wrap;max-height:60vh}
        .nota{color:var(--tenue);font-size:14px}.conferma{border:1px solid var(--bordo);border-radius:12px;padding:16px;margin:16px 0;background:var(--carta)}
        .conferma button+button{margin-left:8px}.blocco{border-left:4px solid #b42318;padding:8px 12px;margin:12px 0;background:#fef3f2}</style></head><body><main>
        <h1>Piano dei conti nuovo</h1>
        <p class="sotto">Applica il piano dei conti preparato con <code>strumenti/import-sysdat/piano_conti.py</code> dall'esercizio indicato nel file:
        aggiunge i conti nuovi, scrive il raccordo dei conti attuali e sposta sui conti nuovi le registrazioni da quell'esercizio in poi,
        insieme a parametri, banche, anagrafiche, finanziamenti e categorie cespiti. Gli esercizi precedenti restano come sono.
        <b>Non si cancella niente</b>: ogni riga spostata conserva il conto di prima. Per correggere il raccordo si ricarica il file corretto.</p>
        <form id="f">
          <label for="file">File del piano (.json o .json.gz)</label>
          <input id="file" type="file" accept=".json,.gz,application/json,application/gzip" required>
          <button id="vai">Avvia la simulazione</button>
          <button type="button" class="secondario" id="scarica">Scarica il raccordo in uso (CSV)</button>
          <div class="errore" id="e"></div>
          <p class="nota">La simulazione fa tutto, poi annulla: nel database non resta niente.</p>
        </form>
        <div id="conferma" class="conferma" style="display:none"></div>
        <div id="esito"></div>
        <p class="piede"><a href="/">Torna a Previsio</a></p>
        <script>
        async function invia(simulazione, dal) {
          const file = document.getElementById('file').files[0];
          let corpo = file, h = {'X-BERP': '1', 'Content-Type': 'application/octet-stream'};
          if (/\.gz$/i.test(file.name)) h['X-Gzip'] = '1';
          else if ('CompressionStream' in window) { corpo = await new Response(file.stream().pipeThrough(new CompressionStream('gzip'))).blob(); h['X-Gzip'] = '1'; }
          const q = new URLSearchParams({simulazione: simulazione ? 'true' : 'false'}); if (dal) q.set('conferma', dal);
          const r = await fetch('/api/piano-conti?' + q, {method: 'POST', headers: h, body: corpo});
          let d = {}; try { d = await r.json(); } catch {}
          return {ok: r.ok, stato: r.status, d};
        }
        function mostra(d) {
          const esito = document.getElementById('esito'); esito.innerHTML = '';
          for (const b of (d.bloccanti || d.errori || [])) { const x = document.createElement('div'); x.className = 'blocco'; x.textContent = b; esito.appendChild(x); }
          const pre = document.createElement('pre');
          pre.textContent = (d.nome ? d.nome + (d.fonte ? ' (' + d.fonte + ')' : '') + '\n\n' : '') + (d.righe || []).join('\n');
          esito.appendChild(pre);
        }
        function chiediConferma(dal) {
          const box = document.getElementById('conferma'); box.innerHTML = '';
          const p = document.createElement('p'); p.innerHTML = 'La simulazione è andata a buon fine. Vuoi <b>applicare il piano dei conti dal ' + dal + '</b>? Le registrazioni dal ' + dal + ' passano ai conti nuovi.';
          const si = document.createElement('button'); si.textContent = 'Sì, applica dal ' + dal;
          const no = document.createElement('button'); no.textContent = 'Annulla'; no.className = 'secondario';
          no.onclick = () => { box.style.display = 'none'; };
          si.onclick = async () => {
            si.disabled = true; no.disabled = true; si.textContent = 'Applicazione in corso…';
            const err = document.getElementById('e'); err.textContent = '';
            try {
              const x = await invia(false, dal);
              mostra(x.d);
              if (!x.ok) err.textContent = (x.d.errori && x.d.errori[0]) || ('Errore ' + x.stato);
              else { box.innerHTML = '<p><b>Piano dei conti applicato dal ' + dal + '.</b></p>'; return; }
            } catch (z) { err.textContent = 'Applicazione non riuscita: ' + z.message; }
            si.disabled = false; no.disabled = false; si.textContent = 'Sì, applica dal ' + dal;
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
            else { mostra(x.d); if (!(x.d.bloccanti || []).length) chiediConferma(x.d.dal); }
          } catch (z) { err.textContent = 'Simulazione non riuscita: ' + z.message; }
          finally { bottone.disabled = false; bottone.textContent = 'Avvia la simulazione'; }
        });
        document.getElementById('scarica').addEventListener('click', async () => {
          const r = await fetch('/api/piano-conti/raccordo', { headers: { 'X-BERP': '1' } });
          if (!r.ok) { document.getElementById('e').textContent = 'Errore ' + r.status; return; }
          const righe = await r.json();
          const q = v => '"' + String(v ?? '').replace(/"/g, '""') + '"';
          const csv = '﻿' + ['Conto attuale;Descrizione attuale;Conto nuovo;Descrizione nuova;Dal;Criterio']
            .concat(righe.map(x => [x.codiceVecchio, x.descrizioneVecchio, x.codiceNuovo, x.descrizioneNuovo, x.dal, x.criterio].map(q).join(';'))).join('\r\n');
          const a = document.createElement('a'); a.href = URL.createObjectURL(new Blob([csv], {type: 'text/csv'})); a.download = 'raccordo-piano-conti.csv'; a.click();
        });
        </script>
        </main></body></html>
        """;
}
