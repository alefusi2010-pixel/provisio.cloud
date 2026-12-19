using System.Security.Claims;
using Dapper;
using Previsio.Core.Berp;
using Previsio.Core.Data;
using Previsio.Core.Prospetto;

namespace Previsio.Web;

/// <summary>
/// Pagina CFO su /cfo (cartella cfo/), API sotto /api/cfo: bilancio 2025 da compilare a mano e «Simula rating».
/// La popola «Esporta previsionale a CFO» del prospetto (POST /api/prospetto/cfo/esporta, solo ADMIN), che crea o aggiorna
/// l'utente del CFO (Cfo:Utente, predefinito «massimo») con la stessa password di chi esporta: si copia l'hash, la password non passa mai in chiaro.
/// L'utente del CFO vede solo /cfo (filtro in Program.cs).
/// </summary>
public static class CfoApi
{
    public const string Url = "/cfo";
    public const string Policy = "cfo";
    public static string Utente { get; private set; } = "massimo";

    public static void Configura(IConfiguration cfg) { if (cfg["Cfo:Utente"] is { Length: > 0 } u) Utente = u.Trim(); }

    public static bool EUtenteCfo(ClaimsPrincipal u) => string.Equals(u.Identity?.Name, Utente, StringComparison.OrdinalIgnoreCase);

    /// <summary>Percorsi che l'utente del CFO può aprire: la sua pagina, le sue API, accesso e uscita.</summary>
    public static bool PercorsoCfo(PathString p) =>
        p.StartsWithSegments(Url, StringComparison.OrdinalIgnoreCase) || p.StartsWithSegments("/api/cfo", StringComparison.OrdinalIgnoreCase)
        || p.StartsWithSegments("/api/auth", StringComparison.OrdinalIgnoreCase) || p.StartsWithSegments("/accedi", StringComparison.OrdinalIgnoreCase)
        || p.StartsWithSegments("/esci", StringComparison.OrdinalIgnoreCase) || p.StartsWithSegments("/salute", StringComparison.OrdinalIgnoreCase);

    static IResult Errore(string msg, int codice = 400) => Results.Json(new { errori = new[] { msg } }, statusCode: codice);

    /// <summary>Valori 2025 con cui l'esportazione popola la pagina: contabilità 2025 se c'è, altrimenti il bilancio 2025 inserito a mano, altrimenti l'ultimo della pagina CFO.</summary>
    static async Task<(Dictionary<string, decimal?> valori, string fonte)> ValoriEsportazioneAsync(Db db)
    {
        if (await ProspettoApi.ContabilitaAsync(db, Cfo.Anno) is { } c)
            return (BilancioPartenza.DaContabilita(c.voci, c.risultato).ToDictionary(x => x.Key, x => (decimal?)Math.Round(x.Value, 2)), "contabilità");
        var man = (await BilancioPartenza.LeggiAsync(db, Cfo.Anno)).valori;
        if (man.Values.Any(v => v is not null)) return (man.ToDictionary(x => x.Key, x => x.Value), "bilancio inserito a mano");
        if (await Cfo.UltimoAsync(db, Cfo.Anno) is { } u) return (u.valori, "pagina CFO");
        return (new(), "nessuno");
    }

    public static void Mappa(WebApplication app)
    {
        // esportazione dal prospetto: popola la pagina e prepara l'accesso del CFO
        app.MapPost("/api/prospetto/cfo/esporta", async (HttpContext ctx, Db db) =>
        {
            var chi = Accesso.Utente(ctx);
            using var c = await db.ApriAsync();
            var hash = await c.ExecuteScalarAsync<string?>("SELECT passwordHash FROM previsio.Utenti WHERE username = @u", new { u = chi });
            if (hash is null) return Errore("Utente non trovato.", 403);
            if (string.Equals(chi, Utente, StringComparison.OrdinalIgnoreCase)) return Errore("L'utente del CFO non può esportare.", 403);
            var esiste = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM previsio.Utenti WHERE username = @u", new { u = Utente }) > 0;
            if (esiste)
                await c.ExecuteAsync("UPDATE previsio.Utenti SET passwordHash = @hash, attivo = 1, tentativiFalliti = 0, bloccatoFino = NULL WHERE username = @u", new { u = Utente, hash });
            else
                await c.ExecuteAsync("INSERT INTO previsio.Utenti (username, nome, ruolo, passwordHash, attivo) VALUES (@u, @nome, 'LETTURA', @hash, 1)",
                    new { u = Utente, nome = "CFO", hash });
            var (valori, fonte) = await ValoriEsportazioneAsync(db);
            var settore = (await Cfo.UltimoAsync(db, Cfo.Anno))?.settore;
            await Cfo.SalvaAsync(db, Cfo.Anno, Cfo.Esportazione, valori, settore, chi);
            await Accesso.Registro(db, chi, "esporta-cfo", $"{Cfo.Anno}: valori da {fonte}; utente {Utente} {(esiste ? "aggiornato" : "creato")}");
            return Results.Json(new { url = Url + "/", utente = Utente, anno = Cfo.Anno, fonte, creato = !esiste });
        }).RequireAuthorization(Accesso.Admin);

        var api = app.MapGroup("/api/cfo").RequireAuthorization(Policy);

        api.MapGet("", async (Db db, HttpContext ctx) =>
        {
            var bilanci = new Dictionary<string, BilancioCfo?>();
            foreach (var col in Cfo.Colonne) bilanci[col.id] = await Cfo.UltimoAsync(db, col.anno, col.simulazione);
            // la simulazione, finché non viene salvata, parte dai valori del 2026 bloccato
            foreach (var col in Cfo.Colonne.Where(c => c.simulazione && bilanci[c.id] is null))
                if (Cfo.Colonne.FirstOrDefault(c => c.bloccata && c.anno == col.anno) is { } b && bilanci[b.id] is { } rif)
                    bilanci[col.id] = rif with { origine = "copia" };
            return Results.Json(new
            {
                anni = Cfo.Colonne.Select(c => c.id), colonne = Cfo.Colonne, macro = BilancioPartenza.Macro, bilanci, utente = Accesso.Utente(ctx), admin = ctx.User.IsInRole("ADMIN"),
                settori = AnalisiRating.Settori.Select(x => new { codice = x.Key, x.Value.nome }), settorePredefinito = AnalisiRating.SettorePredefinito
            });
        });

        api.MapPut("/{colonna}", async (string colonna, SalvaCfo req, Db db, HttpContext ctx) =>
        {
            if (Cfo.Colonna(colonna) is not { } col) return Errore("Colonna non prevista nella pagina CFO.");
            if (col.bloccata) return Errore($"La colonna {col.titolo} è bloccata: non si può modificare.");
            if (Cfo.Valida(req) is { } err) return Errore(err);
            await Cfo.SalvaAsync(db, col.anno, col.simulazione ? Cfo.Simulazione : Cfo.Salvataggio, req.valori!, req.settore, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "cfo-bilancio", $"{col.titolo}: {req.valori!.Count(v => v.Value is not null)} valori");
            return Results.Json(new { colonna = col.id });
        });

        // «Porta la simulazione nel bloccato» (solo ADMIN, scelta di paolo 16/12/2026): l'ultima simulazione salvata diventa il nuovo 2026 bloccato.
        // Si scrive una riga nuova (origine «da-simulazione»): la fotografia precedente resta nella tabella, nulla si cancella.
        api.MapPost("/{colonna}/blocca", async (string colonna, Db db, HttpContext ctx) =>
        {
            if (Cfo.Colonna(colonna) is not { simulazione: true } sim) return Errore("Si può bloccare solo una colonna di simulazione.");
            if (Cfo.Colonne.FirstOrDefault(c => c.bloccata && c.anno == sim.anno) is not { } blocc) return Errore("Nessuna colonna bloccata per quest'anno.");
            if (await Cfo.UltimoAsync(db, sim.anno, true) is not { } b) return Errore("Salva prima la simulazione: si blocca l'ultima versione salvata.");
            await Cfo.SalvaAsync(db, blocc.anno, Cfo.DaSimulazione, b.valori, b.settore, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "cfo-blocca", $"{blocc.titolo}: valori della simulazione salvata il {b.creatoIl:dd/MM/yyyy HH:mm}");
            return Results.Json(new { colonna = blocc.id });
        }).RequireAuthorization(Accesso.Admin);

        // Gestione pagamenti (richiesta di paolo 19/12/2026): uscite previste per giorno lavorativo e per voce (schema RETELIT).
        // mese = «aaaa-mm», predefinito gennaio dell'anno dopo. Le scrive l'utente del CFO o un ADMIN; ogni modifica resta nello storico.
        api.MapGet("/pagamenti", async (string? mese, Db db, HttpContext ctx) =>
        {
            var m = PagamentiCfo.MesePredefinito(DateTime.Today);
            if (!string.IsNullOrWhiteSpace(mese) && !PagamentiCfo.LeggiMese(mese, out m)) return Errore("Mese non valido (aaaa-mm).");
            var righe = await PagamentiCfo.LeggiAsync(db, m);
            var voci = await PagamentiCfo.VociAsync(db);
            var scar = Scaricamenti.PerGiorno(await Scaricamenti.LeggiAsync(db, m), m);
            var target = await PagamentiCfo.TargetAsync(db, m);
            var ricorrenti = await PagamentiCfo.RicorrentiAsync(db);
            // voci che si riempiono da IFM dove la cella è vuota: rate dei finanziamenti nel giorno di scadenza, costi mensili (GRENKE) il primo giorno lavorativo
            var rateIfm = await PagamentiCfo.RateIfmAsync(db, m);
            var daIfm = new Dictionary<string, object>
            {
                [PagamentiCfo.VoceFinanziamenti] = new { titolo = "Rate dal piano di IFM", giorni = rateIfm.ToDictionary(x => x.Key.ToString("yyyy-MM-dd"), x => new { x.Value.totale, x.Value.dettaglio }) }
            };
            foreach (var (voce, (fonte, giorni)) in await PagamentiCfo.CostiIfmAsync(db, m))
                daIfm[voce] = new { titolo = "Da IFM, " + fonte, giorni = giorni.ToDictionary(x => x.Key.ToString("yyyy-MM-dd"), x => new { totale = x.Value.Values.Sum(), dettaglio = x.Value }) };
            var giorniM = PagamentiCfo.GiorniLavorativi(m);
            var ultima = righe.OrderByDescending(r => r.aggiornatoIl).FirstOrDefault();
            return Results.Json(new
            {
                mese = m.ToString("yyyy-MM"),
                giorni = PagamentiCfo.GiorniLavorativi(m).Select(d => d.ToString("yyyy-MM-dd")),
                voci, gruppi = PagamentiCfo.Gruppi, entrate = PagamentiCfo.Entrate, cassaIniziale = PagamentiCfo.CassaIniziale, bonificiMese = PagamentiCfo.BonificiMese, carteMese = PagamentiCfo.CarteMese, sddMese = PagamentiCfo.SddMese, castelletto = new { iniziale = PagamentiCfo.CastellettoIniziale, scaricamenti = PagamentiCfo.Scaricamenti, anticipi = PagamentiCfo.AnticipiSdd, giorni = PagamentiCfo.GiorniAnticipi(giorniM), quota = PagamentiCfo.Quota(target), quotaCodice = PagamentiCfo.QuotaAnticipoCodice, quotaPredefinita = PagamentiCfo.QuotaAnticipo },
                target, targetTotale = PagamentiCfo.TargetTotale,
                daIfm,
                ricorrenti = ricorrenti.Select(r => new { r.codice, r.nome, r.giorno, r.importo, indice = PagamentiCfo.GiornoRicorrente(giorniM, r.giorno) }),
                scaricamenti = scar.ToDictionary(x => x.Key.ToString("yyyy-MM-dd"), x => new { x.Value.totale, x.Value.banche }), admin = ctx.User.IsInRole("ADMIN"), utente = Accesso.Utente(ctx),
                importi = righe.Where(r => r.importo is not null).Select(r => new { data = r.data.ToString("yyyy-MM-dd"), r.voce, r.importo }),
                aggiornatoIl = righe.Count == 0 ? (DateTime?)null : ultima.aggiornatoIl,
                aggiornatoDa = ultima.aggiornatoDa
            });
        });

        api.MapPut("/pagamenti", async (SalvaPagamenti req, Db db, HttpContext ctx) =>
        {
            if (!PagamentiCfo.LeggiMese(req.mese, out var m)) return Errore("Mese non valido (aaaa-mm).");
            if (PagamentiCfo.Valida(req, m, await PagamentiCfo.VociAsync(db), (await PagamentiCfo.RicorrentiAsync(db)).Select(r => r.codice)) is { } err) return Errore(err);
            var cambiate = await PagamentiCfo.SalvaAsync(db, req.importi ?? [], Accesso.Utente(ctx));
            if (cambiate > 0) await Accesso.Registro(db, Accesso.Utente(ctx), "cfo-pagamenti", $"{m:MM/yyyy}: {cambiate} celle modificate");
            return Results.Json(new { mese = m.ToString("yyyy-MM"), cambiate });
        });

        // Target di spesa massimo per voce e mese: lo decide l'amministratore (solo ADMIN scrive, richiesta di paolo 19/12/2026); il CFO lo vede.
        api.MapPut("/pagamenti/target", async (SalvaTarget req, Db db, HttpContext ctx) =>
        {
            if (!PagamentiCfo.LeggiMese(req.mese, out var m)) return Errore("Mese non valido (aaaa-mm).");
            if (PagamentiCfo.ValidaTarget(req, await PagamentiCfo.VociAsync(db)) is { } err) return Errore(err);
            var cambiati = await PagamentiCfo.SalvaTargetAsync(db, m, req.target ?? [], Accesso.Utente(ctx));
            if (cambiati > 0) await Accesso.Registro(db, Accesso.Utente(ctx), "cfo-pagamenti-target", $"{m:MM/yyyy}: {cambiati} target modificati");
            return Results.Json(new { mese = m.ToString("yyyy-MM"), cambiati });
        }).RequireAuthorization(Accesso.Admin);

        // Scaricamenti dei castelletti (richiesta di paolo 19/12/2026): si incolla l'elenco della banca; le righe già caricate si saltano, nulla si cancella.
        api.MapPost("/pagamenti/scaricamenti", async (ImportaScaricamenti req, Db db, HttpContext ctx) =>
        {
            if (string.IsNullOrWhiteSpace(req.testo)) return Errore("Incolla l'elenco degli scaricamenti.");
            if (req.testo.Length > 2_000_000) return Errore("Testo troppo lungo: caricalo in più volte.");
            var (righe, errori) = Scaricamenti.Leggi(req.testo);
            if (righe.Count == 0) return Errore(errori.Count > 0 ? string.Join(" ", errori.Take(5)) : "Nessuno scaricamento nel testo.");
            var (inseriti, giaPresenti) = await Scaricamenti.ImportaAsync(db, righe, Accesso.Utente(ctx));
            if (inseriti > 0) await Accesso.Registro(db, Accesso.Utente(ctx), "cfo-scaricamenti", $"{inseriti} scaricamenti caricati, {giaPresenti} già presenti");
            return Results.Json(new { inseriti, giaPresenti, totale = righe.Sum(r => r.importo), errori });
        });

        // «Nuovo fornitore» in alto nella pagina dei pagamenti (richiesta di paolo 19/12/2026): una voce in più in fondo al gruppo scelto.
        api.MapPost("/pagamenti/fornitori", async (NuovoFornitore req, Db db, HttpContext ctx) =>
        {
            if (PagamentiCfo.ValidaFornitore(req.nome, req.gruppo, await PagamentiCfo.VociAsync(db)) is { } err) return Errore(err);
            var v = await PagamentiCfo.AggiungiFornitoreAsync(db, req.nome!, req.gruppo!, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "cfo-pagamenti-fornitore", $"{v.nome} ({v.gruppo})");
            return Results.Json(v);
        });

        // Incassi ricorrenti (richiesta di paolo 19/12/2026): stesso importo ogni mese nello stesso giorno; stesso nome e giorno = modifica, importo 0 = tolto.
        api.MapPost("/pagamenti/ricorrenti", async (SalvaIncassoRicorrente req, Db db, HttpContext ctx) =>
        {
            if (PagamentiCfo.ValidaRicorrente(req) is { } err) return Errore(err);
            var (id, nuovo) = await PagamentiCfo.SalvaRicorrenteAsync(db, req, Accesso.Utente(ctx));
            if (id == 0) return Errore("Non c'è un incasso ricorrente con questo nome e questo giorno da togliere.");
            await Accesso.Registro(db, Accesso.Utente(ctx), "cfo-incasso-ricorrente", $"{PagamentiCfo.Normalizza(req.nome)} il {req.giorno}: {req.importo:N2}{(nuovo ? " (nuovo)" : "")}");
            return Results.Json(new { id, nuovo });
        });

        // Fatturato per competenza mese per mese dalle fatture attive di BERP (richiesta di paolo 18/12/2026; sola lettura).
        // Tabella per mese per chi vede il CFO; il dettaglio delle righe (fatture, clienti, descrizioni) solo agli ADMIN (richiesta di silvia 18/12/2026).
        // dal = «aaaa-mm», predefinito ottobre dell'anno in corso.
        api.MapGet("/competenza", async (string? dal, Db db, HttpContext ctx) =>
        {
            var inizio = CompetenzaFatture.DalPredefinito(DateTime.Today);
            if (!string.IsNullOrWhiteSpace(dal))
            {
                if (!DateTime.TryParseExact(dal.Trim() + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out inizio)
                    || inizio.Year < 2000 || inizio > DateTime.Today)
                    return Errore("Mese di partenza non valido (aaaa-mm, non nel futuro).");
            }
            var ris = await CompetenzaFatture.CalcolaAsync(db, inizio, DateTime.Today);
            var admin = ctx.User.IsInRole("ADMIN");
            return Results.Json(new { ris.dal, ris.mesi, righe = admin ? ris.righe : [], ris.fattureLette, ris.righeLette, righeConPeriodo = ris.righe.Count, ris.calcolatoIl, admin,
                ris.fattureSenzaRighe, ris.fattureDaXml });
        });

        // XML FatturaPA delle fatture attive (.xml, .p7m, .zip; solo ADMIN, scelta di paolo 19/12/2026): le righe servono al fatturato per competenza
        // per le fatture che in BERP hanno solo i totali (CRM, 2025). Si aggiungono righe nuove, una fattura già caricata si salta, nulla si cancella.
        // XML delle fatture attive: la lettura dei file avviene nella richiesta, il salvataggio in background (gli zip dello SDI hanno migliaia di fatture
        // e una richiesta lunga verrebbe interrotta); la pagina manda un file per volta e segue l'avanzamento con GET /competenza/xml/{id}
        api.MapPost("/competenza/xml", async (HttpContext ctx, Db db) =>
        {
            if (!ctx.Request.HasFormContentType) return Errore("Nessun file ricevuto.");
            var form = await ctx.Request.ReadFormAsync();
            if (form.Files.Count == 0) return Errore("Nessun file ricevuto.");
            var utente = Accesso.Utente(ctx);
            var fatture = new List<FatturaPA.Fattura>(); var errori = new List<string>();
            foreach (var file in form.Files)
            {
                var ms = new MemoryStream();
                await file.CopyToAsync(ms);
                var e = FatturaPA.Leggi(file.FileName, ms.ToArray());
                fatture.AddRange(e.Fatture); errori.AddRange(e.Errori);
            }
            var lavoro = new LavoroXml { Totale = fatture.Count, Nome = string.Join(", ", form.Files.Select(f => f.FileName)) };
            lock (LavoriXml)
            {
                if (LavoriXml.Values.Any(l => !l.Finito)) return Errore("C'è già un caricamento di XML in corso: aspetta che finisca.");
                LavoriXml[lavoro.Id] = lavoro;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    var esito = await CompetenzaFatture.CaricaXmlAsync(db, fatture, utente, n => lavoro.Fatte = n);
                    esito.errori.InsertRange(0, errori);
                    lavoro.Esito = esito; lavoro.Fatte = fatture.Count;
                    if (esito.caricate.Count > 0) await Accesso.Registro(db, utente, "cfo-xml-fatture-attive", $"{lavoro.Nome}: {esito.caricate.Count} XML caricati, {esito.nonAbbinate.Count} non abbinati");
                }
                catch (Exception e) { lavoro.Errore = e.Message; }
                finally { lavoro.Finito = true; }
            });
            return Results.Json(new { lavoro = lavoro.Id, totale = fatture.Count, errori = errori.Count });
        }).RequireAuthorization(Accesso.Admin).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(200_000_000));

        api.MapGet("/competenza/xml/{id:guid}", (Guid id) =>
        {
            LavoroXml? l;
            lock (LavoriXml) LavoriXml.TryGetValue(id, out l);
            if (l is null) return Results.NotFound(new { errori = new[] { "Caricamento non trovato (forse il sito è stato riavviato): ricarica il file, le fatture già salvate si saltano." } });
            static object Lista(List<string>? a) => new { n = a?.Count ?? 0, esempi = (a ?? []).Take(15) };
            return Results.Json(new
            {
                l.Nome, l.Totale, l.Fatte, l.Finito, l.Errore,
                caricate = Lista(l.Esito?.caricate), giaPresenti = Lista(l.Esito?.giaPresenti), nonAbbinate = Lista(l.Esito?.nonAbbinate), errori = Lista(l.Esito?.errori),
            });
        }).RequireAuthorization(Accesso.Admin);

        api.MapPost("/rating/{colonna}", async (string colonna, SalvaCfo req, Db db) =>
        {
            if (Cfo.Colonna(colonna) is not { } col) return Errore("Colonna non prevista nella pagina CFO.");
            if (Cfo.Valida(req) is { } err) return Errore(err);
            // colonna bloccata: il rating si calcola sempre sui valori salvati, non su quelli mandati dalla pagina
            var valori = col.bloccata ? (await Cfo.UltimoAsync(db, col.anno))?.valori ?? req.valori! : req.valori!;
            var (r, settore) = await ProspettoApi.RatingAsync(db, col.anno, valori, req.settore);
            return Results.Json(ProspettoApi.RatingJson(r, settore));
        });
    }

    sealed class LavoroXml
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string Nome { get; init; } = "";
        public int Totale { get; init; }
        public volatile int Fatte;
        public volatile bool Finito;
        public string? Errore;
        public CompetenzaFatture.EsitoXml? Esito;
    }
    static readonly Dictionary<Guid, LavoroXml> LavoriXml = new();
}
