/* =====================================================================
   Collegamento IFM ← prospetto finanziario.
   Le entrate e le uscite mensili di IFM negli anni del prospetto (2027–2030) si possono ricavare dagli importi
   annui del prospetto: ogni voce di IFM si abbina a una voce del prospetto e l'importo annuo si ripartisce sui
   mesi come nei dati di IFM (stagionalità). Le tabelle di IFM non cambiano: il ricalcolo avviene alla lettura.
   Idempotente: crea solo ciò che manca. Nessun dato aziendale qui. Gli abbinamenti tolti restano con codice NULL.
   ===================================================================== */

IF SCHEMA_ID(N'prospetto') IS NULL EXEC(N'CREATE SCHEMA prospetto AUTHORIZATION dbo');
GO

/* voceIfm: nome della voce in ifm.Voci / CostiMensili / EntrateMensili; codiceProspetto: prospetto.Voci.codice. */
IF OBJECT_ID(N'prospetto.CollegamentiIfm') IS NULL
CREATE TABLE prospetto.CollegamentiIfm (
    voceIfm          NVARCHAR(400)  NOT NULL CONSTRAINT PK_CollegamentiIfm PRIMARY KEY,
    codiceProspetto  VARCHAR(30)    NULL,
    aggiornatoIl     DATETIME2(0)   NOT NULL CONSTRAINT DF_CollegamentiIfm_Agg DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa     NVARCHAR(100)  NULL
);
GO

/* una sola riga (id = 1): collegamento attivo o no e scenario del prospetto da usare (NULL = predefinito). */
IF OBJECT_ID(N'prospetto.CollegamentoIfm') IS NULL
CREATE TABLE prospetto.CollegamentoIfm (
    id               TINYINT        NOT NULL CONSTRAINT PK_CollegamentoIfm PRIMARY KEY CONSTRAINT CK_CollegamentoIfm_Id CHECK (id = 1),
    attivo           BIT            NOT NULL CONSTRAINT DF_CollegamentoIfm_Attivo DEFAULT (0),
    scenarioId       INT            NULL,
    aggiornatoIl     DATETIME2(0)   NOT NULL CONSTRAINT DF_CollegamentoIfm_Agg DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa     NVARCHAR(100)  NULL
);
GO
