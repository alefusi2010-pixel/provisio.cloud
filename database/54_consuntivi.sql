/* =====================================================================
   Andamento reale del prospetto: importi effettivi per voce, cumulati dall'inizio dell'anno fino a una data.
   Servono a confrontare il reale con il target dell'anno (scenario del prospetto) e con l'atteso alla data.
   Idempotente: crea solo ciò che manca. Nessun dato aziendale qui. Un importo tolto resta come riga NULL.
   ===================================================================== */

IF SCHEMA_ID(N'prospetto') IS NULL EXEC(N'CREATE SCHEMA prospetto AUTHORIZATION dbo');
GO

/* data: data della rilevazione (importi dal 1° gennaio dello stesso anno a questa data compresa);
   codice: prospetto.Voci.codice (solo voci non aggregate); importo IVA inclusa: positivo per incassi e uscite operative,
   con il segno per la gestione straordinaria (+ entrata, − uscita). */
IF OBJECT_ID(N'prospetto.Consuntivi') IS NULL
CREATE TABLE prospetto.Consuntivi (
    data           DATE           NOT NULL,
    codice         VARCHAR(30)    NOT NULL,
    importo        DECIMAL(18,2)  NULL,
    aggiornatoIl   DATETIME2(0)   NOT NULL CONSTRAINT DF_Consuntivi_Agg DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa   NVARCHAR(100)  NULL,
    CONSTRAINT PK_Consuntivi PRIMARY KEY (data, codice)
);
GO
