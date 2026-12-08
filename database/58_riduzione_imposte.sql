/* =====================================================================
   Voce «Riduzione imposte» (RIDIMP) del prospetto: uscite operative, importo in euro per anno
   (positivo = minori imposte pagate), inserito a mano anno per anno. Nel business plan si toglie
   dalle imposte dell'anno. La riduzione dell'anno di partenza sta nel bilancio di partenza (CE.RID).
   Idempotente: aggiunge la voce solo se il prospetto ha già le voci e RIDIMP manca. Nessun dato aziendale qui.
   ===================================================================== */

IF EXISTS (SELECT 1 FROM prospetto.Voci) AND NOT EXISTS (SELECT 1 FROM prospetto.Voci WHERE codice = 'RIDIMP')
    INSERT INTO prospetto.Voci (codice, nome, sezione, tipo, padre, ordine, valoreBase, formulaOrigine, daVerificare)
    SELECT 'RIDIMP', N'Riduzione imposte', 'USC', 'punt', NULL,
           COALESCE((SELECT ordine + 5 FROM prospetto.Voci WHERE codice = 'ERA'),
                    (SELECT MAX(ordine) + 5 FROM prospetto.Voci WHERE sezione = 'USC')),
           0, N'importo in euro per anno, positivo = minori imposte', 0;
GO
