/* =====================================================================
   Nuovo piano dei conti (pagina /piano-conti, src/Previsio.Core/Berp/PianoConti.cs).
   - berp.RaccordoConti: per ogni conto del piano precedente il conto del piano nuovo, dall'esercizio «dal».
     Le registrazioni dall'esercizio «dal» in poi stanno sul conto nuovo; quelle nuove si traducono da sole.
   - berp.PianoContiCambi: ogni applicazione del piano (o correzione del raccordo).
   - berp.PianoContiRighe: ogni riga di registrazione spostata, con il conto di prima (si può sempre ricostruire).
   - berp.PianoContiRiferimenti: ogni riferimento a un conto cambiato (parametri, banche, anagrafiche, finanziamenti,
     categorie cespiti, raccordo), con il valore di prima.
   Idempotente: crea solo ciò che manca. Nessun dato aziendale in questo script.
   ===================================================================== */

IF OBJECT_ID(N'berp.RaccordoConti') IS NULL
CREATE TABLE berp.RaccordoConti (
    codiceVecchio  VARCHAR(30)   NOT NULL CONSTRAINT PK_BerpRaccordoConti PRIMARY KEY,
    codiceNuovo    VARCHAR(30)   NOT NULL,
    dal            SMALLINT      NOT NULL,
    criterio       NVARCHAR(60)  NULL,
    aggiornatoIl   DATETIME2(0)  NOT NULL CONSTRAINT DF_BerpRaccordo_Agg DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa   NVARCHAR(100) NULL
);
GO

IF OBJECT_ID(N'berp.PianoContiCambi') IS NULL
CREATE TABLE berp.PianoContiCambi (
    id                   INT IDENTITY(1,1) CONSTRAINT PK_BerpPianoContiCambi PRIMARY KEY,
    dal                  SMALLINT      NOT NULL,
    nome                 NVARCHAR(200) NULL,
    fonte                NVARCHAR(400) NULL,
    contiCreati          INT           NOT NULL CONSTRAINT DF_BerpPcc_Conti DEFAULT (0),
    righeSpostate        INT           NOT NULL CONSTRAINT DF_BerpPcc_Righe DEFAULT (0),
    riferimentiCambiati  INT           NOT NULL CONSTRAINT DF_BerpPcc_Rif DEFAULT (0),
    eseguitoIl           DATETIME2(0)  NOT NULL CONSTRAINT DF_BerpPcc_Il DEFAULT (SYSUTCDATETIME()),
    eseguitoDa           NVARCHAR(100) NULL
);
GO

IF OBJECT_ID(N'berp.PianoContiRighe') IS NULL
CREATE TABLE berp.PianoContiRighe (
    id           INT IDENTITY(1,1) CONSTRAINT PK_BerpPianoContiRighe PRIMARY KEY,
    cambioId     INT          NOT NULL,
    movimentoId  INT          NOT NULL,
    riga         INT          NOT NULL,
    contoPrima   VARCHAR(30)  NOT NULL,
    contoDopo    VARCHAR(30)  NOT NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpPianoContiRighe_Riga' AND object_id = OBJECT_ID(N'berp.PianoContiRighe'))
CREATE INDEX IX_BerpPianoContiRighe_Riga ON berp.PianoContiRighe (movimentoId, riga, id);
GO

IF OBJECT_ID(N'berp.PianoContiRiferimenti') IS NULL
CREATE TABLE berp.PianoContiRiferimenti (
    id        INT IDENTITY(1,1) CONSTRAINT PK_BerpPianoContiRiferimenti PRIMARY KEY,
    cambioId  INT           NOT NULL,
    tabella   VARCHAR(60)   NOT NULL,
    chiave    NVARCHAR(100) NOT NULL,
    campo     VARCHAR(60)   NOT NULL,
    prima     NVARCHAR(100) NULL,
    dopo      NVARCHAR(100) NULL
);
GO
