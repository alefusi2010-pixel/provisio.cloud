using System.Net;
using System.Security.Claims;

namespace Previsio.Web;

/// <summary>Le pagine del sito fuori dalle interfacce: accesso e scelta fra IFM, BERP e incassi da CSV (questa in IncassiApi).</summary>
public static class Pagine
{
    internal const string Stile = """
        <style>
        :root{--sfondo:#f4f6f9;--carta:#fff;--testo:#1c2430;--tenue:#5d6878;--accento:#0b6bcb;--bordo:#dde3ea}
        @media (prefers-color-scheme:dark){:root{--sfondo:#11161d;--carta:#1a212b;--testo:#e6ebf1;--tenue:#9aa6b5;--accento:#5aa6f0;--bordo:#2b3442}}
        *{box-sizing:border-box}body{margin:0;font:15px/1.5 system-ui,-apple-system,"Segoe UI",sans-serif;background:var(--sfondo);color:var(--testo)}
        main{max-width:760px;margin:0 auto;padding:48px 16px}
        h1{font-size:28px;margin:0 0 4px}p.sotto{color:var(--tenue);margin:0 0 32px}
        .schede{display:grid;grid-template-columns:repeat(auto-fit,minmax(260px,1fr));gap:16px}
        a.scheda{display:block;background:var(--carta);border:1px solid var(--bordo);border-radius:12px;padding:24px;color:inherit;text-decoration:none}
        a.scheda:hover{border-color:var(--accento)}a.scheda b{font-size:20px;display:block;margin-bottom:6px}a.scheda span{color:var(--tenue)}
        form{background:var(--carta);border:1px solid var(--bordo);border-radius:12px;padding:24px;max-width:380px}
        label{display:block;margin:12px 0 4px;color:var(--tenue)}input{width:100%;padding:10px;border:1px solid var(--bordo);border-radius:8px;background:var(--sfondo);color:var(--testo);font:inherit}
        button{margin-top:18px;width:100%;padding:11px;border:0;border-radius:8px;background:var(--accento);color:#fff;font:inherit;font-weight:600;cursor:pointer}
        .errore{color:#c0392b;min-height:1.5em;margin-top:10px}.piede{margin-top:32px;color:var(--tenue)}.piede a{color:var(--accento)}
        </style>
        """;

    public static string Accedi(string? ritorno)
    {
        // solo percorsi locali: niente redirect verso altri siti
        var dove = ritorno is { Length: > 0 } r && r.StartsWith('/') && !r.StartsWith("//") ? r : "/";
        return $$"""
            <!doctype html><html lang="it"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Previsio · Accesso</title>{{Stile}}</head><body><main>
            <h1>Previsio</h1><p class="sotto">Cruscotto finanziario IFM e gestionale BERP · Active Network</p>
            <form id="f"><label for="u">Nome utente</label><input id="u" autocomplete="username" required>
            <label for="p">Password</label><input id="p" type="password" autocomplete="current-password" required>
            <button>Entra</button><div class="errore" id="e"></div></form>
            <script>
            document.getElementById('f').addEventListener('submit', async ev => {
              ev.preventDefault();
              const r = await fetch('/api/auth/login', {method:'POST', headers:{'Content-Type':'application/json','X-BERP':'1'},
                body: JSON.stringify({username: document.getElementById('u').value, password: document.getElementById('p').value})});
              if (r.ok) { location.href = {{System.Text.Json.JsonSerializer.Serialize(dove)}}; return; }
              let msg = 'Accesso non riuscito.'; try { msg = (await r.json()).errori[0]; } catch {}
              document.getElementById('e').textContent = msg;
            });
            </script></main></body></html>
            """;
    }

    public static string Home(ClaimsPrincipal u)
    {
        var nome = WebUtility.HtmlEncode(u.FindFirst("nome")?.Value ?? u.Identity?.Name ?? "");
        return $"""
            <!doctype html><html lang="it"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Previsio</title>{Stile}</head><body><main>
            <h1>Previsio</h1><p class="sotto">Ciao {nome}, cosa apriamo?</p>
            <div class="schede">
              <a class="scheda" href="/ifm/"><b>IFM</b><span>Cruscotto finanziario previsionale: tesoreria, finanziamenti, piano 2027–2030.</span></a>
              <a class="scheda" href="/berp/"><b>BERP</b><span>Contabilità: prima nota, fatture, IVA, scadenzario, banche, finanziamenti.</span></a>
              <a class="scheda" href="/prospetto_finanziario/"><b>Prospetto finanziario</b><span>Flussi di cassa 2027–2030 per voce, con le ipotesi di variazione anno per anno.</span></a>
              {(u.IsInRole("ADMIN") || u.IsInRole("CONTABILE") ? """<a class="scheda" href="/incassi"><b>Incassi da CSV</b><span>Carica il file delle fatture pagate e guarda la simulazione dell'import.</span></a>""" : "")}
              {(u.IsInRole("ADMIN") ? """<a class="scheda" href="/importa-esercizio"><b>Importa esercizio</b><span>Carica un esercizio passato del giornale Sysdat (simulazione, poi conferma).</span></a>""" : "")}
              {(u.IsInRole("ADMIN") ? """<a class="scheda" href="/piano-conti"><b>Piano dei conti nuovo</b><span>Applica il piano dei conti da un esercizio in poi, con il raccordo dei conti attuali.</span></a>""" : "")}
            </div>
            <p class="piede"><a href="/esci">Esci</a></p>
            </main></body></html>
            """;
    }
}
