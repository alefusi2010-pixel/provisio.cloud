/* =====================================================================
   Bilancio di partenza del business plan (prospetto finanziario).
   Finché la contabilità di Previsio non ha l'esercizio chiuso dell'anno prima del prospetto (es. 2026),
   le macrocategorie economiche e patrimoniali si inseriscono a mano dal cruscotto e stanno qui.
   Idempotente: crea solo ciò che manca. Nessun valore aziendale in questo script.
   Le macrocategorie tolte restano come righe con importo NULL.
   ===================================================================== */

IF SCHEMA_ID(N'prospetto') IS NULL EXEC(N'CREATE SCHEMA prospetto AUTHORIZATION dbo');
GO

/* importo: valore della macrocategoria senza segno contabile (i costi positivi), come lo si legge in bilancio;
   codice: macrocategoria CEE (vedi BilancioPartenza.Macro nel codice). */
IF OBJECT_ID(N'prospetto.BilancioManuale') IS NULL
CREATE TABLE prospetto.BilancioManuale (
    anno           SMALLINT       NOT NULL,
    codice         VARCHAR(20)    NOT NULL,
    importo        DECIMAL(18,2)  NULL,
    aggiornatoIl   DATETIME2(0)   NOT NULL CONSTRAINT DF_BilancioManuale_Agg DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa   NVARCHAR(100)  NULL,
    CONSTRAINT PK_BilancioManuale PRIMARY KEY (anno, codice)
);
GO

/* fonte del bilancio di partenza per l'anno: 'manuale' (valori qui sopra) o 'contabilita' (esercizio della contabilità di Previsio). */
IF OBJECT_ID(N'prospetto.BilancioPartenza') IS NULL
CREATE TABLE prospetto.BilancioPartenza (
    anno           SMALLINT       NOT NULL CONSTRAINT PK_BilancioPartenza PRIMARY KEY,
    fonte          VARCHAR(12)    NOT NULL CONSTRAINT CK_BilancioPartenza_Fonte CHECK (fonte IN ('manuale','contabilita')),
    note           NVARCHAR(400)  NULL,
    aggiornatoIl   DATETIME2(0)   NOT NULL CONSTRAINT DF_BilancioPartenza_Agg DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa   NVARCHAR(100)  NULL
);
GO
