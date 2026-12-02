/* =====================================================================
   Previsio — tabelle comuni (accesso unico a IFM e BERP)
   Idempotente: crea solo ciò che manca, non cancella mai dati.
   ===================================================================== */

IF SCHEMA_ID(N'previsio') IS NULL EXEC(N'CREATE SCHEMA previsio AUTHORIZATION dbo');
GO

IF OBJECT_ID(N'previsio.Utenti') IS NULL
CREATE TABLE previsio.Utenti (
    id             INT IDENTITY(1,1) CONSTRAINT PK_PrevisioUtenti PRIMARY KEY,
    username       NVARCHAR(100) NOT NULL CONSTRAINT UQ_PrevisioUtenti UNIQUE,
    nome           NVARCHAR(200) NULL,
    email          NVARCHAR(200) NULL,
    ruolo          VARCHAR(10)   NOT NULL CONSTRAINT CK_PrevisioUtenti_Ruolo CHECK (ruolo IN ('ADMIN','CONTABILE','LETTURA')),
    passwordHash   VARCHAR(300)  NOT NULL,
    attivo         BIT           NOT NULL CONSTRAINT DF_PrevisioUtenti_Att DEFAULT (1),
    ultimoAccesso  DATETIME2(0)  NULL,
    tentativiFalliti INT         NOT NULL CONSTRAINT DF_PrevisioUtenti_Tent DEFAULT (0),
    bloccatoFino   DATETIME2(0)  NULL,
    creatoIl       DATETIME2(0)  NOT NULL CONSTRAINT DF_PrevisioUtenti_Creato DEFAULT (SYSUTCDATETIME())
);
GO

/* Registro degli accessi e delle operazioni di scrittura (chi ha fatto cosa). */
IF OBJECT_ID(N'previsio.Registro') IS NULL
CREATE TABLE previsio.Registro (
    id        BIGINT IDENTITY(1,1) CONSTRAINT PK_PrevisioRegistro PRIMARY KEY,
    il        DATETIME2(0)  NOT NULL CONSTRAINT DF_PrevisioRegistro_Il DEFAULT (SYSUTCDATETIME()),
    utente    NVARCHAR(100) NULL,
    azione    NVARCHAR(100) NOT NULL,
    dettaglio NVARCHAR(2000) NULL
);
GO
