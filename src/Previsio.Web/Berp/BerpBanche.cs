using System.Text.Json;
using Dapper;
using Previsio.Core.Berp;
using Previsio.Core.Data;

namespace Previsio.Web.Berp;

/// <summary>Movimenti bancari, riconciliazione, connettori CBI, dettaglio di tesoreria.</summary>
public static class BerpBanche
{
    static readonly Dictionary<string, string> Categorie = new()
    {
        ["FO"] = "Fornitori", ["FO HW"] = "Fornitori HW", ["BONIFICI"] = "Bonifici clienti", ["SDD"] = "Incassi SDD", ["COMM"] = "Commissioni",
        ["GI"] = "Giroconti", ["STIP"] = "Stipendi", ["ERA"] = "Erario", ["RATA"] = "Rate finanziamenti", ["LEASING"] = "Leasing", ["PU"] = "Pubblicità",
        ["AMM"] = "Amministratori", ["ALT"] = "Altro", ["CARTE"] = "Carte", ["PDR-RIMBORSI"] = "Rimborsi", ["BP"] = "Buoni pasto", ["COMP"] = "Compensi",
        ["INV"] = "Investimenti", ["SBF"] = "Anticipi SBF", ["INS"] = "Insoluti SDD", ["CONS"] = "Consulenze e professionisti", ["ASS"] = "Assicurazioni",
        ["TRASF"] = "Trasferte e rappresentanza", ["ENO"] = "Entrate non operative", ["INFRA"] = "Infrastruttura", ["SPEDIZIONI"] = "Spedizioni",
    };

    public static void Mappa(RouteGroupBuilder api, RouteGroupBuilder scrivi)
    {
        api.MapGet("/banche/{id:int}/movimenti", async (int id, string? stato, int? anno, Db db) => Results.Json(await B.Righe(db, @"
            SELECT id, bancaId, dataOperazione, dataValuta, descrizione, importo, stato, classe, controparte, movimentoFin
            FROM berp.Estratto WHERE bancaId = @id AND YEAR(dataOperazione) = @anno AND (@stato IS NULL OR stato = @stato)
            ORDER BY dataOperazione, id", new { id, anno = anno ?? B.AnnoCorrente, stato = string.IsNullOrEmpty(stato) ? null : stato })));
        api.MapGet("/banche/{id:int}/proposte", async (int id, Db db) => Results.Json(await B.Righe(db, @"
            SELECT p.rigaEstrattoId, p.proposte FROM berp.EstrattoProposte p JOIN berp.Estratto e ON e.id = p.rigaEstrattoId
            WHERE e.bancaId = @id AND e.stato = 'N'", new { id }, "proposte")));
        api.MapGet("/banche/{id:int}/quadratura", async (int id, string? data, Db db) =>
        {
            var fino = DateTime.TryParse(data, out var d) ? d.Date : DateTime.Today;
            using var c = await db.ApriAsync();
            var conto = id == 0 ? null : await c.ExecuteScalarAsync<string?>("SELECT k.codice FROM berp.Banche b JOIN berp.Conti k ON k.id = b.contoId WHERE b.id = @id", new { id });
            var saldoContabile = conto is null ? 0 : await c.ExecuteScalarAsync<decimal>(@"SELECT COALESCE(SUM(r.dare - r.avere), 0) FROM berp.MovimentiRighe r
                JOIN berp.Movimenti m ON m.id = r.movimentoId LEFT JOIN berp.RaccordoConti rc ON rc.codiceVecchio = r.conto
                WHERE COALESCE(rc.codiceNuovo, r.conto) = @conto AND m.anno = @anno AND m.dataRegistrazione <= @fino", new { conto, anno = fino.Year, fino });
            var e = await c.QueryFirstAsync<(decimal saldo, int nN, decimal nE, decimal nU, int nR, decimal rE, decimal rU)>(@"SELECT
                COALESCE(SUM(CASE WHEN stato <> 'I' THEN importo END), 0),
                COUNT(CASE WHEN stato = 'N' THEN 1 END), COALESCE(SUM(CASE WHEN stato = 'N' AND importo > 0 THEN importo END), 0), COALESCE(SUM(CASE WHEN stato = 'N' AND importo < 0 THEN -importo END), 0),
                COUNT(CASE WHEN stato = 'R' THEN 1 END), COALESCE(SUM(CASE WHEN stato = 'R' AND importo > 0 THEN importo END), 0), COALESCE(SUM(CASE WHEN stato = 'R' AND importo < 0 THEN -importo END), 0)
                FROM berp.Estratto WHERE bancaId = @id AND YEAR(dataOperazione) = @anno AND dataOperazione <= @fino", new { id, anno = fino.Year, fino });
            return Results.Json(new
            {
                saldoContabile = B.R2(saldoContabile), movimentiBancaNonRegistrati = 0, saldoContabileRettificato = B.R2(saldoContabile), saldoEstratto = B.R2(e.saldo),
                nDaRiconciliare = e.nN, daRiconciliareEntrate = B.R2(e.nE), daRiconciliareUscite = B.R2(e.nU),
                nRiconciliati = e.nR, riconciliatiEntrate = B.R2(e.rE), riconciliatiUscite = B.R2(e.rU),
            });
        });

        // riconcilia / conto (registrato su un conto) / ignora: cambia lo stato della riga dell'estratto
        async Task<IResult> Stato(int id, string azione, bool? ignora, Db db)
        {
            var stato = azione == "ignora" ? (ignora == false ? "N" : "I") : "R";
            using var c = await db.ApriAsync();
            return await c.ExecuteAsync("UPDATE berp.Estratto SET stato = @stato WHERE id = @id", new { id, stato }) == 0 ? Results.NotFound() : Results.Json(new { });
        }
        scrivi.MapPost("/estratto/{id:int}/{azione:regex(^(riconcilia|conto|ignora)$)}", (int id, string azione, bool? ignora, Db db) => Stato(id, azione, ignora, db));
        scrivi.MapPut("/estratto/{id:int}/{azione:regex(^(riconcilia|conto|ignora)$)}", (int id, string azione, bool? ignora, Db db) => Stato(id, azione, ignora, db));

        // ---------- connettori dei flussi CBI ----------
        api.MapGet("/connettori", async (Db db) => Results.Json(await B.Righe(db, "SELECT * FROM berp.Connettori ORDER BY id")));
        api.MapGet("/connettori/{id:int}/log", async (int id, Db db) => Results.Json(await B.Righe(db, "SELECT TOP (200) * FROM berp.ConnettoriLog WHERE connettoreId = @id ORDER BY id DESC", new { id })));
        scrivi.MapPost("/connettori/{id:int}", (int id, JsonElement corpo, Db db) => SalvaConnettore(id, corpo, db));
        scrivi.MapPut("/connettori/{id:int}", (int id, JsonElement corpo, Db db) => SalvaConnettore(id, corpo, db));
        scrivi.MapPost("/connettori/{id:int}/anteprima", (int id, JsonElement corpo, Db db) => B.Prova(async () =>
        {
            var banca = await BancaConnettore(db, id);
            var e = Cbi.Leggi(B.S(corpo, "testo") ?? "");
            var chiavi = Cbi.Chiavi(e);
            using var c = await db.ApriAsync();
            var presenti = (await c.QueryAsync<string>("SELECT chiave FROM berp.Estratto WHERE bancaId = @banca AND chiave IS NOT NULL", new { banca })).ToHashSet();
            var righe = e.Movimenti.Select((m, i) => new { dataOperazione = m.DataOperazione, dataValuta = m.DataValuta, importo = m.Importo, causaleAbi = m.CausaleAbi, descrizione = m.Descrizione, giaPresente = presenti.Contains(chiavi[i]) }).ToList();
            return Results.Json(new
            {
                formato = e.Formato, conto = e.Conto, saldoIniziale = e.SaldoIniziale, dataSaldoIniziale = e.DataSaldoIniziale, saldoFinale = e.SaldoFinale, dataSaldoFinale = e.DataSaldoFinale,
                squadratura = e.Squadratura, movimenti = e.Movimenti.Count, giaPresenti = righe.Count(r => r.giaPresente), entrate = e.Entrate, uscite = e.Uscite, errori = e.Errori, righe
            });
        }));
        scrivi.MapPost("/connettori/{id:int}/importa", (int id, JsonElement corpo, HttpContext ctx, Db db) => B.Prova(async () =>
            Results.Json(await ImportaCbiAsync(db, id, B.S(corpo, "testo") ?? "", B.S(corpo, "nomeFile"), "CARICATO", Accesso.Utente(ctx)))));
        scrivi.MapPost("/connettori/{id:int}/esegui", (int id, HttpContext ctx, Db db) => B.Prova(async () =>
        {
            // legge i file della cartella di scambio impostata nel connettore e li sposta fra gli elaborati
            using var c = await db.ApriAsync();
            var k = await c.QueryFirstOrDefaultAsync<(string? cartella, string? elaborati, string? maschera)>("SELECT cartella, cartellaElaborati, mascheraFile FROM berp.Connettori WHERE id = @id", new { id });
            if (string.IsNullOrWhiteSpace(k.cartella) || !Directory.Exists(k.cartella)) throw new ErroreBerp("La cartella di scambio dei flussi CBI non è impostata o non esiste sul server.");
            var esiti = new List<object>();
            foreach (var f in Directory.GetFiles(k.cartella, string.IsNullOrWhiteSpace(k.maschera) ? "*.*" : k.maschera).OrderBy(x => x))
            {
                esiti.Add(await ImportaCbiAsync(db, id, await File.ReadAllTextAsync(f), Path.GetFileName(f), "CARTELLA", Accesso.Utente(ctx)));
                if (!string.IsNullOrWhiteSpace(k.elaborati)) { Directory.CreateDirectory(k.elaborati); File.Move(f, Path.Combine(k.elaborati, $"{DateTime.Now:yyyyMMddHHmmss}_{Path.GetFileName(f)}"), true); }
            }
            return Results.Json(esiti);
        }));

        api.MapGet("/tesoreria/dettaglio-movimenti", async (int? anno, string? fonte, Db db) =>
        {
            var a = anno ?? B.AnnoCorrente;
            using var c = await db.ApriAsync();
            var nEstratto = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.Estratto WHERE YEAR(dataOperazione) = @a", new { a });
            var nPrima = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.PrimaNotaStorico WHERE YEAR(data) = @a", new { a });
            var f = fonte is "ESTRATTO" or "PRIMANOTA" ? fonte : nEstratto > 0 ? "ESTRATTO" : "PRIMANOTA";
            List<Dictionary<string, object?>> righe;
            if (f == "PRIMANOTA")
                righe = await B.Righe(db, @"SELECT 'R' + CAST(id AS VARCHAR(12)) AS id, 'PRIMANOTA' AS fonte, data, conto, importo, controparte, descrizione, categoria,
                    interno, versamento, rettifica, storno, 'R' AS stato, registrazione FROM berp.PrimaNotaStorico WHERE YEAR(data) = @a ORDER BY data, id", new { a });
            else
            {
                righe = await B.Righe(db, @"SELECT 'E' + CAST(e.id AS VARCHAR(12)) AS id, 'ESTRATTO' AS fonte, e.dataOperazione AS data, COALESCE(b.descrizione, 'Banca ' + CAST(e.bancaId AS VARCHAR(5))) AS conto,
                    e.importo, e.controparte, e.descrizione, e.classe, e.movimentoFin, e.stato, NULL AS registrazione
                    FROM berp.Estratto e LEFT JOIN berp.Banche b ON b.id = e.bancaId WHERE YEAR(e.dataOperazione) = @a ORDER BY e.dataOperazione, e.id", new { a });
                foreach (var r in righe)
                {
                    var classe = r["classe"] as string;
                    r["categoria"] = r["movimentoFin"] is not null || classe == "RATA" ? "Finanziamenti" : classe is null ? null : Categorie.GetValueOrDefault(classe, classe);
                    r["interno"] = classe == "GI";
                    r.Remove("classe"); r.Remove("movimentoFin");
                }
            }
            return Results.Json(new { anno = a, fonte = f, fonti = new { estratto = nEstratto, primaNota = nPrima }, righe });
        });
    }

    static Task<IResult> SalvaConnettore(int id, JsonElement corpo, Db db) => B.Prova(async () =>
    {
        if (B.Bo(corpo, "attivo") == true && string.IsNullOrWhiteSpace(B.S(corpo, "cartella")))
            throw new ErroreBerp("Per l'importazione automatica serve la cartella di scambio dei flussi CBI.");
        var r = await BerpTabelle.SalvaGenerico(db, "berp.Connettori", corpo, id);
        if (B.Bo(corpo, "bancaPrincipale") == true)
        {
            using var c = await db.ApriAsync();
            await c.ExecuteAsync("UPDATE berp.Connettori SET bancaPrincipale = 0 WHERE id <> @id", new { id });
        }
        return r;
    });

    static async Task<int> BancaConnettore(Db db, int id)
    {
        using var c = await db.ApriAsync();
        return await c.ExecuteScalarAsync<int?>("SELECT bancaId FROM berp.Connettori WHERE id = @id", new { id }) ?? throw new ErroreBerp("Connettore inesistente.");
    }

    /// <summary>Carica i movimenti di un flusso CBI nell'estratto della banca del connettore, saltando quelli già presenti.</summary>
    public static async Task<object> ImportaCbiAsync(Db db, int connettoreId, string testo, string? nomeFile, string origine, string utente)
    {
        var banca = await BancaConnettore(db, connettoreId);
        var e = Cbi.Leggi(testo);
        var chiavi = Cbi.Chiavi(e);
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        var presenti = (await c.QueryAsync<string>("SELECT chiave FROM berp.Estratto WHERE bancaId = @banca AND chiave IS NOT NULL", new { banca }, tx)).ToHashSet();
        var prossimo = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(id), 0) + 1 FROM berp.Estratto WITH (UPDLOCK, HOLDLOCK)", transaction: tx);
        int importati = 0, duplicati = 0;
        for (var i = 0; i < e.Movimenti.Count; i++)
        {
            if (presenti.Contains(chiavi[i])) { duplicati++; continue; }
            var m = e.Movimenti[i];
            await c.ExecuteAsync(@"INSERT INTO berp.Estratto (id, bancaId, dataOperazione, dataValuta, descrizione, importo, stato, causaleAbi, chiave)
                VALUES (@id, @banca, @dop, @dval, @descr, @imp, 'N', @abi, @chiave)",
                new { id = prossimo++, banca, dop = m.DataOperazione, dval = m.DataValuta, descr = m.Descrizione, imp = m.Importo, abi = m.CausaleAbi, chiave = chiavi[i] }, tx);
            presenti.Add(chiavi[i]);
            importati++;
        }
        var avvisi = new List<string>(e.Errori);
        if (e.Squadratura is { } sq && Math.Abs(sq) >= 0.01m)
            avvisi.Insert(0, $"Il saldo finale dichiarato dalla banca non quadra con saldo iniziale + movimenti (differenza {sq:0.00}).");
        var esito = e.Movimenti.Count == 0 && e.Errori.Count > 0 ? "ERRORE" : avvisi.Count > 0 ? "AVVISO" : "OK";
        var log = new
        {
            connettoreId, dataOra = DateTime.Now, origine, nomeFile, formato = e.Formato, movimenti = e.Movimenti.Count, importati, duplicati,
            entrate = e.Entrate, uscite = e.Uscite, saldoIniziale = e.SaldoIniziale, saldoFinale = e.SaldoFinale, squadratura = e.Squadratura,
            esito, messaggio = avvisi.Count > 0 ? string.Join(" | ", avvisi.Take(20)) : null, utente,
        };
        var logId = await c.ExecuteScalarAsync<int>(@"INSERT INTO berp.ConnettoriLog (connettoreId, dataOra, origine, nomeFile, formato, movimenti, importati, duplicati, entrate, uscite,
                saldoIniziale, saldoFinale, squadratura, esito, messaggio, utente) OUTPUT INSERTED.id
            VALUES (@connettoreId, @dataOra, @origine, @nomeFile, @formato, @movimenti, @importati, @duplicati, @entrate, @uscite, @saldoIniziale, @saldoFinale, @squadratura, @esito, @messaggio, @utente)", log, tx);
        await c.ExecuteAsync("UPDATE berp.Connettori SET ultimaEsecuzione = @dataOra, ultimoEsito = @esito WHERE id = @connettoreId", log, tx);
        tx.Commit();
        return new
        {
            id = logId, log.connettoreId, dataOra = log.dataOra.ToString("yyyy-MM-ddTHH:mm:ss"), log.origine, log.nomeFile, log.formato, log.movimenti, log.importati, log.duplicati,
            log.entrate, log.uscite, log.saldoIniziale, log.saldoFinale, log.squadratura, log.esito, log.messaggio, log.utente
        };
    }
}
