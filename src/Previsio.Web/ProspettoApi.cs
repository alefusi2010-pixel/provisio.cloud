using System.Globalization;
using System.Text;
using Previsio.Core.Data;
using Previsio.Core.Ifm;
using Previsio.Core.Prospetto;
using P = Previsio.Core.Prospetto.ProspettoFinanziario;

namespace Previsio.Web;

/// <summary>
/// Prospetto finanziario: pagina statica su /prospetto_finanziario (cartella prospetto_finanziario/), API sotto /api/prospetto.
/// Lettura per tutti gli utenti, salvataggio delle ipotesi per ADMIN e CONTABILE, caricamento delle voci per ADMIN.
/// </summary>
/// <summary>Invio del business plan per posta. destinatario: interni o banca; email: uno o più indirizzi separati da virgola.</summary>
public sealed record InvioBusinessPlan(string? tipo, int? scenarioId, int? annoBilancio, string? destinatario, string? banca, string? email, string? messaggio);

public static class ProspettoApi
{
    public const string Url = "/prospetto_finanziario";

    public sealed record NuovoScenario(string? nome, string? descrizione, int? copiaDa);

    static IResult Errore(string msg, int codice = 400) => Results.Json(new { errori = new[] { msg } }, statusCode: codice);

    public static void Mappa(WebApplication app)
    {
        var api = app.MapGroup("/api/prospetto").RequireAuthorization(Accesso.Lettura);

        api.MapGet("", async (int? scenarioId, Db db, HttpContext ctx) =>
        {
            var d = await DatiAsync(db, scenarioId);
            if (d is null) return Errore("Scenario non trovato.", 404);
            var (basi, annoBil, fonteBil) = await BasiAsync(db, d);
            return Results.Json(new
            {
                d.scenario, d.voci, d.ipotesi, d.sezioni, basi, d.fidoCC, d.rateMutui, bilancioBase = new { anno = annoBil, fonte = fonteBil },
                scrittura = ctx.User.IsInRole("ADMIN") || ctx.User.IsInRole("CONTABILE"),
                admin = ctx.User.IsInRole("ADMIN"),
                utente = Accesso.Utente(ctx)
            });
        });

        api.MapGet("/scenari", async (Db db) => Results.Json(await P.ScenariAsync(db)));

        api.MapGet("/risultati", async (int? scenarioId, Db db) =>
            await DatiAsync(db, scenarioId) is { } d ? Results.Json(P.Calcola(d)) : Errore("Scenario non trovato.", 404));

        api.MapGet("/csv", async (int? scenarioId, Db db) =>
        {
            if (await DatiAsync(db, scenarioId) is not { } d) return Errore("Scenario non trovato.", 404);
            var r = P.Calcola(d);
            var it = CultureInfo.GetCultureInfo("it-IT");
            var sb = new StringBuilder("Voce;" + string.Join(';', r.anni) + "\r\n");
            string Riga(string nome, IEnumerable<decimal> v) => "\"" + nome.Replace("\"", "\"\"") + "\";" + string.Join(';', v.Select(x => Math.Round(x).ToString("0", it))) + "\r\n";
            foreach (var v in d.voci) sb.Append(Riga(v.nome, r.anni.Select(a => r.valori[v.codice][a])));
            sb.Append(Riga("Totale incassi", r.totali.Select(t => t.incassi)));
            sb.Append(Riga("Totale uscite operative", r.totali.Select(t => t.usciteOperative)));
            sb.Append(Riga("Cassa netta generata/consumata", r.totali.Select(t => t.cassaNetta)));
            sb.Append(Riga("Gestione straordinaria", r.totali.Select(t => t.straordinari)));
            sb.Append(Riga("Cassa di inizio periodo", r.totali.Select(t => t.cassaInizio)));
            sb.Append(Riga("Cassa di fine periodo", r.totali.Select(t => t.cassaFine)));
            var nomeFile = "prospetto_" + string.Concat(d.scenario.nome.Where(char.IsLetterOrDigit)) + ".csv";
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv; charset=utf-8", nomeFile);
        });

        api.MapPut("/scenari/{id:int}/ipotesi", async (int id, SalvaIpotesi req, Db db, HttpContext ctx) =>
        {
            if (await DatiAsync(db, id) is not { } d || d.scenario.id != id) return Errore("Scenario non trovato.", 404);
            if (P.Valida(d.scenario, d.voci.Select(v => v.codice).ToHashSet(), req) is { } err) return Errore(err);
            await P.SalvaAsync(db, id, req, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "prospetto-ipotesi", $"scenario {id}: {req.ipotesi?.Count ?? 0} ipotesi, {req.sezioni?.Count ?? 0} di sezione");
            return Results.Json(new { id });
        }).RequireAuthorization(Accesso.Scrittura);

        api.MapPost("/scenari", async (NuovoScenario req, Db db, HttpContext ctx) =>
        {
            var nome = req.nome?.Trim();
            if (string.IsNullOrEmpty(nome) || nome.Length > 100) return Errore("Indica un nome (massimo 100 caratteri).");
            if ((await P.ScenariAsync(db)).Any(s => string.Equals(s.nome, nome, StringComparison.OrdinalIgnoreCase))) return Errore("Esiste già uno scenario con questo nome.");
            var id = await P.NuovoScenarioAsync(db, nome, req.descrizione?.Trim(), req.copiaDa, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "prospetto-scenario", $"{id} {nome} (copia da {req.copiaDa?.ToString() ?? "-"})");
            return Results.Json(new { id });
        }).RequireAuthorization(Accesso.Scrittura);

        // business plan in PDF: conto economico e flussi dal prospetto, stato patrimoniale di partenza dalla contabilità di Previsio.
        // destinatario=interno (predefinito: tutto il dettaglio delle voci) o banca (&banca=nome: intestato alla banca, senza il dettaglio interno)
        api.MapGet("/business-plan", async (int? scenarioId, int? annoBilancio, string? tipo, string? destinatario, string? banca, Db db, HttpContext ctx, IConfiguration conf) =>
        {
            var (bp, err) = await BusinessPlanAsync(db, conf, ctx, scenarioId, annoBilancio, tipo, destinatario, banca);
            if (err is not null) return err;
            await Accesso.Registro(db, Accesso.Utente(ctx), "prospetto-business-plan", bp!.descrizione);
            return Results.File(bp.pdf, "application/pdf", bp.nome);
        });

        api.MapGet("/posta", (IConfiguration conf) => Results.Json(new { configurata = Posta.Configurata(conf) }));

        // invio del business plan per posta: a interni (versione completa) o alla banca (versione per la banca, intestata)
        api.MapPost("/business-plan/invia", async (InvioBusinessPlan req, Db db, HttpContext ctx, IConfiguration conf) =>
        {
            if (!Posta.Configurata(conf)) return Errore("L'invio per posta non è configurato sul server (sezione «Posta» di appsettings.Production.json).");
            var dest = req.destinatario?.ToLowerInvariant() switch { "interni" or "interno" => "interno", "banca" => "banca", _ => null };
            if (dest is null) return Errore("Destinatario non valido: interni o banca.");
            if (dest == "banca" && string.IsNullOrWhiteSpace(req.banca)) return Errore("Indica il nome della banca destinataria.");
            if (Posta.Indirizzi(req.email) is not { } indirizzi) return Errore("Indirizzi email non validi (al massimo 10, separati da virgola).");
            var (bp, err) = await BusinessPlanAsync(db, conf, ctx, req.scenarioId, req.annoBilancio, req.tipo, dest, req.banca);
            if (err is not null) return err;
            var azienda = conf["Prospetto:Azienda"] is { Length: > 0 } a ? a : "Active Network";
            var utente = Accesso.Utente(ctx);
            var oggetto = dest == "banca" ? $"{azienda} · Business plan {bp!.tipo} {bp.periodo} per {req.banca!.Trim()}" : $"Business plan {bp!.tipo} {bp.periodo} · uso interno";
            var testo = (string.IsNullOrWhiteSpace(req.messaggio) ? (dest == "banca"
                    ? $"Gentili Signori,\n\nin allegato il business plan {bp.tipo} {bp.periodo} di {azienda}.\n\nCordiali saluti\n{azienda}"
                    : $"In allegato il business plan {bp.tipo} {bp.periodo} (scenario {bp.scenario}), versione completa a uso interno.")
                : req.messaggio.Trim()) + $"\n\n--\nInviato da Previsio ({utente}).";
            try { await Posta.InviaAsync(conf, indirizzi, oggetto, testo, bp.nome, bp.pdf); }
            catch (Exception e) { return Errore("Invio non riuscito: " + e.Message, 502); }
            await Accesso.Registro(db, utente, "prospetto-business-plan-invio", $"{bp.descrizione} → {string.Join(", ", indirizzi)}");
            return Results.Json(new { ok = true, inviatoA = indirizzi });
        }).RequireAuthorization(Accesso.Scrittura);

        // bilancio di partenza (anno prima del prospetto) inserito a mano, finché la contabilità non ha l'esercizio chiuso
        api.MapGet("/bilancio", async (int? anno, Db db, HttpContext ctx) =>
        {
            var a = anno ?? ((await P.ScenariAsync(db)).OrderByDescending(s => s.predefinito).FirstOrDefault()?.annoBase ?? 2027) - 1;
            var stato = await BilancioPartenza.LeggiAsync(db, a);
            object? Cont(int y, (Dictionary<string, decimal> voci, decimal risultato)? c) =>
                c is { } v ? new { anno = y, valori = BilancioPartenza.DaContabilita(v.voci, v.risultato) } : null;
            object? precedente = null;
            for (var y = a - 1; y >= a - 4 && precedente is null; y--) precedente = Cont(y, await ContabilitaAsync(db, y));
            var (utile, attivo, passivo, differenza) = BilancioPartenza.Quadratura(stato.valori);
            return Results.Json(new
            {
                anno = a, macro = BilancioPartenza.Macro, stato,
                scrittura = ctx.User.IsInRole("ADMIN") || ctx.User.IsInRole("CONTABILE"),
                quadratura = new { utile, attivo, passivo, differenza },
                contabilita = Cont(a, await ContabilitaAsync(db, a)),
                precedente
            });
        });

        api.MapPut("/bilancio/{anno:int}", async (int anno, SalvaBilancio req, Db db, HttpContext ctx) =>
        {
            if (anno < 2000 || anno > 2100) return Errore("Anno non valido.");
            if (BilancioPartenza.Valida(req) is { } err) return Errore(err);
            await BilancioPartenza.SalvaAsync(db, anno, req, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "prospetto-bilancio", $"{anno}: fonte {req.fonte ?? "-"}, {req.valori?.Count(v => v.importo is not null) ?? 0} valori");
            return Results.Json(new { anno });
        }).RequireAuthorization(Accesso.Scrittura);

        // analisi di rating sul bilancio di partenza (anche valori non salvati): Altman, griglia bancaria, Codice della crisi, indici (stime)
        api.MapPost("/rating", async (RichiestaRating req, Db db) =>
        {
            var anno = await AnnoBilancioAsync(db);
            var valori = req.valori ?? (await BilancioPartenza.LeggiAsync(db, anno)).valori.ToDictionary(x => x.Key, x => x.Value);
            if (ArchivioRating.Valida(new SalvaArchivio(valori, null, null)) is { } err && !err.StartsWith("Il bilancio è vuoto")) return Errore("Valori del bilancio non validi.");
            var (r, settore) = await RatingAsync(db, anno, valori, req.settore);
            return Results.Json(RatingJson(r, settore));
        });

        // archivio delle ipotesi di bilancio di partenza con la loro analisi di rating (nulla si cancella)
        api.MapGet("/rating/archivio", async (Db db) =>
        {
            var anno = await AnnoBilancioAsync(db);
            var impronta = await ImprontaCorrenteAsync(db, anno);
            return Results.Json(new { anno, voci = await ArchivioRating.ElencoAsync(db, anno, impronta) });
        });
        api.MapGet("/rating/archivio/{id:int}", async (int id, Db db) =>
            await ArchivioRating.LeggiAsync(db, id) is { } a ? Results.Json(a) : Errore("Ipotesi non trovata nell'archivio.", 404));
        api.MapPost("/rating/archivio", async (SalvaArchivio req, Db db, HttpContext ctx) =>
        {
            if (ArchivioRating.Valida(req) is { } err) return Errore(err);
            var anno = await AnnoBilancioAsync(db);
            var (r, settore) = await RatingAsync(db, anno, req.valori!, req.settore);
            var basi = await BasiSalvateAsync(db);
            var id = await ArchivioRating.SalvaAsync(db, anno, req.valori!, null, req.descrizione, r, settore, basi, false, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "prospetto-archivio-rating", $"salvata ipotesi {id} del bilancio {anno}");
            return Results.Json(new { id });
        }).RequireAuthorization(Accesso.Scrittura);
        // richiamo: l'ipotesi torna nel bilancio di partenza (fonte manuale) e nella Base 2026; lo stato di prima, se non è già in archivio, si archivia da solo
        api.MapPost("/rating/archivio/{id:int}/ripristina", async (int id, Db db, HttpContext ctx) =>
        {
            if (await ArchivioRating.LeggiAsync(db, id) is not { } a) return Errore("Ipotesi non trovata nell'archivio.", 404);
            var anno = await AnnoBilancioAsync(db);
            if (a.anno != anno) return Errore($"L'ipotesi è del bilancio {a.anno}, il prospetto ora parte dal {anno}.");
            var utente = Accesso.Utente(ctx);
            var stato = await BilancioPartenza.LeggiAsync(db, anno);
            var basiOra = await BasiSalvateAsync(db);
            var impOra = ArchivioRating.Impronta(stato.valori, basiOra);
            if (stato.valori.Values.Any(v => v is not null) && !(await ArchivioRating.ElencoAsync(db, anno, impOra)).Any(v => v.inUso))
            {
                var (rOra, sOra) = await RatingAsync(db, anno, stato.valori, a.settore);
                await ArchivioRating.SalvaAsync(db, anno, stato.valori, null, "salvata in automatico prima di un richiamo", rOra, sOra, basiOra, true, utente);
            }
            await BilancioPartenza.SalvaAsync(db, anno, new SalvaBilancio("manuale", stato.note,
                BilancioPartenza.Macro.Select(m => new ValoreManuale(m.codice, a.valori.GetValueOrDefault(m.codice))).ToList()), utente);
            if (a.basi is { } bs && await P.LeggiAsync(db, null) is { } d)
            {
                var ric = d.voci.Where(v => v.tipo == P.Ricorrente).Select(v => v.codice).ToHashSet();
                var req = new SalvaBasi(bs.Where(b => ric.Contains(b.codice)).ToList());
                if (BasiCassa.Valida(req, d.voci) is null) await BasiCassa.SalvaAsync(db, req, utente);
            }
            await ArchivioRating.RegistraRipristinoAsync(db, id, utente);
            await Accesso.Registro(db, utente, "prospetto-archivio-rating", $"richiamata ipotesi {id} nel bilancio {anno}");
            return Results.Json(new { id, anno });
        }).RequireAuthorization(Accesso.Scrittura);

        // collegamento con IFM: voci di IFM abbinate a voci del prospetto, importi annui del prospetto ripartiti sui mesi di IFM
        api.MapGet("/ifm", async (Db db, IDatiIfm dati, HttpContext ctx) =>
        {
            var imp = await CollegamentoIfm.LeggiAsync(db);
            var scenari = await P.ScenariAsync(db);
            var d = await DatiAsync(db, imp.scenarioId);
            var r = d is null ? null : P.Calcola(d);
            var anni = r?.anni.Select(a => (int)a).ToList() ?? [];
            var anag = (await dati.RigheAsync(SchemaDatiIfm.Trova("voci")!)).ToDictionary(x => x["voce"]?.ToString() ?? "", x => x);
            var vociIfm = new List<object>();
            foreach (var (nomeTab, uscita) in new[] { ("entrate_mensili", false), ("costi_mensili", true) })
            {
                var righe = Mensili(await dati.RigheAsync(SchemaDatiIfm.Trova(nomeTab)!));
                foreach (var g in righe.GroupBy(x => x.voce).OrderBy(g => g.Key))
                    vociIfm.Add(new
                    {
                        voce = g.Key, tipo = uscita ? "uscita" : "entrata",
                        macrocategoria = anag.TryGetValue(g.Key, out var a) ? a["macrocategoria"] : null,
                        totali = anni.ToDictionary(y => y.ToString(), y => Math.Round(g.Where(x => x.mese.StartsWith(y + "-")).Sum(x => x.importo)))
                    });
            }
            return Results.Json(new
            {
                impostazioni = imp, scenari, scenarioUsato = d?.scenario.id, anni,
                scrittura = ctx.User.IsInRole("ADMIN") || ctx.User.IsInRole("CONTABILE"),
                vociProspetto = d?.voci.Select(v => new
                {
                    v.codice, v.nome, v.sezione, v.tipo, v.padre,
                    totali = anni.ToDictionary(y => y.ToString(), y => Math.Round(r!.valori[v.codice][(short)y]))
                }),
                vociIfm
            });
        });

        api.MapPut("/ifm", async (SalvaCollegamentoIfm req, Db db, HttpContext ctx) =>
        {
            var d = await DatiAsync(db, req.scenarioId);
            if (d is null) return Errore("Scenario non trovato.", 404);
            if (CollegamentoIfm.Valida(req, d.voci) is { } err) return Errore(err);
            await CollegamentoIfm.SalvaAsync(db, req, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "prospetto-ifm", $"attivo {req.attivo}, scenario {req.scenarioId?.ToString() ?? "predefinito"}, {req.abbinamenti?.Count(a => !string.IsNullOrEmpty(a.codiceProspetto)) ?? 0} abbinamenti");
            return Results.Json(new { ok = true });
        }).RequireAuthorization(Accesso.Scrittura);

        // base 2026 delle voci di cassa: collegamento alle macrocategorie del bilancio di partenza e aliquote IVA
        api.MapGet("/basi", async (Db db, HttpContext ctx) =>
        {
            if (await P.LeggiAsync(db, null) is not { } d) return Errore("Nessuno scenario.", 404);
            var salvati = await BasiCassa.LeggiAsync(db);
            var (basi, annoBil, fonteBil) = await BasiAsync(db, d);
            return Results.Json(new
            {
                anno = annoBil, fonte = fonteBil,
                macro = BilancioPartenza.Macro.Where(m => m.prospetto == "CE" && m.segno != 0 && !BilancioPartenza.NonCollegabili.Contains(m.codice)),
                collegamenti = BasiCassa.Effettivi(d.voci, salvati), proposti = salvati.Count == 0,
                basi, voci = d.voci.Where(v => v.tipo == P.Ricorrente).Select(v => new { v.codice, v.nome, v.sezione, v.padre, v.valoreBase }),
                scrittura = ctx.User.IsInRole("ADMIN") || ctx.User.IsInRole("CONTABILE")
            });
        });

        api.MapPut("/basi", async (SalvaBasi req, Db db, HttpContext ctx) =>
        {
            if (await P.LeggiAsync(db, null) is not { } d) return Errore("Nessuno scenario.", 404);
            if (BasiCassa.Valida(req, d.voci) is { } err) return Errore(err);
            await BasiCassa.SalvaAsync(db, req, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "prospetto-basi", $"{req.collegamenti?.Count ?? 0} voci, {req.collegamenti?.Count(c => c.macro is not null) ?? 0} collegate al bilancio");
            return Results.Json(new { ok = true });
        }).RequireAuthorization(Accesso.Scrittura);

        // andamento reale: importi effettivi per voce, cumulati dal 1° gennaio a una data, da confrontare con il target dell'anno
        api.MapGet("/consuntivi", async (Db db, HttpContext ctx) => Results.Json(new
        {
            righe = (await Consuntivi.LeggiAsync(db)).Where(x => x.importo is not null)
                .Select(x => new { data = x.data.ToString("yyyy-MM-dd"), x.codice, x.importo }),
            scrittura = ctx.User.IsInRole("ADMIN") || ctx.User.IsInRole("CONTABILE")
        }));

        api.MapPut("/consuntivi", async (SalvaConsuntivi req, Db db, HttpContext ctx) =>
        {
            if (await P.LeggiAsync(db, null) is not { } d) return Errore("Nessuno scenario.", 404);
            if (Consuntivi.Valida(req, d.voci, MovimentiBanca.AnniRilevazione(d.scenario)) is { } err) return Errore(err);
            await Consuntivi.SalvaAsync(db, req, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "prospetto-consuntivi", $"{req.data:yyyy-MM-dd}: {req.importi?.Count(i => i.importo is not null) ?? 0} importi");
            return Results.Json(new { ok = true });
        }).RequireAuthorization(Accesso.Scrittura);

        // andamento reale dai movimenti bancari: lo script Import-Movimenti.ps1 manda ogni mattina gli importi giorno per giorno e per tipo
        // (POST /invio con la chiave Prospetto:ChiaveMovimenti nell'header X-Chiave, senza accesso); qui si vedono e si cambiano i collegamenti tipo → voce
        api.MapGet("/movimenti", async (Db db, HttpContext ctx, IConfiguration conf) =>
        {
            if (await P.LeggiAsync(db, null) is not { } d) return Errore("Nessuno scenario.", 404);
            var salvati = await MovimentiBanca.CollegamentiAsync(db);
            var u = await MovimentiBanca.UltimoAsync(db);
            var al = await MovimentiBanca.UltimoGiornoAsync(db);
            var tot = al is null ? [] : await MovimentiBanca.TotaliAsync(db, al.Value);
            var esito = MovimentiBanca.Abbina(d.voci, salvati, tot);
            var tipi = tot.Where(t => !string.IsNullOrWhiteSpace(t.tipo)).Select(t => t.tipo!.Trim().ToUpperInvariant())
                .Concat(salvati.Select(s => s.tipo)).Distinct().OrderBy(t => t, StringComparer.Ordinal).ToList();
            return Results.Json(new
            {
                attivo = (conf["Prospetto:ChiaveMovimenti"]?.Length ?? 0) >= 32,
                ultimo = u is null ? null : new { ricevutoIl = DateTime.SpecifyKind(u.ricevutoIl, DateTimeKind.Utc), dal = u.dal.ToString("yyyy-MM-dd"), al = u.al.ToString("yyyy-MM-dd"), u.movimenti },
                rilevazione = al?.ToString("yyyy-MM-dd"),
                esito.nonAbbinati, esito.nonClassificati, esito.nonClassificatiUscite,
                tipi = tipi.Select(t =>
                {
                    var c = MovimentiBanca.Effettivo(t, d.voci, salvati);
                    var x = tot.Where(y => (y.tipo ?? "").Trim().ToUpperInvariant() == t).ToList();
                    return new { tipo = t, c.codice, c.escluso, salvato = salvati.Any(s => s.tipo == t), entrate = x.Sum(y => y.entrate), uscite = x.Sum(y => y.uscite), movimenti = x.Sum(y => y.movimenti) };
                }),
                voci = d.voci.Where(v => v.tipo != P.Aggregato).Select(v => new { v.codice, v.nome, v.sezione }),
                scrittura = ctx.User.IsInRole("ADMIN") || ctx.User.IsInRole("CONTABILE")
            });
        });

        api.MapPut("/movimenti", async (SalvaCollegamentiMovimenti req, Db db, HttpContext ctx) =>
        {
            if (await P.LeggiAsync(db, null) is not { } d) return Errore("Nessuno scenario.", 404);
            if (MovimentiBanca.ValidaCollegamenti(req, d.voci) is { } err) return Errore(err);
            await MovimentiBanca.SalvaCollegamentiAsync(db, req, Accesso.Utente(ctx));
            var esito = await MovimentiBanca.RicalcolaUltimoAsync(db, d.voci);
            await Accesso.Registro(db, Accesso.Utente(ctx), "prospetto-movimenti", $"{req.collegamenti?.Count ?? 0} collegamenti");
            return Results.Json(new { ok = true, importi = esito?.importi.Count ?? 0 });
        }).RequireAuthorization(Accesso.Scrittura);

        app.MapPost("/api/prospetto/movimenti/invio", async (InvioMovimenti req, Db db, HttpContext ctx, IConfiguration conf) =>
        {
            if (!MovimentiBanca.ChiaveValida(conf["Prospetto:ChiaveMovimenti"], ctx.Request.Headers["X-Chiave"].ToString()))
                return Errore("Chiave mancante o non valida.", 401);
            if (await P.LeggiAsync(db, null) is not { } d) return Errore("Nessuno scenario.", 404);
            if (MovimentiBanca.Valida(req, MovimentiBanca.AnniRilevazione(d.scenario), DateTime.Today) is { } err) return Errore(err);
            var esito = await MovimentiBanca.RegistraAsync(db, req, d.voci);
            var date = req.giorni!.Select(g => g.data!.Value.Date).ToList();
            await Accesso.Registro(db, MovimentiBanca.Utente, "prospetto-movimenti-invio", $"{date.Min():yyyy-MM-dd}–{date.Max():yyyy-MM-dd}: {req.giorni!.Count} righe, {esito.nonAbbinati.Count} tipi non abbinati");
            return Results.Json(new
            {
                dal = date.Min().ToString("yyyy-MM-dd"), al = date.Max().ToString("yyyy-MM-dd"), righe = req.giorni!.Count,
                voci = esito.importi.Select(i => new { i.codice, i.importo }),
                esito.nonAbbinati, esito.esclusi, esito.nonClassificati, esito.nonClassificatiUscite
            });
        }).AllowAnonymous();

        // il file prospetto-dati.json (voci e valori dell'anno base) non sta nel repository: lo carica un ADMIN da qui
        // o sul server con "Previsio.Importer prospetto-dati --file ..."
        api.MapPost("/importa", async (HttpRequest r, Db db, HttpContext ctx) =>
        {
            string json;
            using (var sr = new StreamReader(r.Body, Encoding.UTF8)) json = await sr.ReadToEndAsync();
            if (json.Length > 1_000_000) return Errore("File troppo grande.");
            FileDati f;
            try { f = P.LeggiFile(json); } catch (Exception ex) { return Errore("File non leggibile: " + ex.Message); }
            var err = P.ControllaFile(f);
            if (err.Count > 0) return Results.Json(new { errori = err }, statusCode: 400);
            var n = await P.CaricaFileAsync(db, f, Accesso.Utente(ctx));
            await Accesso.Registro(db, Accesso.Utente(ctx), "prospetto-importa", $"{n} voci");
            return Results.Json(new { voci = n });
        }).RequireAuthorization(Accesso.Admin);
    }

    static List<RigaMensileIfm> Mensili(IEnumerable<Dictionary<string, object?>> righe) =>
        righe.Where(x => x["mese"] is string && x["voce"] is not null)
            .Select(x => new RigaMensileIfm((string)x["mese"]!, x["voce"]!.ToString()!, x["importo"] is double d ? d : Convert.ToDouble(x["importo"] ?? 0d, CultureInfo.InvariantCulture))).ToList();

    /// <summary>
    /// Righe mensili di IFM con gli anni del prospetto ricalcolati dagli importi annui del prospetto, se il collegamento è attivo e ci sono abbinamenti;
    /// altrimenti null (IFM usa i suoi dati).
    /// </summary>
    public static async Task<(List<Dictionary<string, object?>> righe, string scenario, IReadOnlyList<short> anni, int voci)?> CollegaIfmAsync(Db db, IReadOnlyList<Dictionary<string, object?>> righe, bool uscita)
    {
        var imp = await CollegamentoIfm.LeggiAsync(db);
        if (!imp.attivo || imp.abbinamenti.Count == 0) return null;
        if (await DatiAsync(db, imp.scenarioId) is not { } d) return null;
        var r = P.Calcola(d);
        var esito = CollegamentoIfm.Applica(Mensili(righe), uscita, imp.abbinamenti, r);
        return (esito.Select(x => new Dictionary<string, object?> { ["mese"] = x.mese, ["voce"] = x.voce, ["importo"] = x.importo }).ToList(),
            d.scenario.nome, r.anni, imp.abbinamenti.Count);
    }

    sealed record BusinessPlanPronto(byte[] pdf, string nome, string tipo, string periodo, string scenario, string descrizione);

    /// <summary>Genera il PDF del business plan per il destinatario (interno o banca). Restituisce il PDF o l'errore da mandare al browser.</summary>
    static async Task<(BusinessPlanPronto? bp, IResult? err)> BusinessPlanAsync(Db db, IConfiguration conf, HttpContext ctx, int? scenarioId, int? annoBilancio,
        string? tipo, string? destinatario, string? banca)
    {
        var t = tipo?.ToLowerInvariant() switch
        {
            null or "" or "economico" => TipoBusinessPlan.Economico,
            "finanziario" => TipoBusinessPlan.Finanziario,
            _ => (TipoBusinessPlan?)null
        };
        if (t is null) return (null, Errore("Tipo non valido: usa economico o finanziario."));
        var perBanca = destinatario?.ToLowerInvariant() == "banca";
        if (perBanca && (string.IsNullOrWhiteSpace(banca) || banca.Trim().Length > 120)) return (null, Errore("Indica il nome della banca destinataria (massimo 120 caratteri)."));
        if (await DatiAsync(db, scenarioId) is not { } d) return (null, Errore("Scenario non trovato.", 404));
        var bil = await BilancioAsync(db, annoBilancio, d.scenario.annoBase);
        if (bil is null) return (null, Errore("Manca il bilancio di partenza: inseriscilo a mano nella sezione «Bilancio di partenza» oppure registra un esercizio con ricavi nella contabilità di Previsio.", 404));
        var azienda = conf["Prospetto:Azienda"] is { Length: > 0 } a ? a : "Active Network";
        var (basi, _, _) = await BasiAsync(db, d with { basi = null });
        var mutui = await MutuiIfm.LeggiAsync(db);
        var piano = BusinessPlan.Calcola(azienda, bil, d, mutui) with { basiDettaglio = basi };
        foreach (var s in await P.ScenariAsync(db))
        {
            if (await DatiAsync(db, s.id) is not { } ds) continue;
            var ps = s.id == d.scenario.id ? piano : BusinessPlan.Calcola(azienda, bil, ds, mutui);
            piano.scenari.Add(BusinessPlan.Confronto(ps));
        }
        // anche l'esercizio prima del bilancio di partenza, dalla contabilità (es. 2025 accanto al 2026 inserito a mano)
        if (annoBilancio is null && await ContabilitaAsync(db, bil.anno - 1) is { } prec && prec.voci.Count > 0)
            piano = BusinessPlan.ConPrecedente(piano, BusinessPlan.Calcola(azienda, new BilancioBase(bil.anno - 1, prec.voci, prec.risultato), d, mutui));
        var dest = perBanca ? new DestinatarioBp(true, banca!.Trim()) : DestinatarioBp.Interno;
        var pdf = BusinessPlanPdf.Genera(piano, DateTime.Now, Accesso.Utente(ctx), t.Value, dest);
        var nt = t.Value.ToString().ToLowerInvariant();
        string Pulito(string x) => string.Concat(x.Where(char.IsLetterOrDigit));
        var nome = $"Business_plan_{nt}_{Pulito(azienda)}_{d.scenario.annoBase}_{d.scenario.annoFine}_" + (perBanca ? Pulito(banca!) : Pulito(d.scenario.nome) + "_interno") + ".pdf";
        return (new BusinessPlanPronto(pdf, nome, nt, $"{d.scenario.annoBase}–{d.scenario.annoFine}", d.scenario.nome,
            $"{nt}, {(perBanca ? "banca " + banca!.Trim() : "interno")}, scenario {d.scenario.id}, bilancio {bil.anno}"), null);
    }

    static async Task<int> AnnoBilancioAsync(Db db) =>
        ((await P.ScenariAsync(db)).OrderByDescending(s => s.predefinito).FirstOrDefault()?.annoBase ?? 2027) - 1;

    /// <summary>Collegamenti effettivi della Base 2026 (salvati o proposti), per l'archivio.</summary>
    static async Task<List<CollegamentoVoce>?> BasiSalvateAsync(Db db) =>
        await P.LeggiAsync(db, null) is { } d ? BasiCassa.Effettivi(d.voci, await BasiCassa.LeggiAsync(db)) : null;

    static async Task<string> ImprontaCorrenteAsync(Db db, int anno) =>
        ArchivioRating.Impronta((await BilancioPartenza.LeggiAsync(db, anno)).valori, await BasiSalvateAsync(db));

    /// <summary>Analisi di rating sui valori dati, con rate e quota capitale dei mutui da IFM, interessi c/c e SBF della base e scoperto dello scenario predefinito.</summary>
    internal static async Task<(AnalisiRatingRisultato r, string settore)> RatingAsync(Db db, int anno, IReadOnlyDictionary<string, decimal?> valori, string? settore)
    {
        var d = await DatiAsync(db, null);
        var rate = await MutuiIfm.RatePerAnnoAsync(db);
        var mutui = await MutuiIfm.LeggiAsync(db);
        decimal B(string c) => d?.basi?.GetValueOrDefault(c) ?? 0m;
        var dati = new DatiRating(rate.TryGetValue(anno, out var ra) && ra > 0 ? ra : null,
            mutui.TryGetValue(anno + 1, out var mu) ? mu.capitale : null,
            Math.Abs(B(P.InteressiCC) + B("INT_SBF")), d?.fidoCC ?? 0m);
        var sc = settore is not null && AnalisiRating.Settori.ContainsKey(settore) ? settore : AnalisiRating.SettorePredefinito;
        return (AnalisiRating.Calcola(anno, valori, sc, dati), sc);
    }

    internal static object RatingJson(AnalisiRatingRisultato r, string settore) => new
    {
        r.anno, r.settore, r.modelli, r.indici, r.ipotesi, r.avvertenze,
        settori = AnalisiRating.Settori.Select(x => new { codice = x.Key, x.Value.nome }), settoreScelto = settore
    };

    /// <summary>Dati dello scenario con le basi dell'anno prima del prospetto (bilancio di partenza + IVA) per le voci ricorrenti.</summary>
    public static async Task<DatiProspetto?> DatiAsync(Db db, int? scenarioId)
    {
        if (await P.LeggiAsync(db, scenarioId) is not { } d) return null;
        var (basi, _, _) = await BasiAsync(db, d);
        var rate = await MutuiIfm.RatePerAnnoAsync(db);
        return d with { basi = basi.ToDictionary(b => b.codice, b => b.importo),
            rateMutui = rate.Where(x => x.Key >= d.scenario.annoBase && x.Key <= d.scenario.annoFine && x.Value > 0).ToDictionary() };
    }

    /// <summary>Basi per voce e da dove viene il bilancio dell'anno prima del prospetto (contabilità, valori inseriti o nessuno).</summary>
    static async Task<(List<BaseVoce> basi, int anno, string fonte)> BasiAsync(Db db, DatiProspetto d)
    {
        var anno = d.scenario.annoBase - 1;
        var stato = await BilancioPartenza.LeggiAsync(db, anno);
        IReadOnlyDictionary<string, decimal?>? bil = null; var fonte = "nessuno";
        if (stato.fonte == "contabilita" && await ContabilitaAsync(db, anno) is { } c)
        { bil = BilancioPartenza.DaContabilita(c.voci, c.risultato).ToDictionary(x => x.Key, x => (decimal?)x.Value); fonte = "contabilita"; }
        else if (stato.valori.Values.Any(v => v is not null)) { bil = stato.valori; fonte = "manuale"; }
        var col = BasiCassa.Effettivi(d.voci, await BasiCassa.LeggiAsync(db));
        return (BasiCassa.Calcola(d.voci, col, bil), anno, fonte);
    }

    public const string FonteManuale = "valori inseriti a mano nel cruscotto, in attesa del bilancio definitivo della contabilità";

    internal static async Task<(Dictionary<string, decimal> voci, decimal risultato)?> ContabilitaAsync(Db db, int anno)
    {
        var (voci, risultato, _) = await Berp.BerpContabilita.VociCeeAsync(db, anno);
        return voci.Where(v => v.Key == "CE.A.1" || v.Key.StartsWith("CE.A.1.")).Sum(v => v.Value) != 0 ? (voci, risultato) : null;
    }

    /// <summary>
    /// Bilancio di partenza: l'anno chiesto dalla contabilità; altrimenti l'anno prima del prospetto, dalla contabilità se la fonte scelta è
    /// "contabilita" e l'esercizio ha ricavi, oppure dai valori inseriti a mano; se mancano, l'ultimo esercizio precedente con ricavi in contabilità.
    /// </summary>
    static async Task<BilancioBase?> BilancioAsync(Db db, int? anno, int annoInizio)
    {
        if (anno is { } x) return await ContabilitaAsync(db, x) is { } c ? new BilancioBase(x, c.voci, c.risultato) : null;
        var annoP = annoInizio - 1;
        var stato = await BilancioPartenza.LeggiAsync(db, annoP);
        if (stato.fonte == "contabilita" && await ContabilitaAsync(db, annoP) is { } cp) return new BilancioBase(annoP, cp.voci, cp.risultato);
        if (stato.valori.Values.Any(v => v is not null)) return BilancioPartenza.Voci(annoP, stato.valori, FonteManuale);
        var limite = Math.Min(annoP - 1, DateTime.Today.Year - 1);
        foreach (var a in Enumerable.Range(limite - 5, 6).Reverse())
            if (await ContabilitaAsync(db, a) is { } c) return new BilancioBase(a, c.voci, c.risultato);
        return null;
    }
}
