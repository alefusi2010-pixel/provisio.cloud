/* =====================================================================
   Scoperto di c/c per scenario (prospetto.Scenari.fidoCC).
   Con un valore > 0 gli interessi su c/c (voce INT_CC) calano man mano che la cassa copre lo scoperto:
   nell'anno base lo scoperto è usato per intero. NULL = nessuno scoperto (calcolo di prima).
   Idempotente: aggiunge la colonna solo se manca. Nessun dato aziendale qui.
   ===================================================================== */

IF COL_LENGTH(N'prospetto.Scenari', N'fidoCC') IS NULL
    ALTER TABLE prospetto.Scenari ADD fidoCC DECIMAL(18,2) NULL;
GO
