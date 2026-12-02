using System.Text.Json;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Web.Berp;

/// <summary>Registri IVA, liquidazioni periodiche, F24, ritenute.</summary>
public static class BerpIva
{
    public static void Mappa(RouteGroupBuilder api, RouteGroupBuilder scrivi)
    {
        // registro IVA: righe IVA della prima nota più il registro importato dal gestionale precedente
        api.MapGet("/iva/registro", async (string? da, string? a, int? registroId, string? tipo, Db db) => Results.Json(await B.Righe(db, @"
            DECLARE @reg VARCHAR(10) = (SELECT codice FROM berp.RegistriIva WHERE id = @registroId);
            SELECT m.id AS movimentoId, COALESCE(m.protocollo, m.numeroRegistrazione) AS protocollo, m.dataRegistrazione, COALESCE(m.dataCompetenzaIVA, m.dataRegistrazione) AS dataCompetenzaIVA,
                COALESCE(m.numeroDocumento, CAST(i.numeroDocumenti AS NVARCHAR(20)) + N' doc.') AS numeroDocumento, COALESCE(m.dataDocumento, m.dataRegistrazione) AS dataDocumento,
                COALESCE(an.ragioneSociale, m.ragioneSociale, m.descrizione) AS ragioneSociale, an.partitaIVA,
                COALESCE(i.codiceIva, CASE WHEN i.split = 1 THEN '22SP' ELSE '22' END) AS codiceIVA, ci.aliquota, ci.natura, i.tipoRegistro, i.imponibile, i.imposta, i.impostaIndetraibile
            FROM berp.MovimentiIva i JOIN berp.Movimenti m ON m.id = i.movimentoId
            LEFT JOIN berp.Anagrafiche an ON an.id = m.anagraficaId
            LEFT JOIN berp.CodiciIva ci ON ci.codice = COALESCE(i.codiceIva, CASE WHEN i.split = 1 THEN '22SP' ELSE '22' END)
            WHERE (@da IS NULL OR m.dataRegistrazione >= @da) AND (@a IS NULL OR m.dataRegistrazione <= @a)
              AND (CASE WHEN @reg IS NOT NULL THEN CASE WHEN i.registro = @reg THEN 1 ELSE 0 END ELSE CASE WHEN i.tipoRegistro = @tipo THEN 1 ELSE 0 END END) = 1
            UNION ALL
            SELECT 800000 + s.id, s.protocollo, s.dataRegistrazione, s.dataRegistrazione, s.numeroDocumento, s.dataDocumento, s.ragioneSociale, NULL,
                s.codiceIVA, s.aliquota, NULL, s.tipoRegistro, s.imponibile, s.imposta, s.impostaIndetraibile
            FROM berp.RegistroIvaStorico s
            WHERE (@da IS NULL OR s.dataRegistrazione >= @da) AND (@a IS NULL OR s.dataRegistrazione <= @a)
              AND (CASE WHEN @reg IS NOT NULL THEN CASE WHEN s.registro = @reg THEN 1 ELSE 0 END ELSE CASE WHEN s.tipoRegistro = @tipo THEN 1 ELSE 0 END END) = 1
            ORDER BY dataRegistrazione, protocollo",
            new { da = string.IsNullOrEmpty(da) ? null : da, a = string.IsNullOrEmpty(a) ? null : a, registroId, tipo = string.IsNullOrEmpty(tipo) ? "V" : tipo })));

        api.MapGet("/iva/liquidazioni", async (int? anno, Db db) =>
            Results.Json(await B.Righe(db, "SELECT * FROM berp.LiquidazioniIva WHERE anno = @a ORDER BY periodo", new { a = anno ?? B.AnnoCorrente })));
        // calcolo (anteprima) e salvataggio della liquidazione del periodo dalle righe IVA registrate
        scrivi.MapPost("/iva/liquidazioni", (JsonElement req, Db db) => B.Prova(async () =>
        {
            var anno = B.I(req, "anno") ?? B.AnnoCorrente;
            var periodo = B.I(req, "periodo") ?? throw new ErroreBerp("Periodo mancante.");
            using var c = await db.ApriAsync();
            var trimestrale = await c.ExecuteScalarAsync<string?>("SELECT JSON_VALUE(dati, '$.periodicitaIVA') FROM berp.Parametri WHERE id = 1") == "T";
            var inizio = trimestrale ? new DateTime(anno, (periodo - 1) * 3 + 1, 1) : new DateTime(anno, periodo, 1);
            var fine = inizio.AddMonths(trimestrale ? 3 : 1).AddDays(-1);
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.LiquidazioniIva WHERE anno = @anno AND periodo = @periodo AND definitiva = 1", new { anno, periodo }) > 0)
                throw new ErroreBerp("La liquidazione del periodo è già definitiva.");
            var t = await c.QueryFirstAsync<(decimal att, decimal pas, decimal esig, decimal detr)>(@"SELECT
                COALESCE(SUM(CASE WHEN i.tipoRegistro = 'V' THEN i.imponibile END), 0), COALESCE(SUM(CASE WHEN i.tipoRegistro = 'A' THEN i.imponibile END), 0),
                COALESCE(SUM(CASE WHEN i.tipoRegistro = 'V' AND COALESCE(ci.tipo, '') <> 'SP' AND i.split = 0 THEN i.imposta END), 0)
                  + COALESCE(SUM(CASE WHEN i.tipoRegistro = 'A' AND (ci.tipo = 'RC' OR i.reverseCharge = 1) THEN i.imposta END), 0),
                COALESCE(SUM(CASE WHEN i.tipoRegistro = 'A' THEN i.imposta - i.impostaIndetraibile END), 0)
                FROM berp.MovimentiIva i JOIN berp.Movimenti m ON m.id = i.movimentoId LEFT JOIN berp.CodiciIva ci ON ci.codice = i.codiceIva
                WHERE COALESCE(m.dataCompetenzaIVA, m.dataRegistrazione) BETWEEN @inizio AND @fine", new { inizio, fine });
            var prec = await c.QueryFirstOrDefaultAsync<(decimal daVersare, decimal aCredito)>(@"SELECT TOP 1 importoDaVersare, importoACredito FROM berp.LiquidazioniIva
                WHERE anno = @anno AND periodo < @periodo ORDER BY periodo DESC", new { anno, periodo });
            var dovuta = B.R2(t.esig - t.detr);
            var debitoPrec = prec.daVersare is > 0 and < 25.82m ? prec.daVersare : 0;   // sotto 25,82 € si riporta al periodo dopo
            var creditoPrec = prec.aCredito;
            var credAnnoPrec = B.D(req, "creditoAnnoPrecedente"); var credImposta = B.D(req, "creditiImposta"); var acconto = B.D(req, "acconto");
            var interessi = trimestrale ? B.R2(Math.Max(0, dovuta) * 0.01m) : 0;
            var saldo = B.R2(dovuta + debitoPrec - creditoPrec - credAnnoPrec - credImposta - acconto + interessi);
            var liq = new
            {
                anno, periodo, periodicita = trimestrale ? "T" : "M", dataInizio = inizio, dataFine = fine,
                totOperazioniAttive = B.R2(t.att), totOperazioniPassive = B.R2(t.pas), ivaEsigibile = B.R2(t.esig), ivaDetratta = B.R2(t.detr), ivaDovuta = dovuta,
                debitoPrecedente = debitoPrec, creditoPrecedente = creditoPrec, creditoAnnoPrecedente = credAnnoPrec, creditiImposta = credImposta, interessi, acconto,
                importoDaVersare = saldo > 0 ? saldo : 0, importoACredito = saldo < 0 ? -saldo : 0, definitiva = B.Bo(req, "salva") == true,
            };
            if (B.Bo(req, "salva") == true)
                await c.ExecuteAsync(@"MERGE berp.LiquidazioniIva AS t USING (SELECT @anno AS anno, @periodo AS periodo) AS s ON t.anno = s.anno AND t.periodo = s.periodo
                    WHEN MATCHED THEN UPDATE SET periodicita = @periodicita, dataInizio = @dataInizio, dataFine = @dataFine, totOperazioniAttive = @totOperazioniAttive,
                        totOperazioniPassive = @totOperazioniPassive, ivaEsigibile = @ivaEsigibile, ivaDetratta = @ivaDetratta, ivaDovuta = @ivaDovuta, debitoPrecedente = @debitoPrecedente,
                        creditoPrecedente = @creditoPrecedente, creditoAnnoPrecedente = @creditoAnnoPrecedente, creditiImposta = @creditiImposta, interessi = @interessi, acconto = @acconto,
                        importoDaVersare = @importoDaVersare, importoACredito = @importoACredito, definitiva = 1
                    WHEN NOT MATCHED THEN INSERT (anno, periodo, periodicita, dataInizio, dataFine, totOperazioniAttive, totOperazioniPassive, ivaEsigibile, ivaDetratta, ivaDovuta,
                        debitoPrecedente, creditoPrecedente, creditoAnnoPrecedente, creditiImposta, interessi, acconto, importoDaVersare, importoACredito, definitiva)
                    VALUES (@anno, @periodo, @periodicita, @dataInizio, @dataFine, @totOperazioniAttive, @totOperazioniPassive, @ivaEsigibile, @ivaDetratta, @ivaDovuta,
                        @debitoPrecedente, @creditoPrecedente, @creditoAnnoPrecedente, @creditiImposta, @interessi, @acconto, @importoDaVersare, @importoACredito, 1);", liq);
            return Results.Json(liq);
        }));
        api.MapGet("/iva/lipe", () => B.Errore("Il file della LIPE non è ancora disponibile su Previsio."));

        api.MapGet("/f24", async (int? anno, Db db) => Results.Json(await B.Righe(db, "SELECT * FROM berp.F24 WHERE YEAR(dataScadenza) = @a ORDER BY dataScadenza", new { a = anno ?? B.AnnoCorrente }, "righe")));
        api.MapGet("/ritenute", () => Results.Json(Array.Empty<object>()));
        api.MapGet("/ritenute/cu", () => Results.Json(Array.Empty<object>()));
        scrivi.MapPost("/ritenute/f24", () => B.Errore("Non ci sono ritenute registrate da versare."));
    }
}
