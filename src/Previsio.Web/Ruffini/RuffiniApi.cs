using System.Collections.Concurrent;
using System.Text.Json;
using Dapper;
using Previsio.Core.Data;
using static Previsio.Web.Ruffini.RuffiniLogica;

namespace Previsio.Web.Ruffini;

/// <summary>
/// API del diario Ruffini sotto /RUFFINI/api. Pubbliche come chiesto da paolo (nessun accesso, nemmeno per il back office):
/// le scritture accettano solo richieste dalla stessa origine. Niente si cancella: "elimina" imposta eliminato = 1.
/// </summary>
public static class RuffiniApi
{
    public const string Url = "/RUFFINI";
    const long MaxFile = 25L * 1024 * 1024;
    /// <summary>Un file audio arriva a fette (il limite di IIS e Cloudflare per richiesta è più basso): al massimo 600 MB in tutto.</summary>
    const int MaxParti = 30;
    static readonly string[] TipiAmmessi = ["image/jpeg", "image/png", "image/webp", "image/gif", "application/pdf"];
    /// <summary>Preparazioni e correzioni in corso in questo processo (con il modo di fermarle).</summary>
    static readonly ConcurrentDictionary<int, CancellationTokenSource> InLavorazione = new(), InCorrezione = new();
    const string Interrotta = "La preparazione si è interrotta (il server si è riavviato o è stata fermata). Premi di nuovo «Prepara le domande».";
    const string CorrezioneInterrotta = "La correzione si è interrotta perché il server si è riavviato.";

    public sealed record EventoIn(DateTime? data, string? materia, string? tipo, string? argomento, string? note);
    public sealed record MaterialeIn(string? materia, string? titolo, int? eventoId);
    public sealed record InizioIn(int materialeId, string? studente);
    public sealed record ConsegnaIn(string[]? risposte);

    static IResult Errore(string msg, int codice = 400) => Results.Json(new { errori = new[] { msg } }, statusCode: codice);
    static string Studente(string? s) => string.IsNullOrWhiteSpace(s) ? "Studente" : s.Trim()[..Math.Min(100, s.Trim().Length)];

    public static void Mappa(WebApplication app)
    {
        var api = app.MapGroup(Url + "/api");

        api.MapGet("/stato", (RuffiniClaude claude) => Results.Json(new { claude = claude.Configurato, soglia = Soglia, domandePerTest = DomandePerTest }));

        // ---------- Date di interrogazioni e verifiche ----------
        api.MapGet("/eventi", async (Db db) =>
        {
            using var c = await db.ApriAsync();
            return Results.Json(await c.QueryAsync(
                "SELECT id, data, materia, tipo, argomento, note FROM ruffini.Eventi WHERE eliminato = 0 ORDER BY data, id"));
        });
        api.MapPost("/eventi", async (EventoIn e, Db db) =>
        {
            if (Valida(e) is { } err) return Errore(err);
            using var c = await db.ApriAsync();
            var id = await c.ExecuteScalarAsync<int>(@"INSERT INTO ruffini.Eventi (data, materia, tipo, argomento, note)
                OUTPUT INSERTED.id VALUES (@data, @materia, @tipo, @argomento, @note)", Parametri(e));
            return Results.Json(new { id });
        });
        api.MapPut("/eventi/{id:int}", async (int id, EventoIn e, Db db) =>
        {
            if (Valida(e) is { } err) return Errore(err);
            using var c = await db.ApriAsync();
            var p = new DynamicParameters(Parametri(e)); p.Add("id", id);
            var n = await c.ExecuteAsync(@"UPDATE ruffini.Eventi SET data = @data, materia = @materia, tipo = @tipo, argomento = @argomento,
                note = @note, modificatoIl = SYSUTCDATETIME() WHERE id = @id AND eliminato = 0", p);
            return n == 0 ? Errore("Data non trovata.", 404) : Results.Json(new { id });
        });
        api.MapPost("/eventi/{id:int}/elimina", async (int id, Db db) =>
        {
            using var c = await db.ApriAsync();
            await c.ExecuteAsync("UPDATE ruffini.Eventi SET eliminato = 1, modificatoIl = SYSUTCDATETIME() WHERE id = @id", new { id });
            return Results.Json(new { });
        });

        // ---------- Pagine da studiare ----------
        api.MapGet("/materiali", async (Db db) =>
        {
            using var c = await db.ApriAsync();
            // una preparazione che risulta in corso ma non gira in questo processo (riavvio del pool) diventa un errore visibile
            var inCorso = InLavorazione.Keys.ToArray();
            await c.ExecuteAsync(@"UPDATE ruffini.Materiali SET stato = CASE WHEN domande IS NULL THEN 'ERRORE' ELSE 'PRONTO' END, avanzamento = NULL, errore = @e
                WHERE stato = 'IN_PREPARAZIONE' AND id NOT IN (SELECT value FROM OPENJSON(@ids))", new { e = Interrotta, ids = JsonSerializer.Serialize(inCorso) });
            var m = await c.QueryAsync(@"SELECT m.id, m.materia, m.titolo, m.eventoId, m.stato, m.avanzamento, m.errore, m.creatoIl, m.preparatoIl,
                    CASE WHEN m.domande IS NULL THEN 0 ELSE (SELECT COUNT(*) FROM OPENJSON(m.domande)) END AS nDomande,
                    (SELECT STRING_AGG(CONCAT(p.id, ':', p.tipoContenuto), ',') WITHIN GROUP (ORDER BY p.ordine)
                       FROM ruffini.Pagine p WHERE p.materialeId = m.id AND p.eliminato = 0 AND ISNULL(p.parte, 1) = 1) AS pagine,
                (SELECT STRING_AGG(CONCAT(p.id, ':', ISNULL(p.durataSecondi, 0), ':', CASE WHEN p.appunti IS NULL THEN 0 ELSE 1 END, ':',
                        REPLACE(REPLACE(ISNULL(p.nomeFile, ''), ',', ' '), ':', ' ')), ',') WITHIN GROUP (ORDER BY p.ordine)
                       FROM ruffini.Pagine p WHERE p.materialeId = m.id AND p.eliminato = 0 AND p.parte = 1 AND p.tipoContenuto LIKE 'audio/%') AS audio
                FROM ruffini.Materiali m WHERE m.eliminato = 0 ORDER BY m.creatoIl DESC");
            return Results.Json(m);
        });
        api.MapPost("/materiali", async (MaterialeIn m, Db db) =>
        {
            if (string.IsNullOrWhiteSpace(m.titolo)) return Errore("Il titolo è obbligatorio.");
            if (m.materia is null || !Materie.Contains(m.materia)) return Errore("Materia non valida.");
            using var c = await db.ApriAsync();
            var id = await c.ExecuteScalarAsync<int>(@"INSERT INTO ruffini.Materiali (materia, titolo, eventoId) OUTPUT INSERTED.id
                VALUES (@materia, @titolo, @eventoId)", new { m.materia, titolo = m.titolo.Trim()[..Math.Min(300, m.titolo.Trim().Length)], eventoId = m.eventoId is > 0 ? m.eventoId : null });
            return Results.Json(new { id });
        });
        api.MapPost("/materiali/{id:int}/pagine", async (int id, HttpRequest req, Db db) =>
        {
            if (!req.HasFormContentType) return Errore("Manca il file.");
            var form = await req.ReadFormAsync();
            var f = form.Files.FirstOrDefault();
            if (f is null || f.Length == 0) return Errore("Manca il file.");
            if (f.Length > MaxFile) return Errore("Il file supera 25 MB: dividilo in più parti.");
            var tipo = f.ContentType.ToLowerInvariant();
            var nome = Path.GetFileName(form["nome"].FirstOrDefault() is { Length: > 0 } n ? n : f.FileName);
            var audio = RuffiniAudio.TipoAudio(tipo, nome);
            if (audio is null && !TipiAmmessi.Contains(tipo)) return Errore("Sono ammessi immagini (JPG, PNG), PDF e audio (M4A, MP3, WAV).");
            string? gruppo = null; int? parte = null, parti = null;
            if (audio is not null)
            {
                // fetta k di n dello stesso file audio: il browser manda gruppo, parte e parti
                gruppo = form["gruppo"].FirstOrDefault() is { Length: > 0 and <= 40 } g && g.All(ch => char.IsLetterOrDigit(ch) || ch == '-') ? g : Guid.NewGuid().ToString("N");
                parte = int.TryParse(form["parte"], out var k) ? k : 1;
                parti = int.TryParse(form["parti"], out var tot) ? tot : 1;
                if (parti is < 1 or > MaxParti || parte < 1 || parte > parti) return Errore("L'audio supera 600 MB: dividilo in più file.");
                tipo = audio;
            }
            using var ms = new MemoryStream();
            await f.CopyToAsync(ms);
            using var c = await db.ApriAsync();
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ruffini.Materiali WHERE id = @id AND eliminato = 0", new { id }) == 0) return Errore("Materiale non trovato.", 404);
            if (gruppo is not null && await c.ExecuteScalarAsync<int?>("SELECT TOP 1 id FROM ruffini.Pagine WHERE materialeId = @id AND gruppo = @gruppo AND parte = @parte AND eliminato = 0",
                    new { id, gruppo, parte }) is { } gia)
                return Results.Json(new { id = gia }); // fetta già arrivata (nuovo tentativo dopo un errore di rete)
            var pid = await c.ExecuteScalarAsync<int>(@"INSERT INTO ruffini.Pagine (materialeId, ordine, nomeFile, tipoContenuto, dimensione, dati, gruppo, parte, parti) OUTPUT INSERTED.id
                VALUES (@id, (SELECT ISNULL(MAX(ordine), 0) + 1 FROM ruffini.Pagine WHERE materialeId = @id), @nome, @tipo, @dim, @dati, @gruppo, @parte, @parti)",
                new { id, nome, tipo, dim = (int)ms.Length, dati = ms.ToArray(), gruppo, parte, parti });
            return Results.Json(new { id = pid });
        }).DisableAntiforgery();
        api.MapGet("/pagine/{id:int}", async (int id, Db db) =>
        {
            using var c = await db.ApriAsync();
            var p = await c.QueryFirstOrDefaultAsync<(string tipoContenuto, byte[] dati, int materialeId, string? gruppo, string? nomeFile)>(
                "SELECT tipoContenuto, dati, materialeId, gruppo, nomeFile FROM ruffini.Pagine WHERE id = @id AND eliminato = 0", new { id });
            if (p.dati is null) return Results.NotFound();
            if (p.gruppo is null) return Results.File(p.dati, p.tipoContenuto);
            // audio a fette: si riascolta il file intero
            var intero = await AudioInteroAsync(c, p.materialeId, p.gruppo);
            return Results.File(intero, p.tipoContenuto, enableRangeProcessing: true);
        });
        // lo stesso testo di studio da leggere nella pagina
        api.MapGet("/materiali/{id:int}/testo", async (int id, Db db) =>
        {
            using var c = await db.ApriAsync();
            var t = await c.ExecuteScalarAsync<string?>("SELECT testo FROM ruffini.Materiali WHERE id = @id AND eliminato = 0", new { id });
            return Results.Text(t ?? "", "text/plain; charset=utf-8");
        });
        // testo di studio del materiale (trascrizione delle scansioni e appunti delle lezioni registrate) come documento Word
        api.MapGet("/materiali/{id:int}/documento", async (int id, Db db) =>
        {
            using var c = await db.ApriAsync();
            var m = await c.QueryFirstOrDefaultAsync<(string materia, string titolo, string? testo)>(
                "SELECT materia, titolo, testo FROM ruffini.Materiali WHERE id = @id AND eliminato = 0", new { id });
            if (m.titolo is null) return Errore("Materiale non trovato.", 404);
            if (string.IsNullOrWhiteSpace(m.testo)) return Errore("Il testo sarà pronto dopo «Prepara le domande».");
            var nomeFile = string.Concat($"{NomeMateria(m.materia)} - {m.titolo}".Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) + ".docx";
            return Results.File(RuffiniDocumento.Word($"{NomeMateria(m.materia)} · {m.titolo}", m.testo),
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document", nomeFile);
        });
        api.MapGet("/materiali/{id:int}/domande", async (int id, Db db) =>
        {
            using var c = await db.ApriAsync();
            var d = await c.ExecuteScalarAsync<string?>("SELECT domande FROM ruffini.Materiali WHERE id = @id", new { id });
            return Results.Text(d ?? "[]", "application/json; charset=utf-8");
        });
        api.MapPost("/materiali/{id:int}/prepara", async (int id, Db db, RuffiniClaude claude, RuffiniAudio audioSrv, ILoggerFactory log) =>
        {
            if (!claude.Configurato) return Errore("Sul server manca la chiave di Claude: va aggiunta in C:\\Previsio\\config\\appsettings.Production.json (Ruffini:ChiaveApi).");
            using var c = await db.ApriAsync();
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ruffini.Pagine WHERE materialeId = @id AND eliminato = 0", new { id }) == 0)
                return Errore("Carica prima le pagine da studiare.");
            // l'audio da trascrivere allunga la preparazione: 40 minuti più 3 minuti per ogni fetta da 20 MB ancora da trascrivere
            var fette = await c.ExecuteScalarAsync<int>(@"SELECT COUNT(*) FROM ruffini.Pagine p WHERE p.materialeId = @id AND p.eliminato = 0 AND p.gruppo IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM ruffini.Pagine q WHERE q.materialeId = p.materialeId AND q.gruppo = p.gruppo AND q.parte = 1 AND q.appunti IS NOT NULL)", new { id });
            if (fette > 0 && audioSrv.Mancante() is { } manca) return Errore(manca);
            var stop = new CancellationTokenSource(TimeSpan.FromMinutes(40 + 3 * fette));
            if (!InLavorazione.TryAdd(id, stop)) { stop.Dispose(); return Errore("La preparazione è già in corso."); }
            await c.ExecuteAsync("UPDATE ruffini.Materiali SET stato = 'IN_PREPARAZIONE', avanzamento = N'In coda…', errore = NULL WHERE id = @id", new { id });
            _ = Task.Run(() => PreparaAsync(id, db, claude, audioSrv, log.CreateLogger("Ruffini"), stop));
            return Results.Json(new { });
        });
        api.MapPost("/materiali/{id:int}/ferma", async (int id, Db db) =>
        {
            if (InLavorazione.TryGetValue(id, out var stop)) { try { stop.Cancel(); } catch (ObjectDisposedException) { } return Results.Json(new { }); }
            using var c = await db.ApriAsync();
            await c.ExecuteAsync(@"UPDATE ruffini.Materiali SET stato = CASE WHEN domande IS NULL THEN 'ERRORE' ELSE 'PRONTO' END, avanzamento = NULL, errore = @e
                WHERE id = @id AND stato = 'IN_PREPARAZIONE'", new { id, e = Interrotta });
            return Results.Json(new { });
        });
        // toglie un file dal materiale (per l'audio tutte le sue fette): eliminato = 1, niente si cancella davvero
        api.MapPost("/pagine/{id:int}/elimina", async (int id, Db db) =>
        {
            using var c = await db.ApriAsync();
            await c.ExecuteAsync(@"UPDATE p SET eliminato = 1 FROM ruffini.Pagine p JOIN ruffini.Pagine x ON x.id = @id
                WHERE p.id = @id OR (x.gruppo IS NOT NULL AND p.materialeId = x.materialeId AND p.gruppo = x.gruppo)", new { id });
            return Results.Json(new { });
        });
        api.MapPost("/materiali/{id:int}/elimina", async (int id, Db db) =>
        {
            using var c = await db.ApriAsync();
            await c.ExecuteAsync("UPDATE ruffini.Materiali SET eliminato = 1 WHERE id = @id", new { id });
            return Results.Json(new { });
        });

        // ---------- Test ----------
        api.MapGet("/tentativi", async (string? studente, Db db) =>
        {
            using var c = await db.ApriAsync();
            return Results.Json(await c.QueryAsync(@"SELECT t.id, t.materialeId, m.titolo, m.materia, t.studente, t.stato, t.percentuale, t.superato,
                    t.iniziatoIl, t.consegnatoIl, t.correttoIl
                FROM ruffini.Tentativi t JOIN ruffini.Materiali m ON m.id = t.materialeId
                WHERE (@studente IS NULL OR t.studente = @studente) AND t.stato <> 'IN_CORSO'
                ORDER BY t.iniziatoIl DESC", new { studente = string.IsNullOrWhiteSpace(studente) ? null : studente.Trim() }));
        });
        api.MapPost("/test/inizia", async (InizioIn req, Db db) =>
        {
            var studente = Studente(req.studente);
            using var c = await db.ApriAsync();
            var m = await c.QueryFirstOrDefaultAsync<(int id, string titolo, string materia, string? domande, string stato)>(
                "SELECT id, titolo, materia, domande, stato FROM ruffini.Materiali WHERE id = @id AND eliminato = 0", new { id = req.materialeId });
            if (m.id == 0 || m.stato != "PRONTO" || m.domande is null) return Errore("Il test non è ancora pronto.");
            var domande = JsonSerializer.Deserialize<Domanda[]>(m.domande, Json) ?? [];
            var ultime = await c.ExecuteScalarAsync<string?>(@"SELECT TOP 1 domandeUsate FROM ruffini.Tentativi
                WHERE materialeId = @mid AND studente = @studente AND stato = 'CORRETTO' ORDER BY iniziatoIl DESC", new { mid = m.id, studente });
            var usate = ultime is null ? [] : JsonSerializer.Deserialize<int[]>(ultime) ?? [];
            var scelte = ScegliDomande(domande.Length, usate, Random.Shared);
            var tid = await c.ExecuteScalarAsync<int>(@"INSERT INTO ruffini.Tentativi (materialeId, studente, domandeUsate) OUTPUT INSERTED.id
                VALUES (@mid, @studente, @usate)", new { mid = m.id, studente, usate = JsonSerializer.Serialize(scelte) });
            // allo studente vanno solo i testi delle domande: le risposte arrivano dopo la correzione
            return Results.Json(new { id = tid, m.titolo, m.materia, domande = scelte.Select(i => domande[i].q) });
        });
        api.MapPost("/test/{id:int}/consegna", async (int id, ConsegnaIn req, Db db, RuffiniClaude claude, ILoggerFactory log) =>
        {
            if (!claude.Configurato) return Errore("Sul server manca la chiave di Claude: la correzione non è possibile.");
            using var c = await db.ApriAsync();
            var t = await c.QueryFirstOrDefaultAsync<(int id, string stato, string domandeUsate)>(
                "SELECT id, stato, domandeUsate FROM ruffini.Tentativi WHERE id = @id", new { id });
            if (t.id == 0) return Errore("Test non trovato.", 404);
            if (t.stato is "IN_CORREZIONE" or "CORRETTO") return Results.Json(new { id });
            var n = (JsonSerializer.Deserialize<int[]>(t.domandeUsate) ?? []).Length;
            var risposte = Enumerable.Range(0, n).Select(i => req.risposte is { } r && i < r.Length ? (r[i] ?? "").Trim() : "").ToArray();
            InCorrezione[id] = new CancellationTokenSource();
            await c.ExecuteAsync(@"UPDATE ruffini.Tentativi SET stato = 'IN_CORREZIONE', risposte = @r, errore = NULL, consegnatoIl = SYSUTCDATETIME()
                WHERE id = @id", new { id, r = JsonSerializer.Serialize(risposte) });
            _ = Task.Run(() => CorreggiAsync(id, db, claude, log.CreateLogger("Ruffini")));
            return Results.Json(new { id });
        });
        api.MapGet("/test/{id:int}", async (int id, Db db) =>
        {
            using var c = await db.ApriAsync();
            if (!InCorrezione.ContainsKey(id))
                await c.ExecuteAsync("UPDATE ruffini.Tentativi SET stato = 'ERRORE', errore = @e WHERE id = @id AND stato = 'IN_CORREZIONE'", new { id, e = CorrezioneInterrotta });
            var t = await c.QueryFirstOrDefaultAsync(@"SELECT t.id, t.materialeId, m.titolo, m.materia, t.studente, t.stato, t.percentuale, t.superato,
                    t.errore, t.dettaglio, t.iniziatoIl, t.correttoIl
                FROM ruffini.Tentativi t JOIN ruffini.Materiali m ON m.id = t.materialeId WHERE t.id = @id", new { id });
            return t is null ? Errore("Test non trovato.", 404) : Results.Json(t);
        });
    }

    /// <summary>Rimette insieme le fette di un file audio.</summary>
    static async Task<byte[]> AudioInteroAsync(System.Data.IDbConnection c, int materialeId, string gruppo)
    {
        using var ms = new MemoryStream();
        foreach (var d in await c.QueryAsync<byte[]>(@"SELECT dati FROM ruffini.Pagine p WHERE materialeId = @materialeId AND gruppo = @gruppo AND eliminato = 0
                AND id = (SELECT MIN(id) FROM ruffini.Pagine q WHERE q.materialeId = p.materialeId AND q.gruppo = p.gruppo AND q.parte = p.parte AND q.eliminato = 0)
                ORDER BY parte", new { materialeId, gruppo }))
            ms.Write(d);
        return ms.ToArray();
    }

    static string? Valida(EventoIn e)
    {
        if (e.data is null) return "La data è obbligatoria.";
        if (e.materia is null || !Materie.Contains(e.materia)) return "Materia non valida.";
        if (e.tipo is not ("verifica" or "interrogazione")) return "Tipo non valido.";
        return null;
    }
    static object Parametri(EventoIn e) => new
    {
        data = e.data!.Value.Date, e.materia, e.tipo,
        argomento = e.argomento?.Trim() is { Length: > 0 } a ? a[..Math.Min(500, a.Length)] : null,
        note = e.note?.Trim() is { Length: > 0 } n ? n[..Math.Min(1000, n.Length)] : null,
    };

    /// <summary>Trascrive le scansioni (5 immagini o 1 PDF per volta) e prepara 30 domande in due giri da 15.</summary>
    static async Task PreparaAsync(int id, Db db, RuffiniClaude claude, RuffiniAudio audioSrv, ILogger log, CancellationTokenSource ct)
    {
        async Task Avanza(string s)
        {
            using var c = await db.ApriAsync();
            await c.ExecuteAsync("UPDATE ruffini.Materiali SET avanzamento = @s WHERE id = @id", new { id, s });
        }
        try
        {
            (string materia, string titolo) m;
            List<(int id, string tipo)> pagine;
            List<(int id, string? nome, string gruppo, int parti, string? appunti)> audio;
            string? argomento;
            using (var c = await db.ApriAsync())
            {
                m = await c.QueryFirstAsync<(string, string)>("SELECT materia, titolo FROM ruffini.Materiali WHERE id = @id", new { id });
                argomento = await c.ExecuteScalarAsync<string?>(@"SELECT e.argomento FROM ruffini.Materiali m JOIN ruffini.Eventi e ON e.id = m.eventoId WHERE m.id = @id", new { id });
                pagine = (await c.QueryAsync<(int, string)>("SELECT id, tipoContenuto FROM ruffini.Pagine WHERE materialeId = @id AND eliminato = 0 AND gruppo IS NULL ORDER BY ordine", new { id })).ToList();
                audio = (await c.QueryAsync<(int, string?, string, int, string?)>(@"SELECT id, nomeFile, gruppo, parti, appunti FROM ruffini.Pagine
                    WHERE materialeId = @id AND eliminato = 0 AND gruppo IS NOT NULL AND parte = 1 ORDER BY ordine", new { id })).ToList();
            }
            // gruppi: ogni PDF da solo, le immagini a 5 per volta
            var gruppi = new List<List<(int id, string tipo)>>();
            foreach (var p in pagine)
            {
                if (p.tipo == "application/pdf" || gruppi.Count == 0 || gruppi[^1].Count >= 5 || gruppi[^1][0].tipo == "application/pdf") gruppi.Add([p]);
                else gruppi[^1].Add(p);
            }
            var testo = new System.Text.StringBuilder();
            var fatte = 0;
            for (var g = 0; g < gruppi.Count; g++)
            {
                await Avanza($"Leggo le scansioni: gruppo {g + 1} di {gruppi.Count}…");
                var file = new List<RuffiniClaude.File>();
                using (var c = await db.ApriAsync())
                    foreach (var p in gruppi[g])
                        file.Add(new(p.tipo, await c.ExecuteScalarAsync<byte[]>("SELECT dati FROM ruffini.Pagine WHERE id = @id", new { p.id }) ?? []));
                var intervallo = gruppi[g][0].tipo == "application/pdf" ? $"file {fatte + 1}, PDF" : $"immagini {fatte + 1}-{fatte + file.Count}";
                testo.AppendLine(await claude.TrascriviAsync(file, m.materia, m.titolo, intervallo, ct.Token));
                fatte += file.Count;
            }
            // lezioni registrate: Whisper trascrive sul server, Claude ne fa appunti ordinati; entrambi restano salvati sulla parte 1
            foreach (var au in audio)
            {
                var nome = au.nome ?? "audio";
                var appunti = au.appunti;
                if (appunti is null)
                {
                    byte[] dati;
                    int arrivate;
                    using (var c = await db.ApriAsync())
                    {
                        arrivate = await c.ExecuteScalarAsync<int>("SELECT COUNT(DISTINCT parte) FROM ruffini.Pagine WHERE materialeId = @id AND gruppo = @g AND eliminato = 0", new { id, g = au.gruppo });
                        dati = await AudioInteroAsync(c, id, au.gruppo);
                    }
                    if (arrivate < au.parti) throw new InvalidOperationException($"L'audio «{nome}» non è arrivato tutto ({arrivate} parti di {au.parti}): eliminalo e caricalo di nuovo.");
                    var tr = await audioSrv.TrascriviAsync(dati, nome, argomento ?? m.titolo, Avanza, ct.Token);
                    using (var c = await db.ApriAsync())
                        await c.ExecuteAsync("UPDATE ruffini.Pagine SET trascrizione = @t, durataSecondi = @s WHERE id = @pid", new { pid = au.id, t = tr.testo, s = tr.secondi });
                    await Avanza($"Scrivo gli appunti della lezione «{nome}»…");
                    appunti = await claude.AppuntiAsync(tr.testo, m.materia, m.titolo, nome, ct.Token);
                    using (var c = await db.ApriAsync())
                        await c.ExecuteAsync("UPDATE ruffini.Pagine SET appunti = @appunti WHERE id = @pid", new { pid = au.id, appunti });
                }
                testo.AppendLine($"--- Lezione registrata: {nome} ---").AppendLine(appunti);
            }
            var tutto = testo.ToString();
            await Avanza("Preparo le domande (1 di 2)…");
            var a = await claude.DomandeAsync(tutto, m.materia, DomandePreparate / 2, [], ct.Token);
            await Avanza("Preparo le domande (2 di 2)…");
            var b = await claude.DomandeAsync(tutto, m.materia, DomandePreparate - a.Count, a.Select(x => x.q).ToList(), ct.Token);
            var domande = a.Concat(b).ToList();
            if (domande.Count < DomandePerTest) throw new InvalidOperationException($"Claude ha preparato solo {domande.Count} domande: servono almeno {DomandePerTest}.");
            using (var c = await db.ApriAsync())
                await c.ExecuteAsync(@"UPDATE ruffini.Materiali SET stato = 'PRONTO', avanzamento = NULL, errore = NULL, testo = @tutto, domande = @d,
                    preparatoIl = SYSUTCDATETIME() WHERE id = @id", new { id, tutto, d = JsonSerializer.Serialize(domande) });
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Preparazione del materiale {Id} non riuscita", id);
            try
            {
                using var c = await db.ApriAsync();
                await c.ExecuteAsync(@"UPDATE ruffini.Materiali SET stato = CASE WHEN domande IS NULL THEN 'ERRORE' ELSE 'PRONTO' END,
                    avanzamento = NULL, errore = @e WHERE id = @id", new { id, e = Breve(ex) });
            }
            catch { }
        }
        finally { InLavorazione.TryRemove(id, out _); ct.Dispose(); }
    }

    static async Task CorreggiAsync(int id, Db db, RuffiniClaude claude, ILogger log)
    {
        try
        {
            using var ct = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            (string materia, string titolo, string domande, string usate, string risposte) t;
            using (var c = await db.ApriAsync())
                t = await c.QueryFirstAsync<(string, string, string, string, string)>(@"SELECT m.materia, m.titolo, m.domande, t.domandeUsate, t.risposte
                    FROM ruffini.Tentativi t JOIN ruffini.Materiali m ON m.id = t.materialeId WHERE t.id = @id", new { id });
            var domande = JsonSerializer.Deserialize<Domanda[]>(t.domande, Json) ?? [];
            var usate = JsonSerializer.Deserialize<int[]>(t.usate) ?? [];
            var risposte = JsonSerializer.Deserialize<string[]>(t.risposte) ?? [];
            var items = usate.Select((qi, i) => new RuffiniClaude.DaCorreggere(i + 1, domande[qi].q, domande[qi].a, domande[qi].k, i < risposte.Length ? risposte[i] : "")).ToList();
            // se tutte le risposte sono vuote non serve chiamare Claude
            var val = items.Any(x => x.risposta_studente.Length > 0) ? await claude.CorreggiAsync(t.materia, t.titolo, items, ct.Token) : [];
            var dettaglio = items.Select((it, i) =>
            {
                var v = val.FirstOrDefault(x => x.n == it.n) ?? (i < val.Count ? val[i] : null);
                var voto = it.risposta_studente.Length == 0 ? 0 : Math.Clamp(v?.voto ?? 0, 0, 10);
                return new { q = it.domanda, a = it.risposta_attesa, risposta = it.risposta_studente, voto, commento = it.risposta_studente.Length == 0 ? "Nessuna risposta." : v?.commento ?? "" };
            }).ToList();
            var perc = Percentuale(dettaglio.Select(d => d.voto).ToList());
            using (var c = await db.ApriAsync())
                await c.ExecuteAsync(@"UPDATE ruffini.Tentativi SET stato = 'CORRETTO', dettaglio = @d, percentuale = @perc, superato = @sup,
                    correttoIl = SYSUTCDATETIME() WHERE id = @id", new { id, d = JsonSerializer.Serialize(dettaglio), perc, sup = Superato(perc) });
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Correzione del test {Id} non riuscita", id);
            try
            {
                using var c = await db.ApriAsync();
                await c.ExecuteAsync("UPDATE ruffini.Tentativi SET stato = 'ERRORE', errore = @e WHERE id = @id", new { id, e = Breve(ex) });
            }
            catch { }
        }
        finally { if (InCorrezione.TryRemove(id, out var x)) x.Dispose(); }
    }

    static string Breve(Exception ex)
    {
        var m = ex is Anthropic.Exceptions.AnthropicRateLimitException ? "Limite di utilizzo di Claude raggiunto: riprova tra qualche minuto."
              : ex is OperationCanceledException ? "Claude ha impiegato troppo tempo: riprova."
              : ex.Message.Contains("authentication_error") ? "La chiave di Claude configurata sul server non è valida."
              : ex.Message;
        return m.Length > 1000 ? m[..1000] : m;
    }
}
