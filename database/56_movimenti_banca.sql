/* =====================================================================
   Andamento reale dai movimenti bancari: lo script esterno Import-Movimenti.ps1, dopo l'import di ogni mattina,
   manda gli importi giorno per giorno e per tipo di movimento (TipoInterno); Previsio somma i giorni dal 1° gennaio,
   li abbina alle voci del prospetto e li salva come rilevazione dell'ultimo giorno in prospetto.Consuntivi.
   Idempotente: crea solo ciò che manca. Nessun dato aziendale qui. Non si cancella nulla.
   ===================================================================== */

IF SCHEMA_ID(N'prospetto') IS NULL EXEC(N'CREATE SCHEMA prospetto AUTHORIZATION dbo');
GO

/* tipo: TipoInterno del movimento (es. STIP, FO, RATA); codice: prospetto.Voci.codice (voce non aggregata).
   escluso = 1: il tipo non conta (es. giroconti). Senza riga vale la voce con lo stesso codice. */
IF OBJECT_ID(N'prospetto.CollegamentiMovimenti') IS NULL
CREATE TABLE prospetto.CollegamentiMovimenti (
    tipo           VARCHAR(30)    NOT NULL CONSTRAINT PK_CollegamentiMovimenti PRIMARY KEY,
    codice         VARCHAR(30)    NULL,
    escluso        BIT            NOT NULL CONSTRAINT DF_CollegamentiMovimenti_Escl DEFAULT (0),
    aggiornatoIl   DATETIME2(0)   NOT NULL CONSTRAINT DF_CollegamentiMovimenti_Agg DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa   NVARCHAR(100)  NULL
);
GO

/* Importi giorno per giorno (data operazione) e per tipo, entrate e uscite positive; tipo '' = movimenti non classificati.
   Un giorno inviato di nuovo sostituisce il precedente (i tipi che non ci sono più vanno a zero): niente doppioni, niente si cancella. */
IF OBJECT_ID(N'prospetto.MovimentiGiorno') IS NULL
CREATE TABLE prospetto.MovimentiGiorno (
    data           DATE           NOT NULL,
    tipo           VARCHAR(30)    NOT NULL,
    entrate        DECIMAL(18,2)  NOT NULL,
    uscite         DECIMAL(18,2)  NOT NULL,
    movimenti      INT            NOT NULL,
    aggiornatoIl   DATETIME2(0)   NOT NULL CONSTRAINT DF_MovimentiGiorno_Agg DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT PK_MovimentiGiorno PRIMARY KEY (data, tipo)
);
GO

/* Un invio per esecuzione dello script: periodo inviato (dal–al), righe e movimenti. */
IF OBJECT_ID(N'prospetto.InviiMovimenti') IS NULL
CREATE TABLE prospetto.InviiMovimenti (
    id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_InviiMovimenti PRIMARY KEY,
    ricevutoIl     DATETIME2(0)   NOT NULL CONSTRAINT DF_InviiMovimenti_Ric DEFAULT (SYSUTCDATETIME()),
    dal            DATE           NOT NULL,
    al             DATE           NOT NULL,
    righe          INT            NOT NULL,
    movimenti      INT            NOT NULL,
    nonAbbinati    NVARCHAR(1000) NULL
);
GO
