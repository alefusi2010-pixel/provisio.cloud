using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.News;

public sealed record Candidato(int Id, int? FonteId, DateTime PubblicataIl, int Punteggio);

public sealed record EsitoAggiornamento(int Lette, int Nuove, int InEvidenza, IReadOnlyList<string> Problemi)
{
    public override string ToString() =>
        $"{Lette} notizie lette, {Nuove} nuove, {InEvidenza} nel box" + (Problemi.Count > 0 ? ". Problemi: " + string.Join("; ", Problemi) : "");
}

/// <summary>
/// Aggiornamento delle news fiscali: legge i feed attivi, salva le notizie nuove (mai cancellazioni),
/// sceglie le 6 da mostrare nel box e manda in archivio le altre.
/// Lo lancia ogni notte l'operazione pianificata "Previsio - news fiscali" (Previsio.Importer news)
/// e, a mano, il pulsante "Aggiorna ora" dell'archivio.
/// </summary>
public static class AggiornaNews
{
    public const int NumeroInEvidenza = 6;
    public const int MassimoPerFonte = 2;
    public const int GiorniInEvidenza = 21;

    static readonly HttpClient Http = CreaHttp();

    static HttpClient CreaHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
        { Timeout = TimeSpan.FromSeconds(40) };
        // alcuni siti pubblici rifiutano i client senza un User-Agent da browser
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36 Previsio-news/1.0");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/rss+xml, application/atom+xml, application/xml;q=0.9, text/xml;q=0.8, */*;q=0.5");
        h.DefaultRequestHeaders.AcceptLanguage.ParseAdd("it-IT,it;q=0.9");
        return h;
    }

    public static string Chiave(string url)
    {
        var u = url.Trim();
        // http e https sono la stessa notizia
        if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) u = "https://" + u[7..];
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(u.TrimEnd('/').ToLowerInvariant())));
    }

    /// <summary>Le notizie del box: le più recenti fra quelle pertinenti degli ultimi giorni, al massimo 2 per fonte.</summary>
    public static List<int> ScegliInEvidenza(IEnumerable<Candidato> candidati, DateTime adesso, int quante = NumeroInEvidenza, int perFonte = MassimoPerFonte)
    {
        var limite = adesso.AddDays(-GiorniInEvidenza);
        var scelte = new List<int>();
        var conteggio = new Dictionary<int, int>();
        foreach (var c in candidati.Where(c => c.Punteggio >= ClassificatoreNews.SogliaPertinenza && c.PubblicataIl >= limite)
                     .OrderByDescending(c => c.PubblicataIl.Date).ThenByDescending(c => c.Punteggio).ThenByDescending(c => c.PubblicataIl))
        {
            var f = c.FonteId ?? 0;
            if (conteggio.GetValueOrDefault(f) >= perFonte) continue;
            conteggio[f] = conteggio.GetValueOrDefault(f) + 1;
            scelte.Add(c.Id);
            if (scelte.Count == quante) break;
        }
        return scelte;
    }

    sealed record Fonte(int id, string codice, string nome, string url, bool soloPertinenti, int peso);

    public static async Task<EsitoAggiornamento> EseguiAsync(Db db, string origine, Action<string>? log = null, CancellationToken ct = default)
    {
        log ??= _ => { };
        using var c = await db.ApriAsync(ct);
        // un solo aggiornamento alla volta (la notte e il pulsante potrebbero partire insieme)
        var lock_ = await c.ExecuteScalarAsync<int>("DECLARE @r INT; EXEC @r = sp_getapplock @Resource = 'previsio-news', @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0; SELECT @r;");
        if (lock_ < 0) throw new InvalidOperationException("C'è già un aggiornamento delle news in corso.");
        try
        {
            var idAgg = await c.ExecuteScalarAsync<int>("INSERT INTO previsio.NewsAggiornamenti (iniziato, origine) OUTPUT INSERTED.id VALUES (SYSUTCDATETIME(), @origine)", new { origine });
            var fonti = (await c.QueryAsync<Fonte>("SELECT id, codice, nome, url, soloPertinenti, peso FROM previsio.NewsFonti WHERE attiva = 1 ORDER BY id")).ToList();
            int lette = 0, nuove = 0;
            var problemi = new List<string>();
            var adesso = DateTime.UtcNow;

            foreach (var f in fonti)
            {
                string esito;
                try
                {
                    var xml = await Http.GetStringAsync(f.url, ct);
                    var voci = LettoreFeed.Leggi(xml, adesso);
                    int n = 0, tenute = 0;
                    var gazzetta = f.url.Contains("gazzettaufficiale.it", StringComparison.OrdinalIgnoreCase);
                    foreach (var v0 in voci)
                    {
                        var v = gazzetta ? LettoreFeed.OggettoComeTitolo(v0) : v0;
                        var val = ClassificatoreNews.Valuta(v.Titolo, v.Sommario, f.peso);
                        if (f.soloPertinenti && !val.Pertinente) continue;
                        tenute++;
                        n += await c.ExecuteAsync("""
                            IF NOT EXISTS (SELECT 1 FROM previsio.News WHERE chiave = @chiave)
                            INSERT INTO previsio.News (chiave, fonteId, fonte, titolo, sommario, url, pubblicataIl, punteggio, argomenti, impattoSoftware, areeImpatto, statoImpatto)
                            VALUES (@chiave, @fonteId, @fonte, @titolo, @sommario, @url, @data, @punteggio, @argomenti, @impatto, @aree, @stato)
                            """, new
                        {
                            chiave = Chiave(v.Url), fonteId = f.id, fonte = f.nome, titolo = v.Titolo, sommario = v.Sommario, url = v.Url, data = v.PubblicataIl,
                            punteggio = val.Punteggio, argomenti = val.Argomenti.Count > 0 ? string.Join(", ", val.Argomenti) : null,
                            impatto = val.ImpattoSoftware, aree = val.AreeImpatto.Count > 0 ? string.Join(", ", val.AreeImpatto) : null,
                            stato = val.ImpattoSoftware ? "DA_VALUTARE" : null
                        }) > 0 ? 1 : 0;
                    }
                    lette += voci.Count; nuove += n;
                    esito = $"ok: {voci.Count} nel feed, {tenute} pertinenti, {n} nuove";
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    esito = "errore: " + (ex is HttpRequestException h && h.StatusCode is { } sc ? $"HTTP {(int)sc}" : ex.Message);
                    problemi.Add($"{f.nome}: {esito}");
                }
                log($"{f.nome}: {esito}");
                await c.ExecuteAsync("UPDATE previsio.NewsFonti SET ultimoAggiornamento = SYSUTCDATETIME(), ultimoEsito = @esito WHERE id = @id",
                    new { esito = esito.Length > 500 ? esito[..500] : esito, f.id });
            }

            // box: le 6 scelte entrano (o restano), tutte le altre vanno in archivio
            var candidati = await c.QueryAsync<Candidato>("SELECT id AS Id, fonteId AS FonteId, pubblicataIl AS PubblicataIl, punteggio AS Punteggio FROM previsio.News WHERE pubblicataIl >= @da",
                new { da = adesso.AddDays(-GiorniInEvidenza - 1) });
            var scelte = ScegliInEvidenza(candidati, adesso);
            using (var tx = c.BeginTransaction())
            {
                var ids = string.Join(",", scelte.Select(i => i.ToString()));
                await c.ExecuteAsync($"""
                    UPDATE previsio.News SET inEvidenza = 0, archiviataIl = COALESCE(archiviataIl, SYSUTCDATETIME())
                    WHERE (inEvidenza = 1 OR archiviataIl IS NULL) {(scelte.Count > 0 ? $"AND id NOT IN ({ids})" : "")};
                    {(scelte.Count > 0 ? $"UPDATE previsio.News SET inEvidenza = 1, inEvidenzaDal = COALESCE(inEvidenzaDal, SYSUTCDATETIME()), archiviataIl = NULL WHERE id IN ({ids});" : "")}
                    """, transaction: tx);
                tx.Commit();
            }

            var risultato = new EsitoAggiornamento(lette, nuove, scelte.Count, problemi);
            var testo = risultato.ToString();
            await c.ExecuteAsync("UPDATE previsio.NewsAggiornamenti SET finito = SYSUTCDATETIME(), lette = @lette, nuove = @nuove, esito = @esito WHERE id = @idAgg",
                new { lette, nuove, esito = testo.Length > 2000 ? testo[..2000] : testo, idAgg });
            return risultato;
        }
        finally
        {
            await c.ExecuteAsync("EXEC sp_releaseapplock @Resource = 'previsio-news', @LockOwner = 'Session';");
        }
    }
}
