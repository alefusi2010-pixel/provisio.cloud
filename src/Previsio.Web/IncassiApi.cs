using System.IO.Compression;
using System.Net;
using System.Text;
using Dapper;
using Previsio.Core.Berp;
using Previsio.Core.Data;
using Previsio.Web.Berp;

namespace Previsio.Web;

/// <summary>
/// Pagina «Incassi da CSV» (/incassi, ruoli ADMIN e CONTABILE): si carica il CSV delle fatture pagate e si vede la simulazione
/// dell'import (IncassiFatture), con il report riga per riga da scaricare. La simulazione non scrive nulla nel database.
/// Dopo la simulazione, «Registra in prima nota» (con conferma) rifà l'analisi sullo stesso file e registra gli incassi
/// «da registrare» in background: una registrazione per banca (o cassa) e giorno di pagamento, Banca in dare e Clienti in avere
/// (una riga per fattura), le scadenze aperte della fattura saldate, e la fattura annotata in berp.IncassiImportati,
/// così un secondo import la salta. Ogni registrazione è una transazione: se il lavoro si ferma, si rilancia e riparte da dove era.
/// Il browser manda il file compresso (gzip): un CSV di 30 MB diventa pochi MB e resta sotto il limite di IIS.
/// File e report stanno nella cartella temporanea del server per un giorno.
/// </summary>
public static class IncassiApi
{
    static string CartellaReport => Path.Combine(Path.GetTempPath(), "previsio-incassi");

    sealed record Parametri(string? banca, string? bancaCarte, string? contoCassa, int daRegistrare);
    public sealed record RichiestaRegistra(Guid simulazione, int conferma);

    /// <summary>La registrazione in corso (una sola alla volta per tutto il sito).</summary>
    sealed class Lavoro
    {
        public required string Utente { get; init; }
        public DateTime Inizio { get; } = DateTime.Now;
        public bool Finito { get; set; }
        public string? Errore { get; set; }
        public int Registrazioni { get; set; }
        public int Incassi { get; set; }
        public int TotaleIncassi { get; set; }
        public decimal Importo { get; set; }
        public List<string> Righe { get; } = [];
        public void Log(string r) { lock (Righe) Righe.Add(r); }
    }
    static Lavoro? _lavoro;
    static readonly object _blocco = new();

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
            foreach (var vecchio in Directory.EnumerateFiles(CartellaReport).Where(f => File.GetCreationTimeUtc(f) < DateTime.UtcNow.AddDays(-1)))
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
                // il file resta sul server: «Registra in prima nota» lo rilegge senza ricaricarlo
                dati.Position = 0;
                await using (var f = File.Create(Path.Combine(CartellaReport, $"{id}.dati"))) await dati.CopyToAsync(f);
                dati.Position = 0;
                using var csv = new StreamReader(dati, Encoding.UTF8);
                int n;
                await using (var w = new StreamWriter(Path.Combine(CartellaReport, $"{id}.csv"), false, new UTF8Encoding(true)))
                    n = await IncassiFatture.SimulaAsync(db, csv, w, Vuoto(banca), Vuoto(bancaCarte), Vuoto(contoCassa), log.Add);
                await File.WriteAllTextAsync(Path.Combine(CartellaReport, $"{id}.json"),
                    System.Text.Json.JsonSerializer.Serialize(new Parametri(Vuoto(banca), Vuoto(bancaCarte), Vuoto(contoCassa), n)));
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

        app.MapPost("/api/incassi/registra", (RichiestaRegistra req, HttpContext ctx, Db db) =>
        {
            var dati = Path.Combine(CartellaReport, $"{req.simulazione}.dati");
            var json = Path.Combine(CartellaReport, $"{req.simulazione}.json");
            if (!File.Exists(dati) || !File.Exists(json)) return Results.Json(new { errori = new[] { "Simulazione non trovata o scaduta: rifai la simulazione." } }, statusCode: 400);
            var par = System.Text.Json.JsonSerializer.Deserialize<Parametri>(File.ReadAllText(json))!;
            if (req.conferma != par.daRegistrare || par.daRegistrare == 0)
                return Results.Json(new { errori = new[] { "Il numero confermato non corrisponde alla simulazione." } }, statusCode: 400);
            var utente = Accesso.Utente(ctx);
            Lavoro lavoro;
            lock (_blocco)
            {
                if (_lavoro is { Finito: false }) return Results.Json(new { errori = new[] { $"C'è già una registrazione in corso (avviata da {_lavoro.Utente})." } }, statusCode: 409);
                _lavoro = lavoro = new Lavoro { Utente = utente };
            }
            _ = Task.Run(async () =>
            {
                try { await RegistraAsync(db, dati, par, lavoro); }
                catch (Exception e) { lavoro.Errore = e.Message; lavoro.Log($"ERRORE: {e.Message}"); }
                finally
                {
                    lavoro.Finito = true;
                    try { await Accesso.Registro(db, utente, "registrazione incassi", $"{lavoro.Incassi} incassi, {lavoro.Registrazioni} registrazioni, {lavoro.Importo:N2}{(lavoro.Errore is null ? "" : " · errore: " + lavoro.Errore)}"); } catch { }
                }
            });
            return Results.Json(new { avviata = true });
        }).RequireAuthorization(Accesso.Scrittura);

        app.MapGet("/api/incassi/registra/stato", () =>
        {
            var l = _lavoro;
            if (l is null) return Results.Json(new { presente = false });
            string[] righe; lock (l.Righe) righe = [.. l.Righe];
            return Results.Json(new { presente = true, l.Utente, inizio = l.Inizio.ToString("HH:mm"), l.Finito, l.Errore, l.Registrazioni, l.Incassi, l.TotaleIncassi, l.Importo, righe });
        }).RequireAuthorization(Accesso.Scrittura);
    }

    /// <summary>Registrazione vera: rifà l'analisi sul file della simulazione e scrive in prima nota gli incassi «da registrare».</summary>
    static async Task RegistraAsync(Db db, string fileDati, Parametri par, Lavoro lavoro)
    {
        List<IncassiFatture.Riga> righe;
        using (var sr = new StreamReader(fileDati, Encoding.UTF8)) righe = IncassiFatture.Leggi(sr, []);
        lavoro.Log($"File: {righe.Count:N0} righe. Rifaccio l'analisi sul database…");
        var esiti = await IncassiFatture.AnalizzaAsync(db, righe, par.banca, par.bancaCarte, par.contoCassa, _ => { });
        var daReg = esiti.Where(e => e.Stato.StartsWith("da registrare")).ToList();
        if (daReg.Count != par.daRegistrare)
            throw new ErroreBerp($"Dalla simulazione sono cambiati i dati ({daReg.Count:N0} incassi invece di {par.daRegistrare:N0}): rifai la simulazione e ricontrolla.");
        lavoro.TotaleIncassi = daReg.Count;
        var gruppi = daReg.GroupBy(e => (conto: e.Banca!.contoId!.Value, nome: e.Banca!.descrizione, data: e.Riga.DataPagamento!.Value.Date))
            .OrderBy(g => g.Key.data).ThenBy(g => g.Key.nome).ToList();
        lavoro.Log($"Da registrare: {daReg.Count:N0} incassi per {daReg.Sum(e => B.R2(e.Riga.Pagato)):N2} euro in {gruppi.Count:N0} registrazioni (una per banca e giorno).");

        foreach (var g in gruppi)
        {
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            // una fattura già incassata (da un'altra registrazione, anche in parallelo) si salta
            var ids = g.Select(e => e.Fattura!.id).ToList();
            var gia = new HashSet<int>();
            foreach (var pezzo in ids.Chunk(1000))   // SQL Server accetta al massimo 2100 parametri
                gia.UnionWith(await c.QueryAsync<int>("SELECT fatturaId FROM berp.IncassiImportati WITH (UPDLOCK, HOLDLOCK) WHERE fatturaId IN @pezzo", new { pezzo }, tx));
            var voci = g.Where(e => !gia.Contains(e.Fattura!.id)).ToList();
            if (voci.Count == 0) { tx.Rollback(); continue; }
            var clienti = await Scritture.ContoParametroAsync(c, tx, "contoClientiId", "Clienti");
            var descr = $"Incassi fatture da CSV · {g.Key.nome} · {g.Key.data:dd/MM/yyyy}";
            var scr = voci.Select(e => new Scritture.Riga(clienti, 0, B.R2(e.Riga.Pagato), e.Fattura!.anagraficaId,
                $"Incasso fatt. {e.Fattura.numeroCompleto} del {e.Fattura.data:dd/MM/yyyy} · {e.Fattura.ragioneSociale ?? e.Riga.Cliente}")).ToList();
            var totale = scr.Sum(r => r.Avere);
            scr.Add(new(g.Key.conto, totale, 0, null, descr));
            var mov = await Scritture.ScriviAsync(c, tx, lavoro.Utente, new Scritture.Testata(g.Key.data, "IN", descr, "INC"), scr);
            await c.ExecuteAsync(@"INSERT INTO berp.IncassiImportati (fatturaId, movimentoId, dataPagamento, importo, contoId, banca, modo, utente)
                VALUES (@fatturaId, @mov, @data, @importo, @conto, @banca, @modo, @utente)",
                voci.Select(e => new { fatturaId = e.Fattura!.id, mov, data = g.Key.data, importo = B.R2(e.Riga.Pagato), conto = g.Key.conto, banca = g.Key.nome, modo = e.Riga.Modo, utente = lavoro.Utente }), tx);
            // scadenze aperte della fattura: si saldano (o si riducono) come con «Registra incasso»
            foreach (var e in voci.Where(e => e.Scadenze > 0))
            {
                var resto = B.R2(e.Riga.Pagato);
                var sc = await c.QueryAsync<(int id, decimal residuo)>(@"SELECT id, residuo FROM berp.Scadenze WITH (UPDLOCK)
                    WHERE tipo = 'C' AND numeroDocumento = @n AND dataDocumento = @d AND stato <> 'S' AND residuo > 0 ORDER BY dataScadenza, numeroRata",
                    new { n = e.Fattura!.numeroCompleto, d = e.Fattura.data.Date }, tx);
                foreach (var (sid, residuo) in sc)
                {
                    if (resto <= 0) break;
                    var quota = Math.Min(resto, residuo);
                    await c.ExecuteAsync(@"UPDATE berp.Scadenze SET importoPagato = importoPagato + @quota, residuo = residuo - @quota,
                            stato = CASE WHEN residuo - @quota <= 0.005 THEN 'S' ELSE 'P' END, dataPagamento = @data, pagatoCon = @con WHERE id = @sid",
                        new { sid, quota, data = g.Key.data, con = $"{g.Key.nome} · reg. {mov}" }, tx);
                    resto -= quota;
                }
            }
            tx.Commit();
            lavoro.Registrazioni++; lavoro.Incassi += voci.Count; lavoro.Importo += totale;
            if (lavoro.Registrazioni % 50 == 0) lavoro.Log($"  {lavoro.Registrazioni:N0} registrazioni, {lavoro.Incassi:N0} incassi, {lavoro.Importo:N2} euro…");
        }
        lavoro.Log($"FINITO: {lavoro.Registrazioni:N0} registrazioni in prima nota, {lavoro.Incassi:N0} incassi per {lavoro.Importo:N2} euro.");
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
            <p class="sotto">Import dei pagamenti delle fatture attive. La simulazione <b>non scrive nulla nel database</b>; dopo, se il riepilogo va bene, puoi registrare in prima nota.</p>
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
            <div id="registra" style="display:none" class="ok"></div>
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
                if (r.ok && d.daRegistrare > 0) mostraRegistra(d.report, d.daRegistrare);
              } catch (x) { err.textContent = 'Simulazione non riuscita: ' + x.message; }
              finally { bottone.disabled = false; bottone.textContent = 'Avvia la simulazione'; }
            });
            function mostraRegistra(simulazione, n) {
              const box = document.getElementById('registra');
              box.style.display = '';
              box.innerHTML = '<form onsubmit="return false"><b>Registrazione vera</b><p class="nota">Scrive in prima nota i ' + n.toLocaleString('it-IT') +
                ' incassi «da registrare» della simulazione qui sotto: una registrazione per banca e giorno di pagamento, Banca in dare e Clienti in avere. ' +
                'Le fatture registrate non verranno più incassate da un altro import.</p><button id="reg">Registra in prima nota ' + n.toLocaleString('it-IT') + ' incassi</button>' +
                '<div class="errore" id="eReg"></div></form>';
              document.getElementById('reg').onclick = async () => {
                if (!confirm('Registro davvero in prima nota ' + n.toLocaleString('it-IT') + ' incassi?\n\nControlla prima il riepilogo e il report. L\'operazione scrive in contabilità.')) return;
                const r = await fetch('/api/incassi/registra', {method: 'POST', headers: {'Content-Type': 'application/json', 'X-BERP': '1'}, body: JSON.stringify({simulazione, conferma: n})});
                let d = {}; try { d = await r.json(); } catch {}
                if (!r.ok) { document.getElementById('eReg').textContent = (d.errori && d.errori[0]) || ('Errore ' + r.status); return; }
                document.getElementById('reg').disabled = true;
                segui();
              };
            }
            async function segui() {
              const box = document.getElementById('registra'), esito = document.getElementById('esito');
              box.style.display = '';
              const r = await fetch('/api/incassi/registra/stato'); if (!r.ok) return;
              const s = await r.json(); if (!s.presente) return;
              box.innerHTML = '<form onsubmit="return false"><b>' + (s.finito ? (s.errore ? 'Registrazione interrotta' : 'Registrazione completata') : 'Registrazione in corso…') +
                '</b><p>' + s.incassi.toLocaleString('it-IT') + ' di ' + s.totaleIncassi.toLocaleString('it-IT') + ' incassi · ' + s.registrazioni.toLocaleString('it-IT') +
                ' registrazioni · ' + s.importo.toLocaleString('it-IT', {minimumFractionDigits: 2}) + ' euro (avviata da ' + s.utente + ' alle ' + s.inizio + ')</p>' +
                (s.errore ? '<div class="errore"></div>' : '') + '</form>';
              if (s.errore) box.querySelector('.errore').textContent = s.errore + ' Puoi rilanciare: le fatture già registrate vengono saltate.';
              const pre = document.createElement('pre'); pre.textContent = s.righe.join('\n'); esito.innerHTML = ''; esito.appendChild(pre);
              if (!s.finito) setTimeout(segui, 3000);
            }
            fetch('/api/incassi/registra/stato').then(r => r.ok ? r.json() : null).then(s => { if (s && s.presente && !s.finito) segui(); }).catch(() => {});
            </script></main></body></html>
            """;
    }
}
