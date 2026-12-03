using System.Globalization;
using System.Text;
using System.Text.Json;
using Dapper;
using Previsio.Core.Berp;
using Previsio.Core.Data;

namespace Previsio.Web.Berp;

/// <summary>Anagrafiche, fatture attive e passive, scadenzario, solleciti, flussi di pagamento.</summary>
public static class BerpDocumenti
{
    static string? V(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    static readonly CultureInfo It = CultureInfo.GetCultureInfo("it-IT");

    public static void Mappa(RouteGroupBuilder api, RouteGroupBuilder scrivi)
    {
        // ---------- anagrafiche ----------
        api.MapGet("/anagrafiche", async (string? tipo, string? testo, Db db) => Results.Json(await B.Righe(db, @"
            SELECT TOP (5000) * FROM berp.Anagrafiche
            WHERE (@tipo IS NULL OR tipo = @tipo OR tipo = 'E')
              AND (@testo IS NULL OR ragioneSociale LIKE '%' + @testo + '%' OR partitaIVA LIKE @testo + '%' OR codiceFiscale LIKE @testo + '%'
                   OR email LIKE '%' + @testo + '%' OR extKey = @testo OR comune LIKE @testo + '%')
            ORDER BY ragioneSociale", new { tipo = V(tipo), testo = V(testo) })));
        scrivi.MapPost("/anagrafiche", (JsonElement a, Db db) => ControllaAnagrafica(a) ?? BerpTabelle.SalvaGenerico(db, "berp.Anagrafiche", a, null));
        scrivi.MapPut("/anagrafiche/{id:int}", (int id, JsonElement a, Db db) => ControllaAnagrafica(a) ?? BerpTabelle.SalvaGenerico(db, "berp.Anagrafiche", a, id));

        // ---------- fatture attive ----------
        api.MapGet("/fatture-attive", async (int? anno, string? stato, string? testo, Db db) => Results.Json(await B.Righe(db, @"
            SELECT id, registroIVAId, anno, numero, numeroCompleto, data, tipoDocumento, anagraficaId, ragioneSociale, imponibile, imposta,
                importoBollo, totale, stato, origine, divisa, modalita, scadenza, incasso, incassoNota, movimentoId, statoContabile, nomeFileXML
            FROM berp.FattureAttive
            WHERE riepilogo = 0 AND (@anno IS NULL OR anno = @anno) AND (@stato IS NULL OR stato = @stato)
              AND (@testo IS NULL OR numeroCompleto LIKE '%' + @testo + '%' OR ragioneSociale LIKE '%' + @testo + '%')
            ORDER BY data DESC, id DESC", new { anno, stato = V(stato), testo = V(testo) })));
        api.MapGet("/fatture-attive/{id:int}", async (int id, Db db) =>
        {
            var f = await B.Riga(db, "SELECT * FROM berp.FattureAttive WHERE id = @id", new { id });
            if (f is null) return Results.NotFound();
            var righe = await B.Righe(db, "SELECT * FROM berp.FattureAttiveRighe WHERE fatturaId = @id ORDER BY numeroLinea", new { id });
            if (righe.Count == 0)
            {
                // documenti importati senza righe (fatture del CRM e 2025): una riga di riepilogo con gli importi
                var imp = (decimal)f["imponibile"]!; var iva = (decimal)f["imposta"]!;
                var codice = imp != 0 && Math.Abs(iva / imp - 0.22m) < 0.01m ? "22" : iva == 0 ? "N2.2" : "22";
                var codiceId = await B.Riga(db, "SELECT id FROM berp.CodiciIva WHERE codice = @codice", new { codice });
                righe.Add(new() { ["numeroLinea"] = 1, ["descrizione"] = f["origine"] as string == "CRM" ? $"Servizi di telecomunicazione – cliente CRM {f["extKeyCliente"]}" : $"Riepilogo del documento ({f["nLinee"] ?? 1} righe nell'XML originale)",
                    ["quantita"] = 1, ["unitaMisura"] = "", ["prezzoUnitario"] = imp, ["scontoPerc"] = 0, ["codiceIVAId"] = codiceId?["id"], ["contoRicavoId"] = null });
            }
            f["righe"] = righe;
            return Results.Json(f);
        });
        scrivi.MapPost("/fatture-attive", (JsonElement f, Db db) => B.Prova(async () => Results.Json(new { id = await SalvaFatturaAsync(db, f, null) })));
        scrivi.MapPut("/fatture-attive/{id:int}", (int id, JsonElement f, Db db) => B.Prova(async () => Results.Json(new { id = await SalvaFatturaAsync(db, f, id) })));
        scrivi.MapPost("/fatture-attive/{id:int}/emetti", (int id, HttpContext ctx, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var f = await c.QueryFirstOrDefaultAsync<(string stato, int? registroIVAId, DateTime data)>("SELECT stato, registroIVAId, data FROM berp.FattureAttive WITH (UPDLOCK) WHERE id = @id", new { id }, tx);
            if (f.stato is null) throw new ErroreBerp("Fattura inesistente.");
            if (f.stato != "BOZZA") throw new ErroreBerp("Si possono emettere solo le bozze.");
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.FattureAttiveRighe WHERE fatturaId = @id", new { id }, tx) == 0) throw new ErroreBerp("La fattura non ha righe.");
            var sez = await c.ExecuteScalarAsync<string?>("SELECT sezionale FROM berp.RegistriIva WHERE id = @r", new { r = f.registroIVAId }, tx) ?? "";
            var numero = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(numero), 0) + 1 FROM berp.FattureAttive WITH (UPDLOCK, HOLDLOCK) WHERE registroIVAId = @r AND anno = @a AND stato <> 'BOZZA'",
                new { r = f.registroIVAId, a = f.data.Year }, tx);
            await c.ExecuteAsync("UPDATE berp.FattureAttive SET numero = @n, numeroCompleto = @nc, anno = @a, stato = 'EMESSA' WHERE id = @id",
                new { id, n = numero, nc = $"{numero}{sez}", a = f.data.Year }, tx);
            var movimentoId = await BerpOperazioni.ContabilizzaAttivaAsync(c, tx, id, Accesso.Utente(ctx));
            tx.Commit();
            return Results.Json(new { numero, movimentoId });
        }));
        scrivi.MapPost("/fatture-attive/{id:int}/xml", () => B.Errore("La generazione dell'XML per lo SDI non è ancora attiva su Previsio."));

        // ---------- fatture passive ----------
        api.MapGet("/fatture-passive", async (int? anno, string? stato, Db db) => Results.Json(await B.Righe(db, @"
            SELECT f.id, f.nomeFile, f.fornitoreId, f.partitaIVAFornitore, f.denominazioneFornitore, f.tipoDocumento, f.numero, f.data,
                f.imponibile, f.imposta, f.totale, f.ritenutaImporto, f.stato, f.categoria, f.movimentoId
            FROM berp.FatturePassive f WHERE (@anno IS NULL OR YEAR(f.data) = @anno) AND (@stato IS NULL OR f.stato = @stato)
            ORDER BY f.data DESC, f.id DESC", new { anno, stato = V(stato) })));
        api.MapGet("/fatture-passive/{id:int}", async (int id, Db db) =>
        {
            var f = await B.Riga(db, "SELECT id, nomeFile, fornitoreId, partitaIVAFornitore, denominazioneFornitore, tipoDocumento, numero, data, imponibile, imposta, totale, ritenutaImporto, stato, categoria, movimentoId, scadenzeDoc FROM berp.FatturePassive WHERE id = @id", new { id }, "scadenzeDoc");
            if (f is null) return Results.NotFound();
            f["riepiloghi"] = await B.Righe(db, @"SELECT r.id, r.aliquota, r.natura, r.imponibile, r.imposta, r.codice, r.conto, ci.id AS codiceIVAId, k.id AS contoCostoId
                FROM berp.FatturePassiveRiepiloghi r LEFT JOIN berp.CodiciIva ci ON ci.codice = r.codice LEFT JOIN berp.Conti k ON k.codice = r.conto
                WHERE r.fatturaId = @id ORDER BY r.id", new { id });
            f["dettaglio"] = await BerpDettaglioFatture.DettaglioDiPassivaAsync(db, id);   // righe dalla pagina «Dettaglio fatture passive»
            return Results.Json(f);
        });
        scrivi.MapPost("/fatture-passive/importa", () => B.Errore("L'import dei file XML dello SDI non è ancora attivo su Previsio: le fatture fornitori 2026 sono già caricate."));
        scrivi.MapPut("/fatture-passive/{id:int}/assegna", (int id, JsonElement a, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            await c.ExecuteAsync("UPDATE berp.FatturePassive SET fornitoreId = @f WHERE id = @id", new { id, f = B.I(a, "fornitoreId") }, tx);
            if (a.TryGetProperty("righe", out var righe) && righe.ValueKind == JsonValueKind.Array)
                foreach (var r in righe.EnumerateArray())
                    await c.ExecuteAsync(@"UPDATE berp.FatturePassiveRiepiloghi SET
                        codice = COALESCE((SELECT codice FROM berp.CodiciIva WHERE id = @iva), codice),
                        conto = COALESCE((SELECT codice FROM berp.Conti WHERE id = @conto), conto)
                        WHERE id = @rid AND fatturaId = @id", new { id, rid = B.I(r, "riepilogoId"), iva = B.I(r, "codiceIVAId"), conto = B.I(r, "contoCostoId") }, tx);
            tx.Commit();
            return Results.Json(new { });
        }));

        // ---------- scadenzario e solleciti ----------
        api.MapGet("/scadenze", async (string? tipo, bool? includiSaldate, bool? soloScadute, int? anagraficaId, string? finoA, string? modalita, Db db) =>
            Results.Json(await B.Righe(db, @"SELECT * FROM berp.Scadenze
                WHERE tipo = @tipo AND (@saldate = 1 OR stato <> 'S') AND (@scadute = 0 OR dataScadenza < CAST(GETDATE() AS DATE))
                  AND (@ana IS NULL OR anagraficaId = @ana) AND (@finoA IS NULL OR dataScadenza <= @finoA) AND (@mod IS NULL OR modalitaPagamento = @mod)
                ORDER BY dataScadenza, id",
                new { tipo = V(tipo) ?? "C", saldate = includiSaldate == true, scadute = soloScadute == true, ana = anagraficaId, finoA = V(finoA), mod = V(modalita) })));
        api.MapGet("/solleciti", async (int? giorni, Db db) =>
        {
            var g = giorni ?? 0;
            var sc = await B.Righe(db, @"SELECT s.*, a.pec FROM berp.Scadenze s LEFT JOIN berp.Anagrafiche a ON a.id = s.anagraficaId
                WHERE s.tipo = 'C' AND s.stato <> 'S' AND s.residuo > 0 AND DATEDIFF(DAY, s.dataScadenza, GETDATE()) >= @g ORDER BY s.dataScadenza", new { g });
            var oggi = DateTime.Today;
            return Results.Json(sc.GroupBy(s => s["anagraficaId"] is int i && i != 0 ? i.ToString() : (string?)s["ragioneSociale"] ?? "")
                .Select(gr =>
                {
                    var l = gr.ToList();
                    return new
                    {
                        anagraficaId = l[0]["anagraficaId"], ragioneSociale = l[0]["ragioneSociale"], email = l[0]["email"], pec = l[0]["pec"],
                        totaleScaduto = B.R2(l.Sum(s => (decimal)s["residuo"]!)), numeroScadenze = l.Count,
                        maxGiorniRitardo = l.Max(s => (oggi - (DateTime)s["dataScadenza"]!).Days),
                        livelloSollecito = l.Max(s => Convert.ToInt32(s["livelloSollecito"])), scadenze = l,
                    };
                }).OrderByDescending(x => x.totaleScaduto));
        });
        scrivi.MapPost("/solleciti/{anagraficaId:int}", (int anagraficaId, Db db) => B.Prova(async () =>
        {
            var sc = await B.Righe(db, "SELECT * FROM berp.Scadenze WHERE tipo = 'C' AND stato <> 'S' AND residuo > 0 AND anagraficaId = @anagraficaId AND dataScadenza < CAST(GETDATE() AS DATE) ORDER BY dataScadenza", new { anagraficaId });
            if (sc.Count == 0) throw new ErroreBerp("Nessuna partita scaduta per questo cliente.");
            var param = await ParametriAsync(db);
            var livello = Math.Min(3, sc.Max(s => Convert.ToInt32(s["livelloSollecito"])) + 1);
            var t = new StringBuilder();
            t.AppendLine($"Spett.le {sc[0]["ragioneSociale"]},").AppendLine();
            t.AppendLine(livello switch
            {
                1 => "da un controllo della nostra contabilità risultano ancora da saldare i seguenti documenti:",
                2 => "nonostante il nostro precedente sollecito, risultano ancora insoluti i seguenti documenti:",
                _ => "nonostante i nostri precedenti solleciti, risultano tuttora insoluti i seguenti documenti, per i quali Vi invitiamo a provvedere entro 10 giorni:",
            }).AppendLine();
            foreach (var s in sc)
                t.AppendLine($"  - Doc. {s["numeroDocumento"]} del {(s["dataDocumento"] as DateTime?)?.ToString("dd/MM/yyyy")}, scaduto il {((DateTime)s["dataScadenza"]!):dd/MM/yyyy}: € {((decimal)s["residuo"]!).ToString("N2", It)}");
            t.AppendLine().AppendLine($"Totale: € {sc.Sum(s => (decimal)s["residuo"]!).ToString("N2", It)}").AppendLine();
            t.AppendLine("Se il pagamento è già stato effettuato, Vi preghiamo di considerare nulla la presente.").AppendLine();
            t.AppendLine("Cordiali saluti").Append(param.RagioneSociale);
            using var c = await db.ApriAsync();
            await c.ExecuteAsync("UPDATE berp.Scadenze SET livelloSollecito = @livello WHERE tipo = 'C' AND stato <> 'S' AND anagraficaId = @anagraficaId AND dataScadenza < CAST(GETDATE() AS DATE)", new { livello, anagraficaId });
            return Results.Json(new { testo = t.ToString() });
        }));

        // ---------- pagamenti ai fornitori ----------
        api.MapGet("/pagamenti/iban", async (string? ids, Db db) =>
        {
            var lista = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x, out var i) ? i : 0).Where(i => i > 0).Distinct().ToArray();
            using var c = await db.ApriAsync();
            var trovati = (await c.QueryAsync<(int id, string? ibanAna, string? ibanForn, string? fonte)>(@"SELECT a.id, a.iban, f.iban, f.fonte
                FROM berp.Anagrafiche a LEFT JOIN berp.IbanFornitori f ON f.anagraficaId = a.id WHERE a.id IN @lista", new { lista })).ToDictionary(x => x.id);
            return Results.Json(lista.Select(id =>
            {
                trovati.TryGetValue(id, out var t);
                var iban = t.ibanForn ?? t.ibanAna;
                return new { anagraficaId = id, iban, fonte = iban is null ? "IBAN non presente: inseriscilo" : t.ibanForn is not null ? t.fonte ?? "anagrafica fornitore" : "anagrafica fornitore" };
            }));
        });
        scrivi.MapPost("/pagamenti/flusso", (JsonElement req, Db db) => B.Prova(() => FlussoAsync(db, req)));

        api.MapGet("/sdd/da-addebitare", () => Results.Json(Array.Empty<object>()));
        api.MapGet("/sdd/distinte", async (int? anno, Db db) => Results.Json(await B.Righe(db, @"
            SELECT id, bancaId, dataOperazione AS dataAddebito, controparte, descrizione, importo AS totale, 'I' AS stato
            FROM berp.Estratto WHERE classe = 'SDD' AND YEAR(dataOperazione) = @a ORDER BY dataOperazione DESC", new { a = anno ?? B.AnnoCorrente })));
    }

    static Task<IResult>? ControllaAnagrafica(JsonElement a)
    {
        if (string.IsNullOrWhiteSpace(B.S(a, "ragioneSociale"))) return Task.FromResult(B.Errore("La ragione sociale è obbligatoria."));
        if (B.S(a, "tipo") is not ("C" or "F" or "E")) return Task.FromResult(B.Errore("Indicare se è un cliente o un fornitore."));
        if (B.S(a, "iban") is { Length: > 0 } iban && !Bonifici.IbanValido(iban)) return Task.FromResult(B.Errore("IBAN non valido."));
        return null;
    }

    public sealed record ParametriAzienda(string RagioneSociale, string? PartitaIVA, string? CodiceFiscale);

    public static async Task<ParametriAzienda> ParametriAsync(Db db)
    {
        using var c = await db.ApriAsync();
        var j = await c.ExecuteScalarAsync<string?>("SELECT dati FROM berp.Parametri WHERE id = 1");
        if (j is null) return new("Active Network S.p.A.", null, null);
        using var d = JsonDocument.Parse(j);
        return new(B.S(d.RootElement, "ragioneSociale") ?? "Active Network S.p.A.", B.S(d.RootElement, "partitaIVA"), B.S(d.RootElement, "codiceFiscale"));
    }

    static async Task<int> SalvaFatturaAsync(Db db, JsonElement f, int? id)
    {
        var data = B.S(f, "data") ?? DateTime.Today.ToString("yyyy-MM-dd");
        if (!DateTime.TryParse(data, out var dt)) throw new ErroreBerp("Data non valida.");
        var righe = f.TryGetProperty("righe", out var rr) && rr.ValueKind == JsonValueKind.Array ? rr.EnumerateArray().ToList() : [];
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        if (id is not null)
        {
            var stato = await c.ExecuteScalarAsync<string?>("SELECT stato FROM berp.FattureAttive WHERE id = @id", new { id }, tx);
            if (stato is null) throw new ErroreBerp("Fattura inesistente.");
            if (stato != "BOZZA") throw new ErroreBerp("Si possono modificare solo le bozze.");
        }
        var aliquote = (await c.QueryAsync<(int id, decimal aliquota, string? tipo)>("SELECT id, aliquota, tipo FROM berp.CodiciIva", transaction: tx)).ToDictionary(x => x.id);
        decimal imponibile = 0, imposta = 0;
        foreach (var r in righe)
        {
            var riga = B.R2(B.D(r, "quantita") * B.D(r, "prezzoUnitario") * (1 - B.D(r, "scontoPerc") / 100));
            imponibile += riga;
            if (B.I(r, "codiceIVAId") is { } ci && aliquote.TryGetValue(ci, out var a)) imposta += B.R2(riga * a.aliquota / 100);
        }
        var ana = await c.QueryFirstOrDefaultAsync<(string? ragioneSociale, string? partitaIVA)>("SELECT ragioneSociale, partitaIVA FROM berp.Anagrafiche WHERE id = @id", new { id = B.I(f, "anagraficaId") }, tx);
        var p = new
        {
            id, registro = B.I(f, "registroIVAId"), anno = dt.Year, data = dt.Date, tipo = B.S(f, "tipoDocumento") ?? "TD01",
            ana = B.I(f, "anagraficaId"), rs = ana.ragioneSociale, piva = ana.partitaIVA,
            imp = B.R2(imponibile), iva = B.R2(imposta), tot = B.R2(imponibile + imposta), cond = B.I(f, "condizionePagamentoId"), note = B.S(f, "note"),
        };
        if (id is null)
        {
            id = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(id), 0) + 1 FROM berp.FattureAttive WITH (UPDLOCK, HOLDLOCK)", transaction: tx);
            await c.ExecuteAsync(@"INSERT INTO berp.FattureAttive (id, registroIVAId, anno, numeroCompleto, data, tipoDocumento, anagraficaId, ragioneSociale, partitaIVA,
                    imponibile, imposta, totale, stato, origine, condizionePagamentoId, note)
                VALUES (@id, @registro, @anno, N'(bozza)', @data, @tipo, @ana, @rs, @piva, @imp, @iva, @tot, 'BOZZA', 'MAN', @cond, @note)", p with { }, tx);
        }
        else
        {
            await c.ExecuteAsync(@"UPDATE berp.FattureAttive SET registroIVAId = @registro, anno = @anno, data = @data, tipoDocumento = @tipo, anagraficaId = @ana,
                ragioneSociale = @rs, partitaIVA = @piva, imponibile = @imp, imposta = @iva, totale = @tot, condizionePagamentoId = @cond, note = @note WHERE id = @id", p, tx);
            await c.ExecuteAsync("DELETE FROM berp.FattureAttiveRighe WHERE fatturaId = @id", new { id }, tx);
        }
        var n = 0;
        foreach (var r in righe)
            await c.ExecuteAsync(@"INSERT INTO berp.FattureAttiveRighe (fatturaId, numeroLinea, descrizione, quantita, unitaMisura, prezzoUnitario, scontoPerc, codiceIVAId, contoRicavoId, competenzaDa, competenzaA)
                VALUES (@id, @n, @descr, @q, @um, @pu, @sc, @iva, @conto, @da, @a)",
                new { id, n = ++n, descr = B.S(r, "descrizione"), q = B.D(r, "quantita"), um = B.S(r, "unitaMisura"), pu = B.D(r, "prezzoUnitario"), sc = B.D(r, "scontoPerc"),
                      iva = B.I(r, "codiceIVAId"), conto = B.I(r, "contoRicavoId"), da = B.S(r, "competenzaDa"), a = B.S(r, "competenzaA") }, tx);
        tx.Commit();
        return id.Value;
    }

    /// <summary>Flusso di bonifici ai fornitori per le scadenze scelte (un bonifico per fornitore e IBAN).</summary>
    static async Task<IResult> FlussoAsync(Db db, JsonElement req)
    {
        using var c = await db.ApriAsync();
        var banca = await c.QueryFirstOrDefaultAsync<Ordinante>("SELECT codice AS Codice, descrizione AS Descrizione, iban AS Iban, bic AS Bic, codiceCUC AS CodiceCUC FROM berp.Banche WHERE id = @id", new { id = B.I(req, "bancaId") });
        if (banca is null) return B.Errore("Scegli la banca ordinante.");
        var formato = B.S(req, "formato") == "SEPA" ? "SEPA" : "CBI";
        var dataEsecuzione = B.S(req, "dataEsecuzione") ?? DateTime.Today.ToString("yyyy-MM-dd");
        var errori = new List<string>();
        var gruppi = new Dictionary<string, (string forn, int? fid, string iban, decimal tot, List<(string?, string?)> fatt)>();
        if (req.TryGetProperty("righe", out var righe) && righe.ValueKind == JsonValueKind.Array)
            foreach (var r in righe.EnumerateArray())
            {
                var s = await c.QueryFirstOrDefaultAsync<(int id, int? anagraficaId, string? ragioneSociale, string? numeroDocumento, DateTime? dataDocumento, decimal residuo)>(
                    "SELECT id, anagraficaId, ragioneSociale, numeroDocumento, dataDocumento, residuo FROM berp.Scadenze WHERE id = @id AND tipo = 'F'", new { id = B.I(r, "scadenzaId") });
                if (s.id == 0) { errori.Add($"Scadenza {B.I(r, "scadenzaId")} inesistente."); continue; }
                var importo = B.R2(r.TryGetProperty("importo", out var im) && im.ValueKind == JsonValueKind.Number ? im.GetDecimal() : s.residuo);
                if (importo <= 0 || importo > s.residuo + 0.005m) { errori.Add($"{s.ragioneSociale} doc. {s.numeroDocumento}: importo oltre il residuo (€ {s.residuo.ToString("N2", It)})."); continue; }
                var iban = Bonifici.NormalizzaIban(B.S(r, "iban") ?? await c.ExecuteScalarAsync<string?>(
                    "SELECT COALESCE((SELECT iban FROM berp.IbanFornitori WHERE anagraficaId = @a), (SELECT iban FROM berp.Anagrafiche WHERE id = @a))", new { a = s.anagraficaId }));
                if (!Bonifici.IbanValido(iban)) { errori.Add($"{s.ragioneSociale}: IBAN mancante o non valido."); continue; }
                var chiave = $"{s.anagraficaId}|{iban}";
                var g = gruppi.GetValueOrDefault(chiave, (forn: s.ragioneSociale ?? "", fid: s.anagraficaId, iban: iban, tot: 0m, fatt: new List<(string?, string?)>()));
                g.tot = B.R2(g.tot + importo);
                g.fatt.Add((s.numeroDocumento, s.dataDocumento?.ToString("yyyy-MM-dd")));
                gruppi[chiave] = g;
            }
        var stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
        var bonifici = gruppi.Values.Select((g, i) => new Bonifico(g.forn, g.iban, g.tot, Bonifici.Causale(g.fatt), $"BERP-{stamp}-{i + 1}")).ToList();
        errori.AddRange(Bonifici.Controlla(bonifici, banca, formato));
        if (errori.Count > 0) return B.Errore(errori.ToArray());
        if (B.Bo(req, "salvaIban") != false)
            foreach (var g in gruppi.Values.Where(g => g.fid is not null))
                await c.ExecuteAsync(@"MERGE berp.IbanFornitori AS t USING (SELECT @a AS anagraficaId) AS s ON t.anagraficaId = s.anagraficaId
                    WHEN MATCHED AND t.iban <> @iban THEN UPDATE SET iban = @iban, fonte = N'flusso di pagamento BERP'
                    WHEN NOT MATCHED THEN INSERT (anagraficaId, iban, fonte) VALUES (@a, @iban, N'flusso di pagamento BERP');", new { a = g.fid, g.iban });
        var param = await ParametriAsync(db);
        var msgId = $"BERP-PAG-{stamp}";
        var xml = Bonifici.Flusso(formato, bonifici, banca, new Azienda(param.RagioneSociale, param.PartitaIVA, param.CodiceFiscale), dataEsecuzione, msgId, DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"));
        var avvisi = new List<string>();
        var esteri = gruppi.Values.Count(g => !g.iban.StartsWith("IT"));
        if (esteri > 0) avvisi.Add($"{esteri} bonifici verso conti esteri SEPA.");
        if (string.CompareOrdinal(dataEsecuzione, DateTime.Today.ToString("yyyy-MM-dd")) < 0) avvisi.Add("La data di esecuzione è nel passato: la banca la sposterà al primo giorno lavorativo utile.");
        return Results.Json(new
        {
            nomeFile = $"{(formato == "CBI" ? "CBI" : "SCT")}_{banca.Codice}_{dataEsecuzione.Replace("-", "")}_{stamp[8..]}.xml",
            formato, xml, bonifici = bonifici.Count, totale = B.R2(bonifici.Sum(b => b.Importo)), avvisi
        });
    }
}
