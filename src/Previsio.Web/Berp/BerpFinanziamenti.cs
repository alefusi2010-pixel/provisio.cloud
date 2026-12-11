using System.Text.Json;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Web.Berp;

/// <summary>
/// Finanziamenti e mutui: stock di debito a inizio anno, variazioni (rate, erogazioni, estinzioni, rettifiche) con la
/// registrazione contabile, piano delle rate 2026–2030 collegato ai contratti. Stessa logica dell'anteprima di BERP.
/// </summary>
public static class BerpFinanziamenti
{
    static readonly Dictionary<string, string> NomiTipo = new() { ["RATA"] = "Rata", ["EROGAZIONE"] = "Erogazione", ["ESTINZIONE"] = "Estinzione anticipata", ["RETTIFICA"] = "Rettifica" };

    public static void Mappa(RouteGroupBuilder api, RouteGroupBuilder scrivi)
    {
        api.MapGet("/finanziamenti", async (int? anno, Db db) => Results.Json(await ElencoAsync(db, anno ?? B.AnnoCorrente)));
        api.MapGet("/finanziamenti/piano", async (int? anno, Db db) => Results.Json(await PianoAsync(db, anno ?? B.AnnoCorrente)));
        api.MapGet("/finanziamenti/{id:int}/variazioni", async (int id, int? anno, Db db) => Results.Json(await B.Righe(db, @"
            SELECT v.*, m.numeroRegistrazione FROM berp.FinanziamentiVariazioni v LEFT JOIN berp.Movimenti m ON m.id = v.movimentoId
            WHERE v.finanziamentoId = @id AND YEAR(v.data) = @anno ORDER BY v.data, v.id", new { id, anno = anno ?? B.AnnoCorrente })));
        api.MapGet("/finanziamenti/movimenti-banca", async (int contoBancaId, decimal importo, string data, Db db) =>
        {
            if (!DateTime.TryParse(data, out var d)) return Results.Json(Array.Empty<object>());
            return Results.Json(await B.Righe(db, @"SELECT TOP (20) e.id, e.bancaId, e.dataOperazione, e.dataValuta, e.descrizione, e.importo, e.stato, e.classe, e.controparte
                FROM berp.Estratto e JOIN berp.Banche b ON b.id = e.bancaId
                WHERE b.contoId = @contoBancaId AND e.stato = 'N' AND ABS(ABS(e.importo) - @imp) <= 0.01 AND ABS(DATEDIFF(DAY, e.dataOperazione, @d)) <= 15
                ORDER BY ABS(DATEDIFF(DAY, e.dataOperazione, @d))", new { contoBancaId, imp = Math.Abs(importo), d }));
        });

        scrivi.MapPut("/finanziamenti/stock", (JsonElement req, Db db) => B.Prova(async () =>
        {
            var anno = B.I(req, "anno") ?? throw new ErroreBerp("Anno mancante.");
            using var c = await db.ApriAsync();
            if (req.TryGetProperty("righe", out var righe) && righe.ValueKind == JsonValueKind.Array)
                foreach (var r in righe.EnumerateArray())
                    await c.ExecuteAsync(@"MERGE berp.FinanziamentiStock AS t USING (SELECT @f AS finanziamentoId, @anno AS anno) AS s
                        ON t.finanziamentoId = s.finanziamentoId AND t.anno = s.anno
                        WHEN MATCHED THEN UPDATE SET stock = @stock, nota = @nota
                        WHEN NOT MATCHED THEN INSERT (finanziamentoId, anno, stock, nota) VALUES (@f, @anno, @stock, @nota);",
                        new { f = B.I(r, "finanziamentoId"), anno, stock = B.R2(B.D(r, "debitoIniziale")), nota = B.S(r, "note") });
            return Results.Json(new { });
        }));
        scrivi.MapPut("/finanziamenti/piano/collega", (JsonElement req, Db db) => B.Prova(async () =>
        {
            var rif = B.S(req, "riferimento") ?? throw new ErroreBerp("Piano delle rate inesistente.");
            var fid = B.I(req, "finanziamentoId");
            using var c = await db.ApriAsync();
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.FinanziamentiPiano WHERE rif = @rif", new { rif }) == 0) throw new ErroreBerp("Piano delle rate inesistente.");
            if (fid is not null)
            {
                if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.Finanziamenti WHERE id = @fid", new { fid }) == 0) throw new ErroreBerp("Finanziamento inesistente.");
                var altro = await c.ExecuteScalarAsync<string?>("SELECT TOP 1 rif FROM berp.FinanziamentiPiano WHERE finanziamentoId = @fid AND rif <> @rif", new { fid, rif });
                if (altro is not null) throw new ErroreBerp($"Il finanziamento è già collegato al piano {altro}: scollegatelo prima.");
            }
            await c.ExecuteAsync("UPDATE berp.FinanziamentiPiano SET finanziamentoId = @fid, fonte = REPLACE(fonte, N' (abbinamento probabile)', N'') WHERE rif = @rif", new { fid, rif });
            return Results.Json(new { });
        }));
        scrivi.MapPost("/finanziamenti", (JsonElement f, Db db) => B.Prova(async () =>
        {
            if (string.IsNullOrWhiteSpace(B.S(f, "codice")) || string.IsNullOrWhiteSpace(B.S(f, "descrizione")) || B.I(f, "contoDebitoId") is null)
                throw new ErroreBerp("Codice, descrizione e conto di debito sono obbligatori.");
            using (var c = await db.ApriAsync())
                if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.Finanziamenti WHERE contoDebitoId = @k", new { k = B.I(f, "contoDebitoId") }) > 0)
                    throw new ErroreBerp("Il conto di debito è già usato da un altro finanziamento: ogni finanziamento ha il proprio conto.");
            return await BerpTabelle.SalvaGenerico(db, "berp.Finanziamenti", f, null);
        }));
        scrivi.MapPut("/finanziamenti/{id:int}", (int id, JsonElement f, Db db) => B.Prova(async () =>
        {
            using (var c = await db.ApriAsync())
                if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.Finanziamenti WHERE contoDebitoId = @k AND id <> @id", new { k = B.I(f, "contoDebitoId"), id }) > 0)
                    throw new ErroreBerp("Il conto di debito è già usato da un altro finanziamento.");
            return await BerpTabelle.SalvaGenerico(db, "berp.Finanziamenti", f, id);
        }));
        scrivi.MapDelete("/finanziamenti/{id:int}", (int id, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.FinanziamentiVariazioni WHERE finanziamentoId = @id", new { id }) > 0)
                throw new ErroreBerp("Il finanziamento ha variazioni registrate: si può solo disattivare.");
            await c.ExecuteAsync("DELETE FROM berp.Finanziamenti WHERE id = @id", new { id });
            return Results.Json(new { });
        }));
        scrivi.MapPost("/finanziamenti/{id:int}/anteprima", (int id, JsonElement v, Db db) => B.Prova(async () =>
        {
            var (fin, conti) = await ContestoAsync(db, id);
            var s = Scrittura(fin, v, conti, await ContoSpeseAsync(db));
            return Results.Json(new { s.descrizione, causale = s.causale, righe = s.righe.Select(r => new { r.contoId, r.descrizione, r.dare, r.avere, conto = $"{conti.GetValueOrDefault(r.contoId).codice} {conti.GetValueOrDefault(r.contoId).descrizione}" }) });
        }));
        scrivi.MapPost("/finanziamenti/{id:int}/variazioni", (int id, JsonElement v, HttpContext ctx, Db db) => B.Prova(async () =>
        {
            var (fin, conti) = await ContestoAsync(db, id);
            var s = Scrittura(fin, v, conti, await ContoSpeseAsync(db));
            var data = B.S(v, "data") ?? throw new ErroreBerp("Indicare la data.");
            using var c0 = await db.ApriAsync();
            var causaleId = await c0.ExecuteScalarAsync<int?>("SELECT id FROM berp.Causali WHERE codice = @c", new { c = s.causale }) ?? throw new ErroreBerp($"Manca la causale {s.causale}.");
            var mov = JsonSerializer.SerializeToElement(new
            {
                dataRegistrazione = data, causaleId, s.descrizione, origine = "FIN",
                righe = s.righe.Select(r => new { r.contoId, r.dare, r.avere, r.descrizione })
            });
            var movimentoId = await BerpContabilita.RegistraAsync(db, mov, Accesso.Utente(ctx));
            var vid = await c0.ExecuteScalarAsync<int>(@"INSERT INTO berp.FinanziamentiVariazioni (finanziamentoId, data, tipo, quotaCapitale, quotaInteressi, spese, contoBancaId,
                    contoContropartitaId, descrizione, movimentoId, estrattoContoId, origine) OUTPUT INSERTED.id
                VALUES (@id, @data, @tipo, @cap, @int, @spese, @banca, @contro, @descr, @movimentoId, @estratto, 'BERP')",
                new { id, data, tipo = B.S(v, "tipo"), cap = B.R2(B.D(v, "quotaCapitale")), @int = B.R2(B.D(v, "quotaInteressi")), spese = B.R2(B.D(v, "spese")),
                      banca = B.I(v, "contoBancaId") ?? fin.contoBancaId, contro = B.I(v, "contoContropartitaId"), descr = s.descrizione, movimentoId, estratto = B.I(v, "estrattoContoId") });
            if (B.I(v, "estrattoContoId") is { } eid)
                await c0.ExecuteAsync("UPDATE berp.Estratto SET stato = 'R', movimentoFin = @movimentoId WHERE id = @eid", new { eid, movimentoId });
            var numero = await c0.ExecuteScalarAsync<int>("SELECT numeroRegistrazione FROM berp.Movimenti WHERE id = @movimentoId", new { movimentoId });
            return Results.Json(new { variazioneId = vid, movimentoId, numeroRegistrazione = numero });
        }));
        scrivi.MapDelete("/finanziamenti/variazioni/{id:int}", (int id, Db db) => B.Prova(async () =>
        {
            using var c = await db.ApriAsync();
            var v = await c.QueryFirstOrDefaultAsync<(int id, string origine, int? movimentoId)>("SELECT id, origine, movimentoId FROM berp.FinanziamentiVariazioni WHERE id = @id", new { id });
            if (v.id == 0) throw new ErroreBerp("Variazione inesistente.");
            if (v.origine != "BERP") throw new ErroreBerp("Variazione importata dal giornale Sysdat: si corregge con una rettifica.");
            using var tx = c.BeginTransaction();
            await c.ExecuteAsync("UPDATE berp.Estratto SET stato = 'N', movimentoFin = NULL WHERE movimentoFin = @m", new { m = v.movimentoId }, tx);
            await c.ExecuteAsync("DELETE FROM berp.FinanziamentiVariazioni WHERE id = @id", new { id }, tx);
            if (v.movimentoId is { } m)
            {
                await c.ExecuteAsync("DELETE FROM berp.MovimentiIva WHERE movimentoId = @m; DELETE FROM berp.MovimentiRighe WHERE movimentoId = @m; DELETE FROM berp.Movimenti WHERE id = @m AND origine = 'FIN';", new { m }, tx);
            }
            tx.Commit();
            return Results.Json(new { });
        }));
    }

    public sealed record Fin(int id, string codice, string descrizione, int contoDebitoId, int? contoBancaId, int? contoInteressiId, int? contoSpeseId);
    public sealed record RigaScrittura(int contoId, string descrizione, decimal dare, decimal avere);
    public sealed record Scrittura_(string descrizione, string causale, List<RigaScrittura> righe);

    static async Task<(Fin, Dictionary<int, (string codice, string descrizione)>)> ContestoAsync(Db db, int id)
    {
        using var c = await db.ApriAsync();
        var f = await c.QueryFirstOrDefaultAsync<Fin>("SELECT id, codice, descrizione, contoDebitoId, contoBancaId, contoInteressiId, contoSpeseId FROM berp.Finanziamenti WHERE id = @id", new { id })
                ?? throw new ErroreBerp("Finanziamento inesistente.");
        var conti = (await c.QueryAsync<(int id, string codice, string descrizione)>("SELECT id, codice, descrizione FROM berp.Conti")).ToDictionary(x => x.id, x => (x.codice, x.descrizione));
        return (f, conti);
    }

    static async Task<int?> ContoSpeseAsync(Db db)
    {
        using var c = await db.ApriAsync();
        var j = await c.ExecuteScalarAsync<string?>("SELECT dati FROM berp.Parametri WHERE id = 1");
        if (j is null) return null;
        using var d = JsonDocument.Parse(j);
        return B.I(d.RootElement, "contoSpeseBancarieId");
    }

    /// <summary>Scrittura contabile di una variazione del finanziamento (come nell'anteprima di BERP).</summary>
    public static Scrittura_ Scrittura(Fin o, JsonElement i, Dictionary<int, (string codice, string descrizione)> conti, int? contoSpeseDefault)
    {
        var tipo = B.S(i, "tipo") ?? "";
        var a = B.R2(B.D(i, "quotaCapitale")); var n = B.R2(B.D(i, "quotaInteressi")); var e = B.R2(B.D(i, "spese"));
        if (!NomiTipo.ContainsKey(tipo)) throw new ErroreBerp("Tipo di variazione non valido.");
        if (tipo != "RETTIFICA" && a < 0) throw new ErroreBerp("La quota capitale non può essere negativa.");
        if (a == 0 && n == 0 && e == 0) throw new ErroreBerp("Indicare almeno un importo.");
        var banca = B.I(i, "contoBancaId") ?? o.contoBancaId;
        var spese = o.contoSpeseId ?? contoSpeseDefault;
        static int Serve(int? id, string nome) => id ?? throw new ErroreBerp($"Indicare il conto {nome}.");
        var descr = B.S(i, "descrizione") is { Length: > 0 } d ? d.Trim() : $"{NomiTipo[tipo]} {o.descrizione}";
        var righe = new List<RigaScrittura>();
        void Dare(int conto, decimal v, string ds) => righe.Add(new(conto, ds, v, 0));
        void Avere(int conto, decimal v, string ds) => righe.Add(new(conto, ds, 0, v));
        if (tipo is "RATA" or "ESTINZIONE")
        {
            if (a != 0) Dare(o.contoDebitoId, a, "Quota capitale");
            if (n != 0) Dare(Serve(o.contoInteressiId, "degli interessi passivi"), n, "Quota interessi");
            if (e != 0) Dare(Serve(spese, "delle spese"), e, "Spese");
            Avere(Serve(banca, "banca"), B.R2(a + n + e), descr);
        }
        else if (tipo == "EROGAZIONE")
        {
            if (a <= 0) throw new ErroreBerp("Indicare l'importo erogato (quota capitale).");
            if (n + e > a) throw new ErroreBerp("Interessi e spese trattenuti superano l'importo erogato.");
            if (a - n - e > 0) Dare(Serve(banca, "banca"), B.R2(a - n - e), "Netto accreditato");
            if (n != 0) Dare(Serve(o.contoInteressiId, "degli interessi passivi"), n, "Interessi trattenuti");
            if (e != 0) Dare(Serve(spese, "delle spese"), e, "Spese di istruttoria");
            Avere(o.contoDebitoId, a, "Erogazione");
        }
        else
        {
            if (a == 0) throw new ErroreBerp("Indicare l'importo della rettifica.");
            var contro = Serve(B.I(i, "contoContropartitaId"), "di contropartita");
            if (a > 0) { Dare(contro, a, descr); Avere(o.contoDebitoId, a, "Aumento del debito"); }
            else { Dare(o.contoDebitoId, -a, "Riduzione del debito"); Avere(contro, -a, descr); }
        }
        return new(descr, tipo == "EROGAZIONE" ? "FINE" : tipo == "RETTIFICA" ? "FINV" : "FINR", righe);
    }

    static async Task<object> ElencoAsync(Db db, int anno)
    {
        using var c = await db.ApriAsync();
        var fin = (await c.QueryAsync("SELECT f.*, k.codice AS codiceConto, k.descrizione AS descrizioneConto FROM berp.Finanziamenti f LEFT JOIN berp.Conti k ON k.id = f.contoDebitoId ORDER BY f.id")).Cast<IDictionary<string, object?>>().ToList();
        var variazioni = (await c.QueryAsync<(int finanziamentoId, DateTime data, string tipo, decimal quotaCapitale, decimal quotaInteressi, decimal spese)>(
            "SELECT finanziamentoId, data, tipo, quotaCapitale, quotaInteressi, spese FROM berp.FinanziamentiVariazioni WHERE YEAR(data) IN (@anno, @prec)", new { anno, prec = anno - 1 })).ToList();
        var stock = (await c.QueryAsync<(int finanziamentoId, short anno, decimal? stock, string? nota)>("SELECT finanziamentoId, anno, stock, nota FROM berp.FinanziamentiStock WHERE anno IN (@anno, @prec)", new { anno, prec = anno - 1 }))
            .ToDictionary(x => (x.finanziamentoId, (int)x.anno));
        // saldo contabile dei conti di debito nell'anno (senza chiusure) e, per l'anno prima, come proposta di stock;
        // le righe sul conto del piano precedente contano sul conto nuovo del raccordo (berp.RaccordoConti)
        var saldi = (await c.QueryAsync<(string conto, int anno, decimal saldo, decimal saldoApertura)>(@"SELECT COALESCE(rc.codiceNuovo, r.conto), m.anno, SUM(r.avere - r.dare),
                SUM(CASE WHEN m.causaleCodice = '25' THEN r.avere - r.dare ELSE 0 END)
            FROM berp.MovimentiRighe r JOIN berp.Movimenti m ON m.id = r.movimentoId LEFT JOIN berp.RaccordoConti rc ON rc.codiceVecchio = r.conto
            WHERE m.anno IN (@anno, @prec) AND COALESCE(rc.codiceNuovo, r.conto) IN (SELECT k.codice FROM berp.Finanziamenti f JOIN berp.Conti k ON k.id = f.contoDebitoId)
              AND m.causaleCodice NOT IN (SELECT codice FROM berp.Causali WHERE tipo = 'CH')
            GROUP BY COALESCE(rc.codiceNuovo, r.conto), m.anno", new { anno, prec = anno - 1 })).ToDictionary(x => (x.conto, x.anno));
        var piano = (await c.QueryAsync<(string rif, DateTime mese, decimal importo, int? finanziamentoId, string? fonte)>("SELECT rif, mese, importo, finanziamentoId, fonte FROM berp.FinanziamentiPiano")).ToList();
        var inizioRicerca = anno == DateTime.Today.Year ? new DateTime(anno, DateTime.Today.Month, 1) : new DateTime(anno, 1, 1);
        static decimal Effetto(string tipo, decimal cap) => tipo is "EROGAZIONE" or "RETTIFICA" ? cap : -cap;

        var righe = new List<Dictionary<string, object?>>();
        foreach (var f in fin)
        {
            var id = (int)f["id"]!;
            var conto = (string?)f["codiceConto"] ?? "";
            var dAnno = variazioni.Where(v => v.finanziamentoId == id && v.data.Year == anno).ToList();
            var dPrec = variazioni.Where(v => v.finanziamentoId == id && v.data.Year == anno - 1).ToList();
            decimal Somma(params string[] tipi) => B.R2(dAnno.Where(v => tipi.Contains(v.tipo)).Sum(v => v.quotaCapitale));
            decimal? stockIniziale = stock.TryGetValue((id, anno), out var st) ? st.stock : null;
            var stockNota = stock.TryGetValue((id, anno), out var st2) ? st2.nota : null;
            decimal? stockPrec = stock.TryGetValue((id, anno - 1), out var sp) ? sp.stock : null;
            var proposto = B.R2(stockPrec is { } p0 ? p0 + dPrec.Sum(v => Effetto(v.tipo, v.quotaCapitale))
                : saldi.TryGetValue((conto, anno), out var sa) && sa.saldoApertura != 0 ? sa.saldoApertura : saldi.TryGetValue((conto, anno - 1), out var sp2) ? sp2.saldo : 0);
            var erog = Somma("EROGAZIONE"); var rimb = Somma("RATA", "ESTINZIONE"); var rett = Somma("RETTIFICA");
            var r = new Dictionary<string, object?>(f);
            r.Remove("codiceConto"); r.Remove("descrizioneConto");
            r["conto"] = $"{conto} {f["descrizioneConto"]}";
            r["stockIniziale"] = stockIniziale; r["stockNota"] = stockNota; r["stockProposto"] = proposto;
            r["erogazioni"] = erog; r["rimborsi"] = rimb; r["rettifiche"] = rett;
            r["interessi"] = B.R2(dAnno.Sum(v => v.quotaInteressi)); r["spese"] = B.R2(dAnno.Sum(v => v.spese));
            r["nVariazioni"] = dAnno.Count;
            r["residuo"] = B.R2((stockIniziale ?? 0) + erog - rimb + rett);
            r["saldoContabile"] = B.R2(saldi.TryGetValue((conto, anno), out var sc) ? sc.saldo : 0);
            r["ratePianoAnno"] = 0m;
            var rate = piano.Where(p => p.finanziamentoId == id).OrderBy(p => p.mese).ToList();
            if (rate.Count > 0)
            {
                var prossima = rate.FirstOrDefault(p => p.mese >= inizioRicerca);
                r["riferimento"] = rate[0].rif;
                r["pianoDaConfermare"] = rate[0].fonte?.Contains("probabile") == true;
                r["ratePianoAnno"] = B.R2(rate.Where(p => p.mese.Year == anno).Sum(p => p.importo));
                r["prossimaRataMese"] = prossima.rif is null ? null : prossima.mese.ToString("yyyy-MM-dd");
                r["prossimaRataImporto"] = prossima.rif is null ? null : prossima.importo;
                r["finePiano"] = rate[^1].mese.ToString("yyyy-MM-dd");
            }
            if ((bool)f["attivo"]! || stockIniziale is not null || dAnno.Count > 0) righe.Add(r);
        }
        var mancanti = righe.Count(r => (bool)r["attivo"]! && r["stockIniziale"] is null);
        return new
        {
            anno, stockIndicato = righe.Count > 0 && mancanti == 0, stockMancanti = mancanti,
            pianiNonCollegati = piano.Where(p => p.finanziamentoId is null).Select(p => p.rif).Distinct().Count(), righe
        };
    }

    static async Task<object> PianoAsync(Db db, int anno)
    {
        using var c = await db.ApriAsync();
        var piano = (await c.QueryAsync<(string rif, DateTime mese, decimal importo, int? finanziamentoId, string? fonte)>("SELECT rif, mese, importo, finanziamentoId, fonte FROM berp.FinanziamentiPiano")).ToList();
        var fin = (await c.QueryAsync<(int id, string codice, string descrizione)>("SELECT id, codice, descrizione FROM berp.Finanziamenti")).ToDictionary(x => x.id);
        static int Ordine(string rif) => int.TryParse(new string(rif.Where(char.IsDigit).ToArray()), out var n) ? n : 9999;
        var piani = piano.GroupBy(p => p.rif).OrderBy(g => Ordine(g.Key)).Select(g =>
        {
            var r = g.OrderBy(p => p.mese).ToList();
            var fid = r[0].finanziamentoId;
            var mesi = new decimal?[12];
            foreach (var p in r.Where(p => p.mese.Year == anno)) mesi[p.mese.Month - 1] = B.R2((mesi[p.mese.Month - 1] ?? 0) + p.importo);
            return new
            {
                riferimento = g.Key, finanziamentoId = fid,
                finanziamento = fid is { } x && fin.TryGetValue(x, out var f) ? $"{f.codice} {f.descrizione}" : null,
                daConfermare = fid is not null && r[0].fonte?.Contains("probabile") == true, fonte = r[0].fonte,
                inizio = r[0].mese.ToString("yyyy-MM-dd"), fine = r[^1].mese.ToString("yyyy-MM-dd"), nRate = r.Count,
                totale = B.R2(r.Sum(p => p.importo)), totaleAnno = B.R2(r.Where(p => p.mese.Year == anno).Sum(p => p.importo)),
                residuoDopoAnno = B.R2(r.Where(p => p.mese.Year > anno).Sum(p => p.importo)), mesi,
            };
        }).ToList();
        var totaliMese = Enumerable.Range(0, 12).Select(m => B.R2(piani.Sum(p => p.mesi[m] ?? 0))).ToList();
        return new
        {
            anno, anni = piano.Select(p => p.mese.Year).Distinct().OrderBy(x => x), piani, totaliMese, totaleAnno = B.R2(totaliMese.Sum()),
            nonCollegati = piani.Count(p => p.finanziamentoId is null)
        };
    }
}
