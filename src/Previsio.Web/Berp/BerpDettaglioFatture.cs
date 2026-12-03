using System.Data;
using System.Text;
using Dapper;
using Previsio.Core.Berp;
using Previsio.Core.Data;

namespace Previsio.Web.Berp;

/// <summary>
/// Dettaglio fatture passive: caricamento delle fatture dei fornitori (XML FatturaPA, .p7m, .zip) con le righe di dettaglio,
/// tabelle berp.FattureFornitori*. Le stesse righe si vedono anche nella scheda della fattura in «Fatture passive SDI».
/// Niente cancellazioni: una fattura già caricata viene saltata.
/// </summary>
public static class BerpDettaglioFatture
{
    /// <summary>Condizione SQL che lega una fattura caricata (alias ff) a una fattura passiva SDI (alias fp).</summary>
    const string Abbina = @"(ff.fatturaPassivaId = fp.id OR (ff.fatturaPassivaId IS NULL AND fp.numero = ff.numero AND fp.data = ff.data
        AND (fp.partitaIVAFornitore = ff.partitaIVAFornitore OR fp.partitaIVAFornitore = ff.idFiscaleFornitore)))";

    public static void Mappa(RouteGroupBuilder api, RouteGroupBuilder scrivi)
    {
        api.MapGet("/dettaglio-fatture-passive", async (int? anno, string? testo, Db db) => Results.Json(await B.Righe(db, $@"
            SELECT ff.id, ff.nomeFile, ff.idFiscaleFornitore, ff.partitaIVAFornitore, ff.denominazioneFornitore, ff.fornitoreId, ff.tipoDocumento, ff.divisa,
                ff.numero, ff.data, ff.imponibile, ff.imposta, ff.totale, ff.ritenutaImporto, ff.nRighe, ff.caricataDa, ff.caricataIl,
                sdi.id AS fatturaPassivaId, sdi.stato AS statoSdi
            FROM berp.FattureFornitori ff
            OUTER APPLY (SELECT TOP (1) fp.id, fp.stato FROM berp.FatturePassive fp WHERE {Abbina} ORDER BY fp.id) sdi
            WHERE (@anno IS NULL OR YEAR(ff.data) = @anno)
              AND (@testo IS NULL OR ff.denominazioneFornitore LIKE '%' + @testo + '%' OR ff.numero LIKE '%' + @testo + '%'
                   OR ff.partitaIVAFornitore LIKE @testo + '%'
                   OR EXISTS (SELECT 1 FROM berp.FattureFornitoriRighe r WHERE r.fatturaId = ff.id AND r.descrizione LIKE '%' + @testo + '%'))
            ORDER BY ff.data DESC, ff.id DESC", new { anno, testo = string.IsNullOrWhiteSpace(testo) ? null : testo.Trim() })));

        api.MapGet("/dettaglio-fatture-passive/{id:int}", async (int id, Db db) =>
        {
            var f = await B.Riga(db, $@"SELECT ff.id, ff.nomeFile, ff.idFiscaleFornitore, ff.partitaIVAFornitore, ff.codiceFiscaleFornitore, ff.denominazioneFornitore,
                    ff.indirizzoFornitore, ff.fornitoreId, ff.idFiscaleCliente, ff.denominazioneCliente, ff.tipoDocumento, ff.divisa, ff.numero, ff.data,
                    ff.imponibile, ff.imposta, ff.totale, ff.ritenutaImporto, ff.importoBollo, ff.causale, ff.nRighe, ff.caricataDa, ff.caricataIl,
                    sdi.id AS fatturaPassivaId, sdi.stato AS statoSdi
                FROM berp.FattureFornitori ff
                OUTER APPLY (SELECT TOP (1) fp.id, fp.stato FROM berp.FatturePassive fp WHERE {Abbina} ORDER BY fp.id) sdi
                WHERE ff.id = @id", new { id });
            if (f is null) return Results.NotFound();
            await AggiungiDettaglioAsync(db, f, id);
            return Results.Json(f);
        });

        api.MapGet("/dettaglio-fatture-passive/{id:int}/xml", async (int id, Db db) =>
        {
            using var c = await db.ApriAsync();
            var x = await c.QueryFirstOrDefaultAsync<(string? nomeFile, string? xml, string numero)>("SELECT nomeFile, xml, numero FROM berp.FattureFornitori WHERE id = @id", new { id });
            return x.xml is null ? Results.NotFound() : FileXml(x.xml, x.nomeFile, x.numero);
        });

        // XML della fattura nella pagina «Fatture passive SDI»: quello salvato con la fattura o, se manca, quello caricato qui
        api.MapGet("/fatture-passive/{id:int}/xml", async (int id, Db db) =>
        {
            using var c = await db.ApriAsync();
            var x = await c.QueryFirstOrDefaultAsync<(string? nomeFile, string? xml, string? numero)>("SELECT nomeFile, xml, numero FROM berp.FatturePassive WHERE id = @id", new { id });
            if (x.xml is null)
                x = await c.QueryFirstOrDefaultAsync<(string? nomeFile, string? xml, string? numero)>($@"SELECT TOP (1) ff.nomeFile, ff.xml, ff.numero
                    FROM berp.FattureFornitori ff JOIN berp.FatturePassive fp ON {Abbina} WHERE fp.id = @id ORDER BY ff.id", new { id });
            return x.xml is null ? B.Errore("Per questa fattura non c'è l'XML: caricalo in «Dettaglio fatture passive».") : FileXml(x.xml, x.nomeFile, x.numero ?? id.ToString());
        });

        scrivi.MapPost("/dettaglio-fatture-passive/carica", async (HttpContext ctx, Db db) =>
        {
            if (!ctx.Request.HasFormContentType) return B.Errore("Nessun file ricevuto.");
            var form = await ctx.Request.ReadFormAsync();
            if (form.Files.Count == 0) return B.Errore("Nessun file ricevuto.");
            var utente = Accesso.Utente(ctx);
            var caricate = new List<object>();
            var giaPresenti = new List<string>();
            var errori = new List<string>();
            var avvisi = new List<string>();
            foreach (var file in form.Files)
            {
                var ms = new MemoryStream();
                await file.CopyToAsync(ms);
                var esito = FatturaPA.Leggi(file.FileName, ms.ToArray());
                errori.AddRange(esito.Errori);
                foreach (var f in esito.Fatture)
                {
                    var nome = $"{f.DenominazioneFornitore} n. {f.Numero} del {f.Data:dd/MM/yyyy}";
                    try
                    {
                        var r = await SalvaAsync(db, f, utente);
                        if (r is null) { giaPresenti.Add(nome); continue; }
                        caricate.Add(new { id = r.Value.id, fornitore = f.DenominazioneFornitore, numero = f.Numero, data = f.Data, totale = f.Totale, righe = f.Righe.Count, fatturaPassivaId = r.Value.sdi });
                        if (f.TotaleDichiarato is { } t && Math.Abs(t - (f.Imponibile + f.Imposta + f.Bollo)) > 0.05m && Math.Abs(t - (f.Imponibile + f.Imposta)) > 0.05m)
                            avvisi.Add($"{nome}: il totale dichiarato ({t:N2}) non corrisponde a imponibile + IVA ({f.Imponibile + f.Imposta:N2}).");
                        if (f.Righe.Count == 0) avvisi.Add($"{nome}: la fattura non ha righe di dettaglio.");
                    }
                    catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 2627 or 2601) { giaPresenti.Add(nome); }
                }
            }
            if (caricate.Count > 0) await Accesso.Registro(db, utente, "dettaglio fatture passive", $"{caricate.Count} fatture caricate");
            return Results.Json(new { caricate, giaPresenti, errori, avvisi });
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(200_000_000));
    }

    static IResult FileXml(string xml, string? nomeFile, string numero)
    {
        var nome = Path.GetFileName(nomeFile ?? "");
        if (string.IsNullOrEmpty(nome) || !nome.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            nome = string.IsNullOrEmpty(nome) ? $"fattura_{string.Concat(numero.Where(char.IsLetterOrDigit))}.xml"
                : nome.EndsWith(".p7m", StringComparison.OrdinalIgnoreCase) ? nome[..^4] : nome + ".xml";
        if (!nome.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) nome += ".xml";
        // l'XML è salvato come testo: si riscrive in UTF-8 e si toglie la vecchia codifica dalla dichiarazione
        var testo = System.Text.RegularExpressions.Regex.Replace(xml, @"^(﻿)?<\?xml[^>]*\?>", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        return Results.File(new UTF8Encoding(false).GetBytes(testo), "application/xml", nome);
    }

    /// <summary>Righe, riepiloghi e pagamenti di una fattura caricata, aggiunti al dizionario.</summary>
    public static async Task AggiungiDettaglioAsync(Db db, Dictionary<string, object?> f, int id)
    {
        f["righe"] = await B.Righe(db, @"SELECT numeroLinea, tipoCessionePrestazione, codiceArticolo, descrizione, quantita, unitaMisura, dataInizioPeriodo, dataFinePeriodo,
                prezzoUnitario, scontoPerc, scontoImporto, prezzoTotale, aliquotaIVA, natura, ritenuta, riferimentoAmministrazione
            FROM berp.FattureFornitoriRighe WHERE fatturaId = @id ORDER BY numeroLinea", new { id });
        f["riepiloghi"] = await B.Righe(db, "SELECT aliquota, natura, imponibile, imposta, esigibilita, riferimentoNormativo FROM berp.FattureFornitoriRiepiloghi WHERE fatturaId = @id ORDER BY id", new { id });
        f["pagamenti"] = await B.Righe(db, "SELECT condizioni, modalita, dataScadenza, importo, iban, istituto FROM berp.FattureFornitoriPagamenti WHERE fatturaId = @id ORDER BY id", new { id });
    }

    /// <summary>Dettaglio caricato per una fattura passiva SDI (null se non c'è): per la scheda in «Fatture passive SDI».</summary>
    public static async Task<Dictionary<string, object?>?> DettaglioDiPassivaAsync(Db db, int fatturaPassivaId)
    {
        var f = await B.Riga(db, $@"SELECT TOP (1) ff.id, ff.nomeFile, ff.numero, ff.data, ff.totale, ff.nRighe, ff.causale, ff.caricataIl
            FROM berp.FattureFornitori ff JOIN berp.FatturePassive fp ON {Abbina} WHERE fp.id = @fatturaPassivaId ORDER BY ff.id", new { fatturaPassivaId });
        if (f is null) return null;
        await AggiungiDettaglioAsync(db, f, (int)f["id"]!);
        return f;
    }

    /// <summary>Salva una fattura letta dall'XML. Null se c'è già (stesso fornitore, tipo, numero e data).</summary>
    static async Task<(int id, int? sdi)?> SalvaAsync(Db db, FatturaPA.Fattura f, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction(IsolationLevel.Serializable);
        var p = new { idf = f.IdFiscaleFornitore, piva = f.IdCodiceFornitore, tipo = f.TipoDocumento, numero = f.Numero, data = f.Data };
        if (await c.ExecuteScalarAsync<int?>(@"SELECT id FROM berp.FattureFornitori WITH (UPDLOCK, HOLDLOCK)
                WHERE idFiscaleFornitore = @idf AND tipoDocumento = @tipo AND numero = @numero AND data = @data", p, tx) is not null)
            return null;
        var fornitoreId = await c.ExecuteScalarAsync<int?>(@"SELECT TOP (1) id FROM berp.Anagrafiche
            WHERE tipo IN ('F', 'E') AND (partitaIVA = @piva OR partitaIVA = @idf) ORDER BY id", p, tx);
        var sdi = await c.ExecuteScalarAsync<int?>(@"SELECT TOP (1) id FROM berp.FatturePassive
            WHERE numero = @numero AND data = @data AND (partitaIVAFornitore = @piva OR partitaIVAFornitore = @idf) ORDER BY id", p, tx);
        var id = await c.ExecuteScalarAsync<int>(@"INSERT INTO berp.FattureFornitori (nomeFile, hashFile, indiceNelFile, idFiscaleFornitore, partitaIVAFornitore,
                codiceFiscaleFornitore, denominazioneFornitore, indirizzoFornitore, fornitoreId, idFiscaleCliente, denominazioneCliente, tipoDocumento, divisa,
                numero, data, imponibile, imposta, totale, ritenutaImporto, importoBollo, causale, nRighe, fatturaPassivaId, caricataDa, xml)
            OUTPUT INSERTED.id
            VALUES (@NomeFile, @Hash, @Indice, @idf, @piva, @CodiceFiscaleFornitore, @DenominazioneFornitore, @IndirizzoFornitore, @fornitoreId,
                @IdFiscaleCliente, @DenominazioneCliente, @tipo, @Divisa, @numero, @data, @Imponibile, @Imposta, @Totale, @Ritenuta, @Bollo, @Causale,
                @nRighe, @sdi, @utente, @Xml)", new
        {
            NomeFile = Taglia(f.NomeFile, 400), f.Hash, f.Indice, p.idf, p.piva, f.CodiceFiscaleFornitore, DenominazioneFornitore = Taglia(f.DenominazioneFornitore, 300),
            IndirizzoFornitore = Taglia(f.IndirizzoFornitore, 400), fornitoreId, f.IdFiscaleCliente, DenominazioneCliente = Taglia(f.DenominazioneCliente, 300),
            p.tipo, f.Divisa, p.numero, p.data, f.Imponibile, f.Imposta, f.Totale, f.Ritenuta, f.Bollo, f.Causale, nRighe = f.Righe.Count, sdi, utente, f.Xml
        }, tx);
        // numeri di linea ripetuti o mancanti (capita): allora le righe si numerano in ordine
        var righe = f.Righe.Select(r => r.NumeroLinea).Distinct().Count() == f.Righe.Count && f.Righe.All(r => r.NumeroLinea > 0)
            ? f.Righe : f.Righe.Select((r, k) => r with { NumeroLinea = k + 1 }).ToList();
        foreach (var r in righe)
            await c.ExecuteAsync(@"INSERT INTO berp.FattureFornitoriRighe (fatturaId, numeroLinea, tipoCessionePrestazione, codiceArticolo, descrizione, quantita, unitaMisura,
                    dataInizioPeriodo, dataFinePeriodo, prezzoUnitario, scontoPerc, scontoImporto, prezzoTotale, aliquotaIVA, natura, ritenuta, riferimentoAmministrazione)
                VALUES (@id, @NumeroLinea, @TipoCessionePrestazione, @CodiceArticolo, @Descrizione, @Quantita, @UnitaMisura, @DataInizioPeriodo, @DataFinePeriodo,
                    @PrezzoUnitario, @ScontoPerc, @ScontoImporto, @PrezzoTotale, @AliquotaIVA, @Natura, @Ritenuta, @RiferimentoAmministrazione)", new
            {
                id, r.NumeroLinea, r.TipoCessionePrestazione, CodiceArticolo = Taglia(r.CodiceArticolo, 200), Descrizione = Taglia(r.Descrizione, 1000), r.Quantita,
                UnitaMisura = Taglia(r.UnitaMisura, 20), r.DataInizioPeriodo, r.DataFinePeriodo, r.PrezzoUnitario, r.ScontoPerc, r.ScontoImporto, r.PrezzoTotale,
                r.AliquotaIVA, r.Natura, r.Ritenuta, RiferimentoAmministrazione = Taglia(r.RiferimentoAmministrazione, 50)
            }, tx);
        foreach (var r in f.Riepiloghi)
            await c.ExecuteAsync(@"INSERT INTO berp.FattureFornitoriRiepiloghi (fatturaId, aliquota, natura, imponibile, imposta, esigibilita, riferimentoNormativo)
                VALUES (@id, @Aliquota, @Natura, @Imponibile, @Imposta, @Esigibilita, @RiferimentoNormativo)",
                new { id, r.Aliquota, r.Natura, r.Imponibile, r.Imposta, r.Esigibilita, RiferimentoNormativo = Taglia(r.RiferimentoNormativo, 200) }, tx);
        foreach (var r in f.Pagamenti)
            await c.ExecuteAsync(@"INSERT INTO berp.FattureFornitoriPagamenti (fatturaId, condizioni, modalita, dataScadenza, importo, iban, istituto)
                VALUES (@id, @Condizioni, @Modalita, @DataScadenza, @Importo, @Iban, @Istituto)",
                new { id, r.Condizioni, r.Modalita, r.DataScadenza, r.Importo, Iban = Taglia(r.Iban, 34), Istituto = Taglia(r.Istituto, 200) }, tx);
        tx.Commit();
        return (id, sdi);
    }

    static string? Taglia(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
