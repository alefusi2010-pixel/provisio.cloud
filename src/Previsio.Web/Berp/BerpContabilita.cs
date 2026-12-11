using System.Text.Json;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Web.Berp;

/// <summary>Prima nota, mastrini, libro giornale, bilancio di verifica e CEE, chiusura, cruscotto.</summary>
public static class BerpContabilita
{
    const string TestataSql = @"SELECT m.id, m.anno, m.numeroRegistrazione, m.dataRegistrazione, m.causaleCodice, m.descrizione,
        COALESCE(m.ragioneSociale, a.ragioneSociale) AS ragioneSociale, m.anagraficaId, m.numeroDocumento, m.dataDocumento, m.protocollo, m.totale, m.origine
        FROM berp.Movimenti m LEFT JOIN berp.Anagrafiche a ON a.id = m.anagraficaId";

    /// <summary>Le registrazioni di chiusura (causali di tipo CH) non entrano nei saldi dell'esercizio.</summary>
    const string EscludiChiusure = "m.causaleCodice NOT IN (SELECT codice FROM berp.Causali WHERE tipo = 'CH')";

    public static void Mappa(RouteGroupBuilder api, RouteGroupBuilder scrivi)
    {
        api.MapGet("/movimenti", async (string? da, string? a, int? causaleId, int? contoId, string? origine, string? testo, Db db) =>
        {
            var righe = await B.Righe(db, TestataSql + @"
                WHERE (@da IS NULL OR m.dataRegistrazione >= @da) AND (@a IS NULL OR m.dataRegistrazione <= @a)
                  AND (@causaleId IS NULL OR m.causaleCodice = (SELECT codice FROM berp.Causali WHERE id = @causaleId))
                  AND (@origine IS NULL OR m.origine = @origine)
                  AND (@contoId IS NULL OR EXISTS (SELECT 1 FROM berp.MovimentiRighe r WHERE r.movimentoId = m.id AND r.conto = (SELECT codice FROM berp.Conti WHERE id = @contoId)))
                  AND (@testo IS NULL OR m.descrizione LIKE '%' + @testo + '%')
                ORDER BY m.dataRegistrazione DESC, m.id DESC",
                new { da = Vuoto(da), a = Vuoto(a), causaleId, contoId, origine = Vuoto(origine), testo = Vuoto(testo) });
            return Results.Json(new { righe, totale = righe.Count });
        });

        api.MapGet("/movimenti/{id:int}", async (int id, Db db) =>
        {
            var t = await B.Riga(db, TestataSql.Replace("SELECT m.id", "SELECT m.registroIVAId, m.dataCompetenzaIVA, (SELECT id FROM berp.Causali WHERE codice = m.causaleCodice) AS causaleId, m.id") + " WHERE m.id = @id", new { id });
            if (t is null) return Results.NotFound();
            t["righe"] = await B.Righe(db, @"SELECT r.riga, c.id AS contoId, r.anagraficaId, r.dare, r.avere, r.descrizione
                FROM berp.MovimentiRighe r LEFT JOIN berp.Conti c ON c.codice = r.conto WHERE r.movimentoId = @id ORDER BY r.riga", new { id });
            t["iva"] = await B.Righe(db, @"SELECT ci.id AS codiceIVAId, i.tipoRegistro, i.imponibile, i.imposta, i.impostaIndetraibile
                FROM berp.MovimentiIva i LEFT JOIN berp.CodiciIva ci ON ci.codice = COALESCE(i.codiceIva, CASE WHEN i.split = 1 THEN '22SP' ELSE '22' END)
                WHERE i.movimentoId = @id ORDER BY i.riga", new { id });
            return Results.Json(t);
        });

        scrivi.MapPost("/movimenti", (JsonElement m, HttpContext ctx, Db db) => B.Prova(async () =>
            Results.Json(new { id = await RegistraAsync(db, m, Accesso.Utente(ctx)) })));

        api.MapGet("/mastrino", async (int contoId, int? anno, string? da, string? a, Db db) =>
        {
            da = Vuoto(da) ?? (anno is { } y ? $"{y}-01-01" : null);
            a = Vuoto(a) ?? (anno is { } y2 ? $"{y2}-12-31" : null);
            var righe = await B.Righe(db, @"DECLARE @cod VARCHAR(30) = (SELECT codice FROM berp.Conti WHERE id = @contoId);
                SELECT m.id AS movimentoId, m.numeroRegistrazione, m.dataRegistrazione, m.causaleCodice,
                    m.descrizione + COALESCE(N' – ' + NULLIF(r.descrizione, N''), N'') AS descrizione, m.numeroDocumento,
                    COALESCE(an.ragioneSociale, m.ragioneSociale) AS ragioneSociale, r.dare, r.avere
                FROM berp.MovimentiRighe r JOIN berp.Movimenti m ON m.id = r.movimentoId
                LEFT JOIN berp.Anagrafiche an ON an.id = COALESCE(r.anagraficaId, m.anagraficaId)
                WHERE (r.conto = @cod OR r.conto LIKE @cod + '.%')
                  AND (@da IS NULL OR m.dataRegistrazione >= @da) AND (@a IS NULL OR m.dataRegistrazione <= @a)
                ORDER BY m.dataRegistrazione, m.id, r.riga", new { contoId, da, a });
            decimal prog = 0, td = 0, ta = 0;
            foreach (var r in righe)
            {
                var d = (decimal)r["dare"]!; var av = (decimal)r["avere"]!;
                td += d; ta += av; prog = B.R2(prog + d - av); r["progressivo"] = prog;
            }
            return Results.Json(new { saldoIniziale = 0, righe, totaleDare = td, totaleAvere = ta, saldoFinale = prog });
        });

        api.MapGet("/giornale", async (string? da, string? a, Db db) => Results.Json(await B.Righe(db, @"
            SELECT m.id, m.numeroRegistrazione, m.dataRegistrazione, NULL AS giornaleRiga, m.causaleCodice AS causale, m.numeroDocumento,
                r.riga, r.conto, c.descrizione AS descrizioneConto, an.ragioneSociale, m.descrizione, r.dare, r.avere
            FROM berp.Movimenti m JOIN berp.MovimentiRighe r ON r.movimentoId = m.id
            LEFT JOIN berp.Conti c ON c.codice = r.conto LEFT JOIN berp.Anagrafiche an ON an.id = r.anagraficaId
            WHERE (@da IS NULL OR m.dataRegistrazione >= @da) AND (@a IS NULL OR m.dataRegistrazione <= @a)
            ORDER BY m.dataRegistrazione, m.numeroRegistrazione, r.riga", new { da = Vuoto(da), a = Vuoto(a) })));
        scrivi.MapPost("/giornale/definitivo", () => B.Errore("La stampa definitiva del libro giornale non è ancora attiva su Previsio."));

        api.MapGet("/bilancio/verifica", async (int? anno, string? finoA, int? livello, Db db) => Results.Json(await VerificaAsync(db, anno ?? B.AnnoCorrente, Vuoto(finoA), livello ?? 3)));
        api.MapGet("/bilancio/cee", async (int? anno, string? finoA, Db db) => Results.Json(await CeeAsync(db, anno ?? B.AnnoCorrente, Vuoto(finoA))));
        api.MapGet("/dashboard", async (int? anno, Db db) => Results.Json(await CruscottoAsync(db, anno ?? B.AnnoCorrente)));
        scrivi.MapPost("/chiusura", async (int? anno, Db db) =>
        {
            // solo simulazione: mostra le scritture di chiusura senza registrarle
            var a = anno ?? B.AnnoCorrente;
            var saldi = await SaldiAsync(db, a);
            var ce = saldi.Where(s => s.sezione is "C" or "R").ToList();
            var sp = saldi.Where(s => s.sezione is not ("C" or "R")).ToList();
            var utile = B.R2(-ce.Sum(s => s.saldo));
            return Results.Json(new
            {
                utile, simulazione = true,
                movimenti = new object[]
                {
                    new { descrizione = $"Epilogo costi e ricavi esercizio {a}", dataRegistrazione = $"{a}-12-31", righe = ce.Count + 1, totale = B.R2(ce.Sum(s => Math.Abs(s.saldo))) },
                    new { descrizione = utile >= 0 ? $"Rilevazione utile d'esercizio {a}" : $"Rilevazione perdita d'esercizio {a}", dataRegistrazione = $"{a}-12-31", righe = 2, totale = Math.Abs(utile) },
                    new { descrizione = $"Chiusura conti patrimoniali esercizio {a}", dataRegistrazione = $"{a}-12-31", righe = sp.Count + 1, totale = B.R2(sp.Sum(s => Math.Max(s.saldo, 0))) },
                    new { descrizione = $"Riapertura conti patrimoniali esercizio {a + 1}", dataRegistrazione = $"{a + 1}-01-01", righe = sp.Count + 1, totale = B.R2(sp.Sum(s => Math.Max(s.saldo, 0))) },
                }
            });
        });
    }

    static string? Vuoto(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Una data AAAA-MM-GG come DateTime per SQL, null se vuota o non valida.</summary>
    static DateTime? Data(string? s) =>
        DateTime.TryParseExact(s?.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Registra una scrittura in partita doppia: controlla la quadratura e numera nell'anno.</summary>
    public static async Task<int> RegistraAsync(Db db, JsonElement m, string utente)
    {
        var data = B.S(m, "dataRegistrazione") ?? throw new ErroreBerp("Indicare la data di registrazione.");
        if (!DateTime.TryParse(data, out var dr)) throw new ErroreBerp("Data di registrazione non valida.");
        var righe = m.TryGetProperty("righe", out var rr) && rr.ValueKind == JsonValueKind.Array ? rr.EnumerateArray().ToList() : [];
        righe = righe.Where(r => B.I(r, "contoId") is not null && (B.D(r, "dare") != 0 || B.D(r, "avere") != 0)).ToList();
        if (righe.Count < 2) throw new ErroreBerp("Servono almeno due righe con conto e importo.");
        var dare = B.R2(righe.Sum(r => B.D(r, "dare"))); var avere = B.R2(righe.Sum(r => B.D(r, "avere")));
        if (dare != avere) throw new ErroreBerp($"La registrazione non quadra: dare {dare:N2}, avere {avere:N2}.");

        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        var stato = await c.ExecuteScalarAsync<string?>("SELECT stato FROM berp.Esercizi WHERE anno = @a", new { a = dr.Year }, tx);
        if (stato == "C") throw new ErroreBerp($"L'esercizio {dr.Year} è chiuso.");
        var causale = await c.QueryFirstOrDefaultAsync<(string codice, string descrizione)>("SELECT codice, descrizione FROM berp.Causali WHERE id = @id", new { id = B.I(m, "causaleId") }, tx);
        if (causale.codice is null) throw new ErroreBerp("Indicare la causale.");
        var conti = (await c.QueryAsync<(int id, string codice, bool movimentabile, bool attivo)>("SELECT id, codice, movimentabile, attivo FROM berp.Conti", transaction: tx)).ToDictionary(x => x.id);
        // dall'esercizio del piano dei conti nuovo un conto del piano precedente diventa il suo conto nuovo (berp.RaccordoConti)
        var traduzioni = await Previsio.Core.Berp.PianoConti.TraduzioniAsync(c, tx, dr.Year);
        int ContoId(JsonElement r) { var id = B.I(r, "contoId")!.Value; return traduzioni.TryGetValue(id, out var n) ? n : id; }
        foreach (var r in righe)
        {
            if (!conti.TryGetValue(ContoId(r), out var k)) throw new ErroreBerp("Conto inesistente.");
            if (!k.movimentabile || !k.attivo) throw new ErroreBerp($"Il conto {k.codice} non è movimentabile.");
        }
        var id = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(id), 0) + 1 FROM berp.Movimenti WITH (UPDLOCK, HOLDLOCK)", transaction: tx);
        var numero = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(numeroRegistrazione), 0) + 1 FROM berp.Movimenti WHERE anno = @a", new { a = dr.Year }, tx);
        await c.ExecuteAsync(@"INSERT INTO berp.Movimenti (id, anno, numeroRegistrazione, dataRegistrazione, causaleCodice, descrizione, anagraficaId,
                numeroDocumento, dataDocumento, registroIVAId, dataCompetenzaIVA, totale, origine, creatoDa)
            VALUES (@id, @anno, @numero, @data, @causale, @descr, @ana, @ndoc, @ddoc, @reg, @dciva, @tot, @origine, @utente)",
            new
            {
                id, anno = dr.Year, numero, data = dr.Date, causale = causale.codice,
                descr = B.S(m, "descrizione") is { Length: > 0 } d ? d : causale.descrizione,
                ana = B.I(m, "anagraficaId"), ndoc = B.S(m, "numeroDocumento"), ddoc = B.S(m, "dataDocumento"),
                reg = B.I(m, "registroIVAId"), dciva = B.S(m, "dataCompetenzaIVA") ?? data, tot = dare,
                origine = B.S(m, "origine") ?? "MAN", utente
            }, tx);
        var n = 0;
        foreach (var r in righe)
            await c.ExecuteAsync("INSERT INTO berp.MovimentiRighe (movimentoId, riga, conto, anagraficaId, dare, avere, descrizione) VALUES (@id, @n, @conto, @ana, @dare, @avere, @descr)",
                new { id, n = ++n, conto = conti[ContoId(r)].codice, ana = B.I(r, "anagraficaId"), dare = B.R2(B.D(r, "dare")), avere = B.R2(B.D(r, "avere")), descr = B.S(r, "descrizione") }, tx);
        if (m.TryGetProperty("iva", out var iva) && iva.ValueKind == JsonValueKind.Array)
        {
            var reg = await c.QueryFirstOrDefaultAsync<(string codice, string tipo)>("SELECT codice, tipo FROM berp.RegistriIva WHERE id = @id", new { id = B.I(m, "registroIVAId") }, tx);
            var k = 0;
            foreach (var i in iva.EnumerateArray())
            {
                var codice = await c.ExecuteScalarAsync<string?>("SELECT codice FROM berp.CodiciIva WHERE id = @id", new { id = B.I(i, "codiceIVAId") }, tx);
                await c.ExecuteAsync(@"INSERT INTO berp.MovimentiIva (movimentoId, riga, registro, tipoRegistro, codiceIva, imponibile, imposta, impostaIndetraibile)
                    VALUES (@id, @k, @reg, @tipo, @codice, @imp, @iva, @ind)",
                    new { id, k = ++k, reg = reg.codice, tipo = B.S(i, "tipoRegistro") ?? reg.tipo, codice, imp = B.D(i, "imponibile"), iva = B.D(i, "imposta"), ind = B.D(i, "impostaIndetraibile") }, tx);
            }
        }
        tx.Commit();
        await Accesso.Registro(db, utente, "registrazione", $"{id} {causale.codice} {dare:N2}");
        return id;
    }

    public sealed record Saldo(string codice, string? sezione, string? cee, string? ceeOpposto, decimal dare, decimal avere)
    {
        public decimal saldo => dare - avere;
    }

    /// <summary>Saldi dei conti movimentati nell'anno (fino alla data finoA, se c'è), senza le scritture di chiusura.</summary>
    public static async Task<List<Saldo>> SaldiAsync(Db db, int anno, string? finoA = null)
    {
        using var c = await db.ApriAsync();
        return (await c.QueryAsync<Saldo>($@"SELECT r.conto AS codice, k.sezione, k.cee, k.ceeOpposto, SUM(r.dare) AS dare, SUM(r.avere) AS avere
            FROM berp.MovimentiRighe r JOIN berp.Movimenti m ON m.id = r.movimentoId LEFT JOIN berp.Conti k ON k.codice = r.conto
            WHERE m.anno = @anno AND (@finoA IS NULL OR m.dataRegistrazione <= @finoA) AND {EscludiChiusure}
            GROUP BY r.conto, k.sezione, k.cee, k.ceeOpposto", new { anno, finoA = Data(finoA) }, commandTimeout: 120)).ToList();
    }

    static async Task<object> VerificaAsync(Db db, int anno, string? finoA, int livello)
    {
        var saldi = await SaldiAsync(db, anno, finoA);
        using var c = await db.ApriAsync();
        var conti = (await c.QueryAsync<(int id, string codice, string descrizione, string? sezione)>("SELECT id, codice, descrizione, sezione FROM berp.Conti")).ToDictionary(x => x.codice);
        var mappa = new Dictionary<string, (int livello, decimal dare, decimal avere)>();
        foreach (var s in saldi.Where(s => Math.Abs(s.dare) >= 0.005m || Math.Abs(s.avere) >= 0.005m))
        {
            var parti = s.codice.Split('.');
            for (var l = 1; l <= Math.Min(3, parti.Length); l++)
            {
                var k = string.Join('.', parti.Take(l));
                var v = mappa.GetValueOrDefault(k, (livello: l, dare: 0m, avere: 0m));
                mappa[k] = (l, v.dare + s.dare, v.avere + s.avere);
            }
        }
        return mappa.Where(x => x.Value.livello <= livello).OrderBy(x => x.Key, StringComparer.Ordinal).Select(x =>
        {
            conti.TryGetValue(x.Key, out var k);
            var d = B.R2(x.Value.dare); var a = B.R2(x.Value.avere);
            return new { contoId = k.id, codice = x.Key, descrizione = k.descrizione ?? x.Key, livello = x.Value.livello, sezione = k.sezione, dare = d, avere = a, saldoDare = d > a ? d - a : 0, saldoAvere = a > d ? a - d : 0 };
        }).ToList();
    }

    /// <summary>
    /// Importi per voce dello schema CEE dai saldi dell'anno: attivo e passivo positivi dalla loro parte, nel conto economico
    /// ricavi positivi e costi negativi; il risultato dell'esercizio è già in SPP.A.IX. Lo usano il bilancio CEE e il business plan.
    /// </summary>
    public static async Task<(Dictionary<string, decimal> voci, decimal risultato, List<string> nonRaccordati)> VociCeeAsync(Db db, int anno, string? finoA = null)
    {
        var saldi = await SaldiAsync(db, anno, finoA);
        var voci = new Dictionary<string, decimal>();
        decimal risultato = 0;
        var nonRaccordati = new List<string>();
        foreach (var s in saldi)
        {
            var c = s.saldo;
            if (s.sezione is "C" or "R") risultato -= c;
            var voce = s.sezione switch
            {
                "A" => c >= 0 ? s.cee : s.ceeOpposto ?? s.cee,
                "P" => c <= 0 ? s.cee : s.ceeOpposto ?? s.cee,
                _ => s.cee,
            };
            if (voce is null) { if (Math.Abs(c) >= 0.01m) nonRaccordati.Add(s.codice); continue; }
            voci[voce] = voci.GetValueOrDefault(voce) + (voce.StartsWith("SPA") ? c : -c);
        }
        voci["SPP.A.IX"] = voci.GetValueOrDefault("SPP.A.IX") + risultato;
        return (voci, risultato, nonRaccordati);
    }

    static async Task<object> CeeAsync(Db db, int anno, string? finoA)
    {
        var (voci, risultato, nonRaccordati) = await VociCeeAsync(db, anno, finoA);
        var schema = await B.Righe(db, "SELECT codice, prospetto, livello, descrizione FROM berp.SchemaCee ORDER BY prospetto, ordine");
        var righe = schema.Select(d =>
        {
            var cod = (string)d["codice"]!;
            var imp = B.R2(voci.Where(v => v.Key == cod || v.Key.StartsWith(cod + ".")).Sum(v => v.Value));
            return new { codice = cod, prospetto = (string)d["prospetto"]!, livello = Convert.ToInt32(d["livello"]), descrizione = d["descrizione"], importo = imp, importoPrecedente = 0m };
        }).Where(d => d.importo != 0).ToList();
        var attivo = righe.Where(d => d.prospetto == "SPA").ToList();
        var passivo = righe.Where(d => d.prospetto == "SPP").ToList();
        var ta = attivo.Where(d => d.livello == 1).Sum(d => d.importo);
        var tp = passivo.Where(d => d.livello == 1).Sum(d => d.importo);
        return new
        {
            attivo, passivo, contoEconomico = righe.Where(d => d.prospetto == "CE"),
            totaleAttivo = ta, totalePassivo = tp, risultato = B.R2(risultato), differenzaQuadratura = B.R2(ta - tp),
            contiNonRaccordati = nonRaccordati, ultimaRegistrazione = (string?)null, ammortamentiStimati = (object?)null
        };
    }

    static async Task<object> CruscottoAsync(Db db, int anno)
    {
        using var c = await db.ApriAsync();
        var oggi = DateTime.Today;
        var liquidita = (await c.QueryAsync<(string banca, decimal saldo)>(@"SELECT b.descrizione, SUM(r.dare - r.avere)
            FROM berp.Banche b JOIN berp.Conti k ON k.id = b.contoId JOIN berp.MovimentiRighe r ON r.conto = k.codice
            JOIN berp.Movimenti m ON m.id = r.movimentoId WHERE m.anno = @anno AND " + EscludiChiusure + @"
            GROUP BY b.descrizione", new { anno })).Where(x => Math.Abs(x.saldo) >= 1).OrderByDescending(x => x.saldo)
            .Select(x => new { x.banca, saldo = B.R2(x.saldo) }).ToList();
        var cred = await c.QueryFirstAsync<(decimal totale, decimal scaduto, int clienti)>(@"SELECT COALESCE(SUM(residuo),0),
            COALESCE(SUM(CASE WHEN dataScadenza < @oggi THEN residuo END),0), COUNT(DISTINCT CASE WHEN dataScadenza < @oggi THEN COALESCE(CAST(anagraficaId AS NVARCHAR(20)), ragioneSociale) END)
            FROM berp.Scadenze WHERE tipo = 'C' AND stato <> 'S'", new { oggi });
        var deb = await c.QueryFirstAsync<(decimal totale, decimal prossimi30, decimal scaduto, int n)>(@"SELECT COALESCE(SUM(residuo),0),
            COALESCE(SUM(CASE WHEN dataScadenza >= @oggi AND dataScadenza <= DATEADD(DAY, 30, @oggi) THEN residuo END),0),
            COALESCE(SUM(CASE WHEN dataScadenza < @oggi THEN residuo END),0), COUNT(*)
            FROM berp.Scadenze WHERE tipo = 'F' AND stato <> 'S'", new { oggi });
        var mesi = (await c.QueryAsync<(int mese, decimal ricavi, decimal costi)>(@"
            SELECT mese, SUM(ricavi), SUM(costi) FROM (
              SELECT MONTH(data) AS mese, SUM(CASE WHEN tipoDocumento = 'TD04' THEN -imponibile ELSE imponibile END) AS ricavi, 0 AS costi
                FROM berp.FattureAttive WHERE anno = @anno AND riepilogo = 0 GROUP BY MONTH(data)
              UNION ALL
              SELECT MONTH(data), 0, SUM(CASE WHEN tipoDocumento = 'TD04' THEN -imponibile ELSE imponibile END)
                FROM berp.FatturePassive WHERE YEAR(data) = @anno GROUP BY MONTH(data)) x GROUP BY mese", new { anno }, commandTimeout: 120)).ToDictionary(x => x.mese);
        var fattClienti = await c.ExecuteScalarAsync<decimal>("SELECT COALESCE(SUM(CASE WHEN tipoDocumento = 'TD04' THEN -totale ELSE totale END),0) FROM berp.FattureAttive WHERE anno = @anno AND riepilogo = 0", new { anno }, commandTimeout: 120);
        var fattForn = await c.QueryFirstAsync<(decimal totale, int n)>("SELECT COALESCE(SUM(CASE WHEN tipoDocumento = 'TD04' THEN -totale ELSE totale END),0), COUNT(*) FROM berp.FatturePassive WHERE YEAR(data) = @anno", new { anno });
        var att = await c.QueryFirstAsync<(int passive, int bozze, int daInviare, int scartate, int estratto)>(@"SELECT
            (SELECT COUNT(*) FROM berp.FatturePassive WHERE stato = 'D'),
            (SELECT COUNT(*) FROM berp.FattureAttive WHERE stato = 'BOZZA'),
            (SELECT COUNT(*) FROM berp.FattureAttive WHERE stato = 'EMESSA'),
            (SELECT COUNT(*) FROM berp.FattureAttive WHERE stato IN ('SCARTATA','RIFIUTATA')),
            (SELECT COUNT(*) FROM berp.Estratto WHERE stato = 'N')");
        var f24 = await B.Righe(db, "SELECT id, dataScadenza, descrizione, totale FROM berp.F24 WHERE stato <> 'P' ORDER BY dataScadenza");
        var saldi = await SaldiAsync(db, anno);
        var risultato = B.R2(-saldi.Where(s => s.sezione is "C" or "R").Sum(s => s.saldo));
        var banche = B.R2(liquidita.Sum(l => l.saldo));
        static string E(decimal v) => v.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("it-IT"));
        return new
        {
            liquidita,
            crediti = new { totale = B.R2(cred.totale), scaduto = B.R2(cred.scaduto), clientiConScaduto = cred.clienti },
            debiti = new { totale = B.R2(deb.totale), prossimi30 = B.R2(deb.prossimi30), scaduto = B.R2(deb.scaduto) },
            kpi = new object[]
            {
                new { titolo = $"Banche (saldo contabile {anno})", valore = banche, nota = $"{liquidita.Count} conti movimentati", tipo = banche >= 0 ? "ok" : "warn" },
                new { titolo = $"Fatture clienti {anno}", valore = B.R2(fattClienti), nota = $"crediti aperti € {E(cred.totale)} · scaduto € {E(cred.scaduto)}" },
                new { titolo = "Debiti verso fornitori", valore = B.R2(deb.totale), nota = $"{deb.n} rate aperte · scaduto € {E(deb.scaduto)} · prossimi 30 giorni € {E(deb.prossimi30)}", tipo = "warn" },
                new { titolo = $"Fatture fornitori {anno}", valore = B.R2(fattForn.totale), nota = $"{fattForn.n} documenti" },
                new { titolo = $"Risultato contabile {anno}", valore = risultato, nota = "ricavi meno costi registrati in prima nota", tipo = risultato >= 0 ? "ok" : "err" },
            },
            grafico = new { titolo = "Ricavi e costi per mese (imponibile da fatture)", serie = new[] { "Ricavi (fatture clienti)", "Costi (fatture fornitori)" } },
            andamento = Enumerable.Range(1, 12).Select(m => new { mese = m, ricavi = B.R2(mesi.GetValueOrDefault(m).ricavi), costi = B.R2(mesi.GetValueOrDefault(m).costi) }),
            attivita = new { passiveDaRegistrare = att.passive, fattureBozza = att.bozze, fattureDaInviare = att.daInviare, scartate = att.scartate, estrattoDaRiconciliare = att.estratto },
            f24InScadenza = f24,
        };
    }
}
