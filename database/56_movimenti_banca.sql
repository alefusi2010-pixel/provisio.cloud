/* =====================================================================
   Andamento reale dai movimenti bancari: lo script esterno Import-Movimenti.ps1, dopo l'import di ogni mattina,
   manda i totali per tipo di movimento (TipoInterno) dal 1° gennaio; Previsio li abbina alle voci del prospetto
   e li salva come rilevazione della data in prospetto.Consuntivi.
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

/* Un invio per esecuzione dello script. totali: JSON [{tipo, entrate, uscite, movimenti}] dal 1° gennaio alla data. */
IF OBJECT_ID(N'prospetto.InviiMovimenti') IS NULL
CREATE TABLE prospetto.InviiMovimenti (
    id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_InviiMovimenti PRIMARY KEY,
    ricevutoIl     DATETIME2(0)   NOT NULL CONSTRAINT DF_InviiMovimenti_Ric DEFAULT (SYSUTCDATETIME()),
    data           DATE           NOT NULL,
    movimenti      INT            NOT NULL,
    totali         NVARCHAR(MAX)  NOT NULL,
    nonAbbinati    NVARCHAR(1000) NULL
);
GO
