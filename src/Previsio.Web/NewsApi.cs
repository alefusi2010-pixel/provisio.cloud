using System.Text;
using System.Text.Json;
using Dapper;
using Previsio.Core.Data;
using Previsio.Core.News;
using Previsio.Web.Berp;

namespace Previsio.Web;

/// <summary>
/// News fiscali sotto /api/news: il box del cruscotto (le 6 in evidenza), l'archivio con la ricerca,
/// la sezione delle novità che toccano Previsio e l'aggiornamento a mano. Le notizie non si cancellano mai.
/// </summary>
public static class NewsApi
{
    static readonly TimeZoneInfo Roma = TrovaFuso();
    static TimeZoneInfo TrovaFuso()
    {
        foreach (var id in new[] { "Europe/Rome", "W. Europe Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
        return TimeZoneInfo.Utc;
    }

    /// <summary>Le date stanno in UTC nel database: all'interfaccia arrivano in ora italiana.</summary>
    static List<Dictionary<string, object?>> OraItaliana(List<Dictionary<string, object?>> righe)
    {
        foreach (var r in righe)
            foreach (var k in r.Keys.ToList())
                if (r[k] is DateTime d) r[k] = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(d, DateTimeKind.Utc), Roma);
        return righe;
    }

    const string Colonne = """
        n.id, n.fonte, n.titolo, n.sommario, n.url, n.pubblicataIl, n.punteggio, n.argomenti, n.impattoSoftware, n.areeImpatto,
        n.statoImpatto, n.notaImpatto, n.impattoManuale, n.impattoAggiornatoDa, n.impattoAggiornatoIl, n.inEvidenza, n.archiviataIl
        """;

    public static readonly string[] Stati = ["DA_VALUTARE", "IN_LAVORAZIONE", "RECEPITA", "NON_PERTINENTE"];

    public sealed record ModificaImpatto(bool? impattoSoftware, string? statoImpatto, string? notaImpatto, string? areeImpatto);

    /// <summary>Condizione di ricerca: ogni parola deve comparire nel titolo, nel sommario, negli argomenti o nella fonte (senza badare ad accenti e maiuscole).</summary>
    public static (string Sql, DynamicParameters P) Filtro(string? q, string? fonte, string? area, DateTime? da, DateTime? a, bool tutte, bool soloImpatto)
    {
        var sql = new StringBuilder(" WHERE 1 = 1");
        var p = new DynamicParameters();
        if (soloImpatto) sql.Append(" AND n.impattoSoftware = 1");
        else if (!tutte) sql.Append($" AND n.punteggio >= {ClassificatoreNews.SogliaPertinenza}");
        var parole = (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(8).ToList();
        for (var i = 0; i < parole.Count; i++)
        {
            var w = "%" + parole[i].Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";
            sql.Append($" AND (n.titolo COLLATE Latin1_General_CI_AI LIKE @q{i} OR n.sommario COLLATE Latin1_General_CI_AI LIKE @q{i} OR n.argomenti COLLATE Latin1_General_CI_AI LIKE @q{i} OR n.fonte COLLATE Latin1_General_CI_AI LIKE @q{i} OR n.notaImpatto COLLATE Latin1_General_CI_AI LIKE @q{i})");
            p.Add($"q{i}", w);
        }
        if (!string.IsNullOrWhiteSpace(fonte)) { sql.Append(" AND n.fonte = @fonte"); p.Add("fonte", fonte); }
        if (!string.IsNullOrWhiteSpace(area)) { sql.Append(" AND (n.argomenti LIKE @area OR n.areeImpatto LIKE @area)"); p.Add("area", "%" + area.Replace("[", "[[]").Replace("%", "[%]") + "%"); }
        if (da is { } d1) { sql.Append(" AND n.pubblicataIl >= @da"); p.Add("da", d1.Date); }
        if (a is { } d2) { sql.Append(" AND n.pubblicataIl < @a"); p.Add("a", d2.Date.AddDays(1)); }
        return (sql.ToString(), p);
    }

    public static void Mappa(WebApplication app)
    {
        var api = app.MapGroup("/api/news").RequireAuthorization(Accesso.Lettura);
        var scrivi = app.MapGroup("/api/news").RequireAuthorization(Accesso.Scrittura);
        var admin = app.MapGroup("/api/news").RequireAuthorization(Accesso.Admin);

        // box del cruscotto
        api.MapGet("/evidenza", async (Db db) =>
        {
            var righe = OraItaliana(await B.Righe(db, $"SELECT TOP ({AggiornaNews.NumeroInEvidenza}) {Colonne} FROM previsio.News n WHERE n.inEvidenza = 1 ORDER BY n.pubblicataIl DESC, n.punteggio DESC"));
            var ultimo = OraItaliana(await B.Righe(db, "SELECT TOP 1 finito AS il, esito FROM previsio.NewsAggiornamenti WHERE finito IS NOT NULL ORDER BY id DESC")).FirstOrDefault();
            return Results.Json(new { notizie = righe, aggiornatoIl = ultimo?["il"], esito = ultimo?["esito"] });
        });

        // archivio: le notizie uscite dal box (con "inEvidenza" anche quelle attuali), più recenti prima
        api.MapGet("/archivio", async (Db db, string? q, string? fonte, string? area, DateTime? da, DateTime? a, bool? tutte, bool? anche, int? pagina) =>
        {
            var (where, p) = Filtro(q, fonte, area, da, a, tutte == true, false);
            if (anche != true) where += " AND n.inEvidenza = 0";
            var pag = Math.Max(1, pagina ?? 1);
            p.Add("salta", (pag - 1) * 50);
            using var c = await db.ApriAsync();
            var totale = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM previsio.News n" + where, p);
            var righe = OraItaliana(B.Converti(await c.QueryAsync($"SELECT {Colonne} FROM previsio.News n{where} ORDER BY n.pubblicataIl DESC, n.id DESC OFFSET @salta ROWS FETCH NEXT 50 ROWS ONLY", p)));
            return Results.Json(new { righe, totale, pagina = pag, perPagina = 50 });
        });

        // sezione "impatto sul software": le novità da recepire in Previsio
        api.MapGet("/impatti", async (Db db, string? q, string? stato, string? area) =>
        {
            var (where, p) = Filtro(q, null, area, null, null, true, true);
            if (!string.IsNullOrWhiteSpace(stato)) { where += " AND n.statoImpatto = @stato"; p.Add("stato", stato); }
            var righe = OraItaliana(await B.Righe(db, $"""
                SELECT {Colonne} FROM previsio.News n{where}
                ORDER BY CASE n.statoImpatto WHEN 'DA_VALUTARE' THEN 0 WHEN 'IN_LAVORAZIONE' THEN 1 WHEN 'RECEPITA' THEN 2 ELSE 3 END, n.pubblicataIl DESC
                """, p));
            var conteggi = await B.Righe(db, "SELECT COALESCE(statoImpatto, 'DA_VALUTARE') AS stato, COUNT(*) AS n FROM previsio.News WHERE impattoSoftware = 1 GROUP BY COALESCE(statoImpatto, 'DA_VALUTARE')");
            return Results.Json(new { righe, conteggi });
        });

        // valori per i filtri e stato delle fonti
        api.MapGet("/fonti", async (Db db) => Results.Json(new
        {
            fonti = OraItaliana(await B.Righe(db, "SELECT id, codice, nome, url, attiva, soloPertinenti, peso, ultimoAggiornamento, ultimoEsito FROM previsio.NewsFonti ORDER BY nome")),
            aggiornamenti = OraItaliana(await B.Righe(db, "SELECT TOP 10 id, iniziato, finito, origine, lette, nuove, esito FROM previsio.NewsAggiornamenti ORDER BY id DESC")),
            nomiFonte = (await B.Righe(db, "SELECT DISTINCT fonte FROM previsio.News ORDER BY fonte")).Select(r => r["fonte"]),
        }));

        // una persona decide se la notizia tocca il software e a che punto è il lavoro
        scrivi.MapPut("/{id:int}/impatto", async (Db db, HttpContext ctx, int id, ModificaImpatto m) =>
        {
            if (m.statoImpatto is { } s && !Stati.Contains(s)) return B.Errore("Stato non valido.");
            using var c = await db.ApriAsync();
            var n = await c.ExecuteAsync("""
                UPDATE previsio.News SET
                    impattoSoftware = COALESCE(@imp, impattoSoftware),
                    statoImpatto = CASE WHEN COALESCE(@imp, impattoSoftware) = 1 THEN COALESCE(@stato, statoImpatto, 'DA_VALUTARE') ELSE @stato END,
                    notaImpatto = @nota, areeImpatto = COALESCE(@aree, areeImpatto),
                    impattoManuale = 1, impattoAggiornatoDa = @utente, impattoAggiornatoIl = SYSUTCDATETIME()
                WHERE id = @id
                """, new
            {
                id, imp = m.impattoSoftware, stato = m.statoImpatto, nota = string.IsNullOrWhiteSpace(m.notaImpatto) ? null : m.notaImpatto.Trim()[..Math.Min(2000, m.notaImpatto.Trim().Length)],
                aree = string.IsNullOrWhiteSpace(m.areeImpatto) ? null : m.areeImpatto.Trim()[..Math.Min(400, m.areeImpatto.Trim().Length)], utente = Accesso.Utente(ctx)
            });
            if (n == 0) return Results.NotFound();
            await c.ExecuteAsync("INSERT INTO previsio.Registro (utente, azione, dettaglio) VALUES (@u, 'news-impatto', @d)",
                new { u = Accesso.Utente(ctx), d = JsonSerializer.Serialize(new { id, m.impattoSoftware, m.statoImpatto }) });
            return Results.Json(new { ok = true });
        });

        // aggiornamento a mano (lo stesso della notte)
        admin.MapPost("/aggiorna", async (Db db, HttpContext ctx) =>
        {
            try
            {
                var e = await AggiornaNews.EseguiAsync(db, Accesso.Utente(ctx), ct: ctx.RequestAborted);
                return Results.Json(new { lette = e.Lette, nuove = e.Nuove, inEvidenza = e.InEvidenza, problemi = e.Problemi, messaggio = e.ToString() });
            }
            catch (InvalidOperationException ex) { return B.Errore(ex.Message); }
        });
    }
}
