using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Web.Berp;

/// <summary>
/// Operazioni che generano scritture: storno ed eliminazione di registrazioni, emissione e note di credito delle fatture attive,
/// registrazione delle fatture passive, incassi e pagamenti di scadenze, F24, contabilizzazione delle liquidazioni IVA,
/// import dell'estratto conto da CSV.
/// </summary>
public static class BerpOperazioni
{
    public static void Mappa(RouteGroupBuilder api, RouteGroupBuilder scrivi)
    {
        // ---------- prima nota ----------
        scrivi.MapPost("/movimenti/{id:int}/storno", (int id, JsonElement req, HttpContext ctx, Db db) => B.Prova(async () =>
        {
            var data = Scritture.Data(req, "data", "Indica la data dello storno.");
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var nuovo = await StornaAsync(c, tx, id, data, Accesso.Utente(ctx));
            tx.Commit();
            await Accesso.Registro(db, Accesso.Utente(ctx), "storno", $"{id} -> {nuovo}");
            return Results.Json(new { id = nuovo });
        }));

        scrivi.MapDelete("/movimenti/{id:int}", (int id, HttpContext ctx, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var m = await c.QueryFirstOrDefaultAsync<(int anno, string origine)>("SELECT CAST(anno AS INT), origine FROM berp.Movimenti WITH (UPDLOCK) WHERE id = @id", new { id }, tx);
            if (m.origine is null) throw new ErroreBerp("Registrazione inesistente.");
            if (m.origine != "MAN") throw new ErroreBerp("Si eliminano solo le registrazioni inserite a mano: per questa usa lo storno.");
            if (await c.ExecuteScalarAsync<string?>("SELECT stato FROM berp.Esercizi WHERE anno = @a", new { a = m.anno }, tx) == "C") throw new ErroreBerp($"L'esercizio {m.anno} è chiuso.");
            foreach (var (tabella, colonna) in await c.QueryAsync<(string, string)>(@"SELECT t.name, col.name FROM sys.columns col JOIN sys.tables t ON t.object_id = col.object_id
                    JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = 'berp' AND col.name IN ('movimentoId', 'movimentoFin', 'movimentoBancaId')
                    AND t.name NOT IN ('MovimentiRighe', 'MovimentiIva')", transaction: tx))
                if (await c.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM berp.[{tabella}] WHERE [{colonna}] = @id", new { id }, tx) > 0)
                    throw new ErroreBerp($"La registrazione è collegata a un documento ({tabella}): usa lo storno.");
            await c.ExecuteAsync("DELETE FROM berp.MovimentiIva WHERE movimentoId = @id; DELETE FROM berp.MovimentiRighe WHERE movimentoId = @id; DELETE FROM berp.Movimenti WHERE id = @id;", new { id }, tx);
            tx.Commit();
            await Accesso.Registro(db, Accesso.Utente(ctx), "elimina registrazione", id.ToString());
            return Results.Json(new { });
        }));

        // ---------- fatture attive ----------
        scrivi.MapDelete("/fatture-attive/{id:int}", (int id, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var stato = await c.ExecuteScalarAsync<string?>("SELECT stato FROM berp.FattureAttive WITH (UPDLOCK) WHERE id = @id", new { id }, tx);
            if (stato is null) throw new ErroreBerp("Fattura inesistente.");
            if (stato != "BOZZA") throw new ErroreBerp("Si eliminano solo le bozze.");
            await c.ExecuteAsync("DELETE FROM berp.FattureAttiveRighe WHERE fatturaId = @id; DELETE FROM berp.FattureAttive WHERE id = @id;", new { id }, tx);
            tx.Commit();
            return Results.Json(new { });
        }));

        scrivi.MapPost("/fatture-attive/{id:int}/nota-credito", (int id, JsonElement req, Db db) => B.Prova(async () =>
        {
            var data = DateTime.TryParse(B.S(req, "data"), out var d) ? d.Date : DateTime.Today;
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var f = await c.QueryFirstOrDefaultAsync<(string stato, string tipoDocumento, string numeroCompleto, DateTime data, int? registroIVAId, int? anagraficaId,
                string? ragioneSociale, string? partitaIVA, decimal imponibile, decimal imposta, decimal totale, int? condizionePagamentoId)>(
                "SELECT stato, tipoDocumento, numeroCompleto, data, registroIVAId, anagraficaId, ragioneSociale, partitaIVA, imponibile, imposta, totale, condizionePagamentoId FROM berp.FattureAttive WHERE id = @id", new { id }, tx);
            if (f.stato is null) throw new ErroreBerp("Fattura inesistente.");
            if (f.stato == "BOZZA") throw new ErroreBerp("La fattura è ancora una bozza: modificala direttamente.");
            if (f.tipoDocumento == "TD04") throw new ErroreBerp("Il documento è già una nota di credito.");
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.FattureAttiveRighe WHERE fatturaId = @id", new { id }, tx) == 0)
                throw new ErroreBerp("La fattura originale non ha le righe di dettaglio (documento importato): crea la nota di credito a mano.");
            var nuovo = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(id), 0) + 1 FROM berp.FattureAttive WITH (UPDLOCK, HOLDLOCK)", transaction: tx);
            await c.ExecuteAsync(@"INSERT INTO berp.FattureAttive (id, registroIVAId, anno, numeroCompleto, data, tipoDocumento, anagraficaId, ragioneSociale, partitaIVA,
                    imponibile, imposta, totale, stato, origine, condizionePagamentoId, note)
                VALUES (@nuovo, @registroIVAId, @anno, N'(bozza)', @data, 'TD04', @anagraficaId, @ragioneSociale, @partitaIVA, @imponibile, @imposta, @totale, 'BOZZA', 'MAN', @condizionePagamentoId, @note);
                INSERT INTO berp.FattureAttiveRighe (fatturaId, numeroLinea, descrizione, quantita, unitaMisura, prezzoUnitario, scontoPerc, aliquota, codiceIVAId, contoRicavoId, competenzaDa, competenzaA)
                SELECT @nuovo, numeroLinea, descrizione, quantita, unitaMisura, prezzoUnitario, scontoPerc, aliquota, codiceIVAId, contoRicavoId, competenzaDa, competenzaA
                FROM berp.FattureAttiveRighe WHERE fatturaId = @id;",
                new { nuovo, id, f.registroIVAId, anno = data.Year, data, f.anagraficaId, f.ragioneSociale, f.partitaIVA, f.imponibile, f.imposta, f.totale, f.condizionePagamentoId,
                      note = $"Nota di credito a storno della fattura n. {f.numeroCompleto} del {f.data:dd/MM/yyyy}" }, tx);
            tx.Commit();
            return Results.Json(new { id = nuovo });
        }));

        // ---------- fatture passive ----------
        scrivi.MapPost("/fatture-passive/{id:int}/scarta", (int id, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            var n = await c.ExecuteAsync("UPDATE berp.FatturePassive SET stato = 'S' WHERE id = @id AND stato = 'I'", new { id });
            if (n == 0) throw new ErroreBerp("Si scartano solo i documenti importati e non ancora registrati.");
            return Results.Json(new { });
        }));

        scrivi.MapPost("/fatture-passive/{id:int}/registra", (int id, JsonElement req, HttpContext ctx, Db db) => B.Prova(async () =>
        {
            var data = Scritture.Data(req, "dataRegistrazione", "Indica la data di registrazione.");
            DateTime? competenza = DateTime.TryParse(B.S(req, "dataCompetenzaIva"), out var dc) ? dc.Date : null;
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var r = await RegistraPassivaAsync(c, tx, id, data, competenza, B.I(req, "registroId"), Accesso.Utente(ctx));
            tx.Commit();
            return Results.Json(r);
        }));

        // ---------- incassi e pagamenti di scadenze ----------
        scrivi.MapPost("/scadenze/incasso", (JsonElement req, HttpContext ctx, Db db) => B.Prova(async () =>
        {
            var tipo = B.S(req, "tipo") == "F" ? "F" : "C";
            var data = Scritture.Data(req, "data", "Indica la data.");
            var spese = B.R2(B.D(req, "speseBancarie"));
            var scelte = req.TryGetProperty("scadenze", out var ss) && ss.ValueKind == JsonValueKind.Array
                ? ss.EnumerateArray().Select(s => (id: B.I(s, "scadenzaId") ?? 0, importo: B.R2(B.D(s, "importo")))).Where(s => s.importo > 0).ToList() : [];
            if (scelte.Count == 0) throw new ErroreBerp("Indica almeno una scadenza con importo.");
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var contoBanca = await Scritture.ContoBancaAsync(c, tx, B.I(req, "bancaId"));
            var banca = await c.ExecuteScalarAsync<string>("SELECT descrizione FROM berp.Banche WHERE id = @id", new { id = B.I(req, "bancaId") }, tx);
            var contoPartite = tipo == "C" ? await Scritture.ContoParametroAsync(c, tx, "contoClientiId", "Clienti")
                                           : await Scritture.ContoParametroAsync(c, tx, "contoFornitoriId", "Fornitori");
            var righe = new List<Scritture.Riga>();
            var aggiorna = new List<(int id, decimal importo)>();
            int? unicaAnagrafica = null; var anagrafiche = new HashSet<int?>();
            foreach (var (sid, importo) in scelte)
            {
                var s = await c.QueryFirstOrDefaultAsync<(string tipo, int? anagraficaId, string? numeroDocumento, DateTime? dataDocumento, decimal residuo, string? ragioneSociale)>(
                    "SELECT tipo, anagraficaId, numeroDocumento, dataDocumento, residuo, ragioneSociale FROM berp.Scadenze WITH (UPDLOCK) WHERE id = @sid", new { sid }, tx);
                if (s.tipo != tipo) throw new ErroreBerp($"Scadenza {sid} inesistente o di tipo diverso.");
                if (importo > s.residuo + 0.01m) throw new ErroreBerp($"{s.ragioneSociale} doc. {s.numeroDocumento}: importo {importo:N2} superiore al residuo {s.residuo:N2}.");
                var descr = $"{(tipo == "C" ? "Incasso" : "Pagamento")} doc. {s.numeroDocumento} del {s.dataDocumento:dd/MM/yyyy}";
                righe.Add(tipo == "C" ? new(contoPartite, 0, importo, s.anagraficaId, descr) : new(contoPartite, importo, 0, s.anagraficaId, descr));
                aggiorna.Add((sid, importo));
                anagrafiche.Add(s.anagraficaId); unicaAnagrafica = s.anagraficaId;
            }
            var totale = aggiorna.Sum(a => a.importo);
            if (spese != 0)
                righe.Add(new(await Scritture.ContoParametroAsync(c, tx, "contoSpeseBancarieId", "Spese bancarie"), spese, 0, null, "Spese bancarie"));
            righe.Add(tipo == "C" ? new(contoBanca, totale - spese, 0, null, banca) : new(contoBanca, 0, totale + spese, null, banca));
            var mov = await Scritture.ScriviAsync(c, tx, Accesso.Utente(ctx),
                new Scritture.Testata(data, tipo == "C" ? "IN" : "PA", B.S(req, "descrizione") ?? (tipo == "C" ? "Incasso da clienti" : "Pagamento a fornitori"),
                    tipo == "C" ? "INC" : "PAG", anagrafiche.Count == 1 ? unicaAnagrafica : null), righe);
            foreach (var (sid, importo) in aggiorna)
                await c.ExecuteAsync(@"UPDATE berp.Scadenze SET importoPagato = importoPagato + @importo, residuo = residuo - @importo,
                        stato = CASE WHEN residuo - @importo <= 0.005 THEN 'S' ELSE 'P' END, dataPagamento = @data, pagatoCon = @con WHERE id = @sid",
                    new { sid, importo, data, con = $"{banca} · reg. {mov}" }, tx);
            if (B.I(req, "rigaEstrattoId") is { } est)
                await c.ExecuteAsync("UPDATE berp.Estratto SET stato = 'R' WHERE id = @est", new { est }, tx);
            tx.Commit();
            return Results.Json(new { id = mov });
        }));

        // ---------- F24 ----------
        scrivi.MapPost("/f24/{id:int}/righe", (int id, JsonElement req, Db db) => B.Prova(async () =>
        {
            if (string.IsNullOrWhiteSpace(B.S(req, "codiceTributo"))) throw new ErroreBerp("Indica il codice tributo.");
            if (B.D(req, "importoDebito") <= 0 && B.D(req, "importoCredito") <= 0) throw new ErroreBerp("Indica l'importo a debito o a credito.");
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var f = await c.QueryFirstOrDefaultAsync<(string stato, string righe)>("SELECT stato, righe FROM berp.F24 WITH (UPDLOCK) WHERE id = @id", new { id }, tx);
            if (f.stato is null) throw new ErroreBerp("F24 inesistente.");
            if (f.stato != "B") throw new ErroreBerp("L'F24 è già pagato.");
            var righe = JsonNode.Parse(f.righe) as JsonArray ?? [];
            var nuova = JsonNode.Parse(req.GetRawText())!.AsObject();
            nuova.Remove("f");
            righe.Add(nuova);
            var totale = B.R2(righe.Sum(r => Num(r, "importoDebito") - Num(r, "importoCredito")));
            await c.ExecuteAsync("UPDATE berp.F24 SET righe = @r, totale = @totale WHERE id = @id", new { id, r = righe.ToJsonString(), totale }, tx);
            tx.Commit();
            return Results.Json(new { totale });
        }));

        scrivi.MapPost("/f24/{id:int}/paga", (int id, JsonElement req, HttpContext ctx, Db db) => B.Prova(async () =>
        {
            var data = Scritture.Data(req, "data", "Indica la data del pagamento.");
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var f = await c.QueryFirstOrDefaultAsync<(string stato, string descrizione, string righe)>("SELECT stato, descrizione, righe FROM berp.F24 WITH (UPDLOCK) WHERE id = @id", new { id }, tx);
            if (f.stato is null) throw new ErroreBerp("F24 inesistente.");
            if (f.stato != "B") throw new ErroreBerp("L'F24 è già pagato.");
            var contoBanca = await Scritture.ContoBancaAsync(c, tx, B.I(req, "bancaId"));
            var righe = new List<Scritture.Riga>();
            foreach (var r in JsonNode.Parse(f.righe) as JsonArray ?? [])
            {
                var codice = r?["codiceTributo"]?.ToString() ?? "";
                var conto = r?["contoId"] is JsonValue v && v.TryGetValue<int>(out var k) ? k
                    : codice.StartsWith("60") || codice.StartsWith("66") ? await Scritture.ContoParametroAsync(c, tx, "contoErarioIVAId", "Erario c/IVA")
                    : codice.StartsWith("10") ? await Scritture.ContoParametroAsync(c, tx, "contoRitenuteId", "Erario c/ritenute")
                    : throw new ErroreBerp($"Tributo {codice}: indica il conto contabile della riga.");
                var netto = Num(r, "importoDebito") - Num(r, "importoCredito");
                righe.Add(new(conto, Math.Max(netto, 0), Math.Max(-netto, 0), null, $"Tributo {codice} {r?["annoRiferimento"]}"));
            }
            var totale = B.R2(righe.Sum(r => r.Dare - r.Avere));
            if (totale <= 0) throw new ErroreBerp("L'F24 non ha importi da versare.");
            righe.Add(new(contoBanca, 0, totale, null, f.descrizione));
            var mov = await Scritture.ScriviAsync(c, tx, Accesso.Utente(ctx), new Scritture.Testata(data, "F24", $"Pagamento F24 · {f.descrizione}", "F24"), righe);
            await c.ExecuteAsync("UPDATE berp.F24 SET stato = 'P', dataPagamento = @data, totale = @totale WHERE id = @id", new { id, data, totale }, tx);
            tx.Commit();
            return Results.Json(new { id = mov });
        }));

        scrivi.MapDelete("/f24/{id:int}", (int id, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var stato = await c.ExecuteScalarAsync<string?>("SELECT stato FROM berp.F24 WITH (UPDLOCK) WHERE id = @id", new { id }, tx);
            if (stato is null) throw new ErroreBerp("F24 inesistente.");
            if (stato != "B") throw new ErroreBerp("Un F24 pagato non si elimina.");
            await c.ExecuteAsync("UPDATE berp.LiquidazioniIva SET f24Id = NULL WHERE f24Id = @id; DELETE FROM berp.F24 WHERE id = @id;", new { id }, tx);
            tx.Commit();
            return Results.Json(new { });
        }));

        // ---------- liquidazioni IVA ----------
        scrivi.MapDelete("/iva/liquidazioni/{id:int}", (int id, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            var l = await c.QueryFirstOrDefaultAsync<(int id, int? movimentoId)>("SELECT id, movimentoId FROM berp.LiquidazioniIva WHERE id = @id", new { id });
            if (l.id == 0) throw new ErroreBerp("Liquidazione inesistente.");
            if (l.movimentoId is not null) throw new ErroreBerp("La liquidazione è già contabilizzata: storna prima il giroconto.");
            await c.ExecuteAsync("DELETE FROM berp.LiquidazioniIva WHERE id = @id AND movimentoId IS NULL", new { id });
            return Results.Json(new { });
        }));

        scrivi.MapPost("/iva/liquidazioni/{id:int}/contabilizza", (int id, HttpContext ctx, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            var l = await c.QueryFirstOrDefaultAsync<(int anno, int periodo, string periodicita, DateTime dataFine, decimal ivaEsigibile, decimal ivaDetratta, decimal ivaDovuta,
                decimal interessi, decimal importoDaVersare, int? movimentoId)>(
                "SELECT CAST(anno AS INT), CAST(periodo AS INT), periodicita, dataFine, ivaEsigibile, ivaDetratta, ivaDovuta, interessi, importoDaVersare, movimentoId FROM berp.LiquidazioniIva WITH (UPDLOCK) WHERE id = @id", new { id }, tx);
            if (l.anno == 0) throw new ErroreBerp("Liquidazione inesistente.");
            if (l.movimentoId is not null) throw new ErroreBerp("La liquidazione è già contabilizzata.");
            var vendite = await Scritture.ContoParametroAsync(c, tx, "contoIVAVenditeId", "IVA su vendite");
            var acquisti = await Scritture.ContoParametroAsync(c, tx, "contoIVAAcquistiId", "IVA su acquisti");
            var erario = await Scritture.ContoParametroAsync(c, tx, "contoErarioIVAId", "Erario c/IVA");
            var periodo = l.periodicita == "T" ? $"{l.periodo}° trimestre {l.anno}" : $"{l.periodo:00}/{l.anno}";
            var righe = new List<Scritture.Riga>
            {
                new(vendite, l.ivaEsigibile, 0, null, "Chiusura IVA su vendite"),
                new(acquisti, 0, l.ivaDetratta, null, "Chiusura IVA su acquisti"),
                new(erario, Math.Max(-l.ivaDovuta, 0), Math.Max(l.ivaDovuta, 0), null, "IVA del periodo"),
            };
            if (l.interessi != 0)
            {
                righe.Add(new(await Scritture.ContoParametroAsync(c, tx, "contoInteressiIVAId", "Interessi IVA trimestrale"), l.interessi, 0, null, "Interessi 1%"));
                righe.Add(new(erario, 0, l.interessi, null, "Interessi 1%"));
            }
            var mov = await Scritture.ScriviAsync(c, tx, Accesso.Utente(ctx), new Scritture.Testata(l.dataFine, "LI", $"Liquidazione IVA {periodo}", "LIQ"), righe);
            int? f24 = null;
            if (l.importoDaVersare > 0)
            {
                var tributo = l.periodicita == "T" ? $"603{l.periodo}" : $"60{l.periodo:00}";
                var scadenza = l.periodicita == "T" && l.periodo == 4 ? new DateTime(l.anno + 1, 3, 16) : new DateTime(l.dataFine.Year, l.dataFine.Month, 16).AddMonths(l.periodicita == "T" ? 2 : 1);
                var righeF24 = JsonSerializer.Serialize(new[] { new { codiceTributo = tributo, annoRiferimento = l.anno, importoDebito = l.importoDaVersare, importoCredito = 0m, contoId = erario, sezione = "ERARIO" } });
                f24 = await c.ExecuteScalarAsync<int>("INSERT INTO berp.F24 (dataScadenza, descrizione, totale, stato, righe) OUTPUT INSERTED.id VALUES (@scadenza, @d, @t, 'B', @r)",
                    new { scadenza, d = $"IVA {periodo}", t = l.importoDaVersare, r = righeF24 }, tx);
            }
            await c.ExecuteAsync("UPDATE berp.LiquidazioniIva SET movimentoId = @mov, f24Id = COALESCE(@f24, f24Id) WHERE id = @id", new { id, mov, f24 }, tx);
            tx.Commit();
            return Results.Json(new { movimentoId = mov, f24Id = f24 });
        }));

        // ---------- estratto conto da CSV ----------
        scrivi.MapPost("/banche/{id:int}/estratto", (int id, JsonElement req, Db db) => B.Prova(async () =>
        {
            var testo = B.S(req, "testo") ?? "";
            if (testo.Trim().Length == 0) throw new ErroreBerp("Incolla o carica il file dell'estratto conto.");
            using var c = await db.ApriAsync();
            using var tx = c.BeginTransaction();
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.Banche WHERE id = @id", new { id }, tx) == 0) throw new ErroreBerp("Banca inesistente.");
            var p = await c.QueryFirstOrDefaultAsync<ProfiloCsv>("SELECT separatore, righeIntestazione, colData, colValuta, colDescrizione, colImporto, colDare, colAvere, formatoData, decimaleVirgola FROM berp.ProfiliEstratto WHERE id = @pid",
                new { pid = B.I(req, "profiloId") }, tx) ?? throw new ErroreBerp("Scegli il profilo di importazione.");
            var (movimenti, errori) = LeggiCsv(testo, p);
            var esistenti = (await c.QueryAsync<string>("SELECT chiave FROM berp.Estratto WHERE bancaId = @id AND chiave IS NOT NULL", new { id }, tx)).ToHashSet();
            var prossimo = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(id), 0) + 1 FROM berp.Estratto WITH (UPDLOCK, HOLDLOCK)", transaction: tx);
            int importate = 0, duplicate = 0;
            var visti = new Dictionary<string, int>();
            foreach (var m in movimenti)
            {
                var baseChiave = $"CSV|{m.data:yyyy-MM-dd}|{m.importo.ToString("0.00", CultureInfo.InvariantCulture)}|{m.descrizione}";
                var n = visti[baseChiave] = visti.GetValueOrDefault(baseChiave) + 1;   // righe identiche nello stesso file restano distinte
                var chiave = n == 1 ? baseChiave : $"{baseChiave}|{n}";
                if (chiave.Length > 900) chiave = chiave[..900];
                if (!esistenti.Add(chiave)) { duplicate++; continue; }
                await c.ExecuteAsync("INSERT INTO berp.Estratto (id, bancaId, dataOperazione, dataValuta, descrizione, importo, stato, chiave) VALUES (@pid, @id, @data, @valuta, @descr, @importo, 'N', @chiave)",
                    new { pid = prossimo++, id, m.data, m.valuta, descr = m.descrizione.Length > 1000 ? m.descrizione[..1000] : m.descrizione, m.importo, chiave }, tx);
                importate++;
            }
            tx.Commit();
            return Results.Json(new { importate, duplicate, errori });
        }));

        // ---------- import dal CRM ----------
        scrivi.MapPost("/import/sorgenti/{id:int}/azzera", (int id, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            await c.ExecuteAsync("UPDATE berp.SorgentiImport SET ultimoValoreIncrementale = NULL WHERE id = @id", new { id });
            return Results.Json(new { });
        }));

        // ---------- funzioni non ancora attive: risposta chiara invece di un errore generico ----------
        scrivi.MapPost("/cespiti/{id:int}/dismetti", () => B.Errore("La dismissione dei cespiti con scrittura automatica non è ancora attiva su Previsio: registrala in prima nota."));
        scrivi.MapPost("/ammortamenti/contabilizza", () => B.Errore("La contabilizzazione automatica degli ammortamenti non è ancora attiva su Previsio: registrala in prima nota con la causale AM."));
        scrivi.MapPost("/ratei-risconti/contabilizza", () => B.Errore("Il calcolo di ratei e risconti non è ancora attivo su Previsio: registrali in prima nota con la causale RR."));
        scrivi.MapPost("/sdd/distinte", () => B.Errore("Le distinte SDD non sono ancora attive su Previsio: gli addebiti si caricano dal CRM."));
        scrivi.MapPost("/sdd/distinte/{id:int}/annulla", () => B.Errore("Le distinte SDD non sono ancora attive su Previsio."));
        scrivi.MapPost("/sdd/distinte/{id:int}/incassa", () => B.Errore("Le distinte SDD non sono ancora attive su Previsio."));
    }

    /// <summary>Storno di una registrazione: una registrazione uguale con dare e avere invertiti (e IVA col segno opposto), alla data indicata.</summary>
    public static async Task<int> StornaAsync(IDbConnection c, IDbTransaction tx, int id, DateTime data, string utente)
    {
        var m = await c.QueryFirstOrDefaultAsync<(int numeroRegistrazione, DateTime dataRegistrazione, string causaleCodice, string descrizione, int? anagraficaId,
            string? numeroDocumento, DateTime? dataDocumento, int? registroIVAId)>(
            "SELECT numeroRegistrazione, dataRegistrazione, causaleCodice, descrizione, anagraficaId, numeroDocumento, dataDocumento, registroIVAId FROM berp.Movimenti WHERE id = @id", new { id }, tx);
        if (m.causaleCodice is null) throw new ErroreBerp("Registrazione inesistente.");
        var righe = (await c.QueryAsync<(int? contoId, string conto, int? anagraficaId, decimal dare, decimal avere, string? descrizione)>(
            "SELECT k.id, r.conto, r.anagraficaId, r.dare, r.avere, r.descrizione FROM berp.MovimentiRighe r LEFT JOIN berp.Conti k ON k.codice = r.conto WHERE r.movimentoId = @id ORDER BY r.riga", new { id }, tx)).ToList();
        if (righe.FirstOrDefault(r => r.contoId is null) is { conto: not null } senza) throw new ErroreBerp($"Il conto {senza.conto} non è nel piano dei conti: lo storno va fatto a mano.");
        var iva = (await c.QueryAsync<(string? codiceIva, string tipoRegistro, decimal imponibile, decimal imposta, decimal impostaIndetraibile, bool split, bool reverseCharge)>(
            "SELECT codiceIva, tipoRegistro, imponibile, imposta, impostaIndetraibile, split, reverseCharge FROM berp.MovimentiIva WHERE movimentoId = @id", new { id }, tx)).ToList();
        var nuovo = await Scritture.ScriviAsync(c, tx, utente,
            new Scritture.Testata(data, m.causaleCodice, $"Storno reg. n. {m.numeroRegistrazione} del {m.dataRegistrazione:dd/MM/yyyy} · {m.descrizione}", "MAN",
                m.anagraficaId, m.numeroDocumento, m.dataDocumento, iva.Count > 0 ? m.registroIVAId : null, data),
            righe.Select(r => new Scritture.Riga(r.contoId!.Value, r.avere, r.dare, r.anagraficaId, r.descrizione)),
            iva.Count > 0 ? iva.Select(i => new Scritture.Iva(i.codiceIva ?? "", i.tipoRegistro, -i.imponibile, -i.imposta, -i.impostaIndetraibile, i.split, i.reverseCharge)) : null);
        return nuovo;
    }

    static decimal Num(JsonNode? r, string nome) =>
        r?[nome] is JsonValue v && (v.TryGetValue<decimal>(out var d) || decimal.TryParse(v.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out d)) ? d : 0;

    // ---------- emissione: scrittura della fattura attiva e della scadenza ----------
    public static async Task<int> ContabilizzaAttivaAsync(IDbConnection c, IDbTransaction tx, int id, string utente)
    {
        var f = await c.QueryFirstAsync<(string tipoDocumento, string numeroCompleto, DateTime data, int? registroIVAId, int? anagraficaId, string? ragioneSociale, DateTime? scadenza, int? condizionePagamentoId)>(
            "SELECT tipoDocumento, numeroCompleto, data, registroIVAId, anagraficaId, ragioneSociale, scadenza, condizionePagamentoId FROM berp.FattureAttive WHERE id = @id", new { id }, tx);
        if (f.anagraficaId is null) throw new ErroreBerp("Indica il cliente.");
        if (f.registroIVAId is null) throw new ErroreBerp("Indica il registro IVA.");
        var righe = (await c.QueryAsync<(decimal quantita, decimal prezzoUnitario, decimal scontoPerc, int? codiceIVAId, int? contoRicavoId, string? descrizione)>(
            "SELECT quantita, prezzoUnitario, scontoPerc, codiceIVAId, contoRicavoId, descrizione FROM berp.FattureAttiveRighe WHERE fatturaId = @id ORDER BY numeroLinea", new { id }, tx)).ToList();
        var codici = (await c.QueryAsync<(int id, string codice, decimal aliquota, string? tipo)>("SELECT id, codice, aliquota, tipo FROM berp.CodiciIva", transaction: tx)).ToDictionary(x => x.id);
        var clienti = await Scritture.ContoParametroAsync(c, tx, "contoClientiId", "Clienti");
        var ivaVendite = await Scritture.ContoParametroAsync(c, tx, "contoIVAVenditeId", "IVA su vendite");
        int? ricavoDefault = null;
        var segno = f.tipoDocumento == "TD04" ? -1 : 1;   // nota di credito: dare e avere invertiti
        var scr = new List<Scritture.Riga>();
        var perCodice = new Dictionary<string, (decimal imp, decimal iva, bool split)>();
        foreach (var r in righe)
        {
            var imp = B.R2(r.quantita * r.prezzoUnitario * (1 - r.scontoPerc / 100));
            if (r.codiceIVAId is null || !codici.TryGetValue(r.codiceIVAId.Value, out var ci)) throw new ErroreBerp($"Riga «{r.descrizione}»: indica il codice IVA.");
            var conto = r.contoRicavoId ?? (ricavoDefault ??= await Scritture.ContoParametroAsync(c, tx, "contoRicaviDefaultId", "Ricavi predefinito"));
            scr.Add(new(conto, 0, segno * imp, null, r.descrizione));
            var x = perCodice.GetValueOrDefault(ci.codice);
            perCodice[ci.codice] = (x.imp + imp, x.iva, ci.tipo == "SP");
        }
        decimal daIncassare = 0;
        foreach (var (codice, v) in perCodice.ToList())
        {
            var ci = codici.Values.First(k => k.codice == codice);
            var iva = B.R2(v.imp * ci.aliquota / 100);
            perCodice[codice] = (v.imp, iva, v.split);
            if (!v.split && iva != 0) scr.Add(new(ivaVendite, 0, segno * iva, null, $"IVA {codice}"));
            daIncassare += v.imp + (v.split ? 0 : iva);
        }
        scr.Add(new(clienti, segno * daIncassare, 0, f.anagraficaId, f.ragioneSociale));
        var mov = await Scritture.ScriviAsync(c, tx, utente,
            new Scritture.Testata(f.data, f.tipoDocumento == "TD04" ? "NV" : "FV", $"{(f.tipoDocumento == "TD04" ? "Nota di credito" : "Fattura")} n. {f.numeroCompleto} · {f.ragioneSociale}", "FV",
                f.anagraficaId, f.numeroCompleto, f.data, f.registroIVAId, f.data),
            scr, perCodice.Select(p => new Scritture.Iva(p.Key, "V", segno * p.Value.imp, segno * p.Value.iva, 0, p.Value.split)));
        if (segno > 0 && daIncassare > 0)
            await CreaScadenzeAsync(c, tx, "C", mov, f.anagraficaId, f.ragioneSociale, f.numeroCompleto, f.data, f.tipoDocumento, daIncassare, f.condizionePagamentoId, f.scadenza);
        await c.ExecuteAsync("UPDATE berp.FattureAttive SET movimentoId = @mov, statoContabile = 'Registrata' WHERE id = @id", new { id, mov }, tx);
        return mov;
    }

    /// <summary>Scadenze del documento secondo le rate della condizione di pagamento (o una sola alla data indicata).</summary>
    static async Task CreaScadenzeAsync(IDbConnection c, IDbTransaction tx, string tipo, int movimentoId, int? anagraficaId, string? ragioneSociale,
        string? numero, DateTime data, string tipoDocumento, decimal totale, int? condizioneId, DateTime? scadenzaUnica)
    {
        var rate = new List<(int giorni, decimal perc)>();
        string? modalita = null; bool fineMese = false; int? giornoFisso = null;
        if (condizioneId is not null)
        {
            var cp = await c.QueryFirstOrDefaultAsync<(string? rate, string? modalitaPagamento, bool fineMese, int? giornoFisso)>(
                "SELECT rate, modalitaPagamento, fineMese, CAST(giornoFisso AS INT) FROM berp.CondizioniPagamento WHERE id = @condizioneId", new { condizioneId }, tx);
            modalita = cp.modalitaPagamento; fineMese = cp.fineMese; giornoFisso = cp.giornoFisso;
            if (!string.IsNullOrEmpty(cp.rate))
                foreach (var r in JsonDocument.Parse(cp.rate).RootElement.EnumerateArray())
                    rate.Add((B.I(r, "giorni") ?? 0, B.D(r, "percentuale")));
        }
        if (rate.Count == 0 || scadenzaUnica is not null) rate = [(scadenzaUnica is { } su ? (su - data).Days : 0, 100)];
        var prossimo = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(id), 0) + 1 FROM berp.Scadenze WITH (UPDLOCK, HOLDLOCK)", transaction: tx);
        decimal assegnato = 0;
        for (var i = 0; i < rate.Count; i++)
        {
            var importo = i == rate.Count - 1 ? totale - assegnato : B.R2(totale * rate[i].perc / 100);
            assegnato += importo;
            var ds = data.AddDays(rate[i].giorni);
            if (fineMese) ds = new DateTime(ds.Year, ds.Month, DateTime.DaysInMonth(ds.Year, ds.Month));
            if (giornoFisso is int g and >= 1 and <= 28) ds = (ds.Day > g ? ds.AddMonths(1) : ds) is var x ? new DateTime(x.Year, x.Month, g) : ds;
            await c.ExecuteAsync(@"INSERT INTO berp.Scadenze (id, anagraficaId, tipo, movimentoId, numeroDocumento, dataDocumento, tipoDocumento, numeroRata, dataScadenza, importo, residuo, modalitaPagamento, ragioneSociale)
                VALUES (@id, @anagraficaId, @tipo, @movimentoId, @numero, @data, @tipoDocumento, @rata, @ds, @importo, @importo, @modalita, @ragioneSociale)",
                new { id = prossimo++, anagraficaId, tipo, movimentoId, numero, data, tipoDocumento, rata = i + 1, ds, importo, modalita, ragioneSociale }, tx);
        }
    }

    // ---------- registrazione della fattura passiva ----------
    static async Task<object> RegistraPassivaAsync(IDbConnection c, IDbTransaction tx, int id, DateTime data, DateTime? competenza, int? registroId, string utente)
    {
        var f = await c.QueryFirstOrDefaultAsync<(string stato, int? fornitoreId, string? denominazioneFornitore, string tipoDocumento, string? numero, DateTime data, decimal totale, decimal ritenutaImporto, string? scadenzeDoc)>(
            "SELECT stato, fornitoreId, denominazioneFornitore, tipoDocumento, numero, data, totale, ritenutaImporto, scadenzeDoc FROM berp.FatturePassive WITH (UPDLOCK) WHERE id = @id", new { id }, tx);
        if (f.stato is null) throw new ErroreBerp("Documento inesistente.");
        if (f.stato != "I") throw new ErroreBerp("Il documento è già registrato o scartato.");
        if (f.fornitoreId is null) throw new ErroreBerp("Collega il fornitore in anagrafica.");
        registroId ??= await c.ExecuteScalarAsync<int?>("SELECT TOP 1 id FROM berp.RegistriIva WHERE tipo = 'A' AND attivo = 1 ORDER BY id", transaction: tx)
            ?? throw new ErroreBerp("Manca un registro IVA acquisti.");
        var riepiloghi = (await c.QueryAsync<(decimal imponibile, decimal imposta, decimal? aliquota, string? natura, string? codice, string? conto, int? contoId, decimal? aliquotaCodice, decimal? percDetraibile, string? tipoCodice)>(
            @"SELECT r.imponibile, r.imposta, r.aliquota, r.natura, r.codice, r.conto, k.id, ci.aliquota, ci.percDetraibile, ci.tipo
              FROM berp.FatturePassiveRiepiloghi r LEFT JOIN berp.Conti k ON k.codice = r.conto LEFT JOIN berp.CodiciIva ci ON ci.codice = r.codice
              WHERE r.fatturaId = @id ORDER BY r.id", new { id }, tx)).ToList();
        if (riepiloghi.Count == 0) throw new ErroreBerp("Il documento non ha riepiloghi IVA.");
        var fornitori = await Scritture.ContoParametroAsync(c, tx, "contoFornitoriId", "Fornitori");
        var ivaAcquisti = await Scritture.ContoParametroAsync(c, tx, "contoIVAAcquistiId", "IVA su acquisti");
        int? ivaVendite = null;
        var segno = f.tipoDocumento == "TD04" ? -1 : 1;
        var avvisi = new List<string>();
        var righe = new List<Scritture.Riga>();
        var iva = new List<Scritture.Iva>();
        decimal debito = 0;
        foreach (var r in riepiloghi)
        {
            if (r.codice is null || r.aliquotaCodice is null) throw new ErroreBerp("Assegna il codice IVA a ogni riepilogo.");
            if (r.contoId is null) throw new ErroreBerp("Assegna il conto di costo a ogni riepilogo.");
            var rc = r.tipoCodice == "RC" || (r.natura ?? "").StartsWith("N6");
            var imposta = rc ? B.R2(r.imponibile * r.aliquotaCodice.Value / 100) : r.imposta;
            var detraibile = B.R2(imposta * (r.percDetraibile ?? 100) / 100);
            var indetraibile = imposta - detraibile;
            righe.Add(new(r.contoId.Value, segno * (r.imponibile + indetraibile), 0, null, f.denominazioneFornitore));
            if (detraibile != 0) righe.Add(new(ivaAcquisti, segno * detraibile, 0, null, $"IVA {r.codice}"));
            if (rc)
            {
                // inversione contabile: l'imposta va anche a debito (IVA vendite) e non si paga al fornitore
                ivaVendite ??= await Scritture.ContoParametroAsync(c, tx, "contoIVAVenditeId", "IVA su vendite");
                if (imposta != 0) righe.Add(new(ivaVendite.Value, 0, segno * imposta, null, $"IVA reverse charge {r.codice}"));
                debito += r.imponibile;
                avvisi.Add($"Reverse charge {r.codice}: imposta {imposta:N2} a debito e a credito.");
            }
            else debito += r.imponibile + r.imposta;
            iva.Add(new(r.codice, "A", segno * r.imponibile, segno * imposta, segno * indetraibile, false, rc));
        }
        debito = B.R2(debito);
        if (Math.Abs(debito - f.totale) > 0.05m) avvisi.Add($"Totale del documento {f.totale:N2} diverso dalla somma dei riepiloghi {debito:N2}: registrata la somma dei riepiloghi.");
        righe.Add(new(fornitori, 0, segno * debito, f.fornitoreId, f.denominazioneFornitore));
        var mov = await Scritture.ScriviAsync(c, tx, utente,
            new Scritture.Testata(data, f.tipoDocumento == "TD04" ? "NA" : "FA", $"{(f.tipoDocumento == "TD04" ? "Nota di credito" : "Fattura")} n. {f.numero} · {f.denominazioneFornitore}", "FP",
                f.fornitoreId, f.numero, f.data, registroId, competenza ?? data),
            righe, iva);
        if (f.ritenutaImporto != 0) avvisi.Add($"Ritenuta d'acconto {f.ritenutaImporto:N2}: va trattenuta al pagamento e versata con F24.");
        if (segno > 0 && debito > 0)
        {
            DateTime? unica = null;
            try
            {
                using var d = JsonDocument.Parse(string.IsNullOrEmpty(f.scadenzeDoc) ? "[]" : f.scadenzeDoc);
                var ds = d.RootElement.ValueKind == JsonValueKind.Array ? d.RootElement.EnumerateArray().Select(e => B.S(e, "dataScadenza") ?? B.S(e, "data")).FirstOrDefault(s => s is not null) : null;
                if (DateTime.TryParse(ds, out var u)) unica = u.Date;
            }
            catch (JsonException) { }
            await CreaScadenzeAsync(c, tx, "F", mov, f.fornitoreId, f.denominazioneFornitore, f.numero, f.data, f.tipoDocumento, debito, null, unica ?? f.data);
        }
        await c.ExecuteAsync("UPDATE berp.FatturePassive SET stato = 'R', movimentoId = @mov WHERE id = @id", new { id, mov }, tx);
        return new { id = mov, avvisi };
    }

    // ---------- CSV dell'estratto conto ----------
    public sealed record ProfiloCsv(string separatore, int righeIntestazione, int? colData, int? colValuta, int? colDescrizione, int? colImporto, int? colDare, int? colAvere, string? formatoData, bool decimaleVirgola);

    public static (List<(DateTime data, DateTime? valuta, string descrizione, decimal importo)> movimenti, List<string> errori) LeggiCsv(string testo, ProfiloCsv p)
    {
        var sep = p.separatore == "\\t" || p.separatore.Equals("TAB", StringComparison.OrdinalIgnoreCase) ? "\t" : p.separatore;
        var righe = testo.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var mov = new List<(DateTime, DateTime?, string, decimal)>();
        var err = new List<string>();
        var formati = string.IsNullOrWhiteSpace(p.formatoData) ? new[] { "dd/MM/yyyy", "dd/MM/yy", "yyyy-MM-dd", "dd-MM-yyyy", "dd.MM.yyyy" }
            : new[] { p.formatoData.Replace("DD", "dd").Replace("YYYY", "yyyy").Replace("YY", "yy") };   // il frontend usa DD/MM/YYYY
        bool Data(string s, out DateTime d) => DateTime.TryParseExact(s.Trim(), formati, CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        bool Importo(string s, out decimal v)
        {
            s = s.Trim().Replace("€", "").Replace(" ", "");
            if (s.Length == 0) { v = 0; return true; }
            s = p.decimaleVirgola ? s.Replace(".", "").Replace(',', '.') : s.Replace(",", "");
            return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out v);
        }
        string Col(string[] c, int? i) => i is int n && n >= 1 && n <= c.Length ? c[n - 1].Trim().Trim('"') : "";
        for (var i = Math.Max(p.righeIntestazione, 0); i < righe.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(righe[i])) continue;
            var c = Campi(righe[i], sep);
            if (!Data(Col(c, p.colData), out var data)) { err.Add($"riga {i + 1}: data non valida"); continue; }
            decimal importo;
            if (p.colImporto is not null) { if (!Importo(Col(c, p.colImporto), out importo)) { err.Add($"riga {i + 1}: importo non valido"); continue; } }
            else
            {
                if (!Importo(Col(c, p.colDare), out var dare) || !Importo(Col(c, p.colAvere), out var avere)) { err.Add($"riga {i + 1}: importo non valido"); continue; }
                importo = Math.Abs(avere) - Math.Abs(dare);   // avere = entrata, dare = uscita (punto di vista della banca)
            }
            if (importo == 0) continue;
            DateTime? valuta = Data(Col(c, p.colValuta), out var v) ? v : null;
            mov.Add((data, valuta, Col(c, p.colDescrizione), B.R2(importo)));
        }
        return (mov, err.Take(20).ToList());
    }

    /// <summary>Campi di una riga CSV, rispettando le virgolette.</summary>
    static string[] Campi(string riga, string sep)
    {
        var campi = new List<string>(); var sb = new System.Text.StringBuilder(); var tra = false;
        for (var i = 0; i < riga.Length; i++)
        {
            var ch = riga[i];
            if (ch == '"') { if (tra && i + 1 < riga.Length && riga[i + 1] == '"') { sb.Append('"'); i++; } else tra = !tra; }
            else if (!tra && string.CompareOrdinal(riga, i, sep, 0, sep.Length) == 0) { campi.Add(sb.ToString()); sb.Clear(); i += sep.Length - 1; }
            else sb.Append(ch);
        }
        campi.Add(sb.ToString());
        return [.. campi];
    }
}
