/* =====================================================================
   Ruffini — diario di interrogazioni e verifiche (3° liceo scientifico)
   Sito pubblico su /RUFFINI, senza accesso: calendario, pagine da studiare,
   test di 20 domande generate e corrette da Claude.
   Idempotente: crea solo ciò che manca. Niente si cancella davvero:
   date e materiali tolti dal back office restano con eliminato = 1.
   ===================================================================== */

IF SCHEMA_ID(N'ruffini') IS NULL EXEC(N'CREATE SCHEMA ruffini AUTHORIZATION dbo');
GO

/* Date previste di interrogazioni e verifiche. materia = codice (mat, fis, ita...) definito nell'interfaccia. */
IF OBJECT_ID(N'ruffini.Eventi') IS NULL
CREATE TABLE ruffini.Eventi (
    id          INT IDENTITY(1,1) CONSTRAINT PK_RuffiniEventi PRIMARY KEY,
    data        DATE           NOT NULL,
    materia     VARCHAR(10)    NOT NULL,
    tipo        VARCHAR(20)    NOT NULL CONSTRAINT CK_RuffiniEventi_Tipo CHECK (tipo IN ('verifica','interrogazione')),
    argomento   NVARCHAR(500)  NULL,
    note        NVARCHAR(1000) NULL,
    eliminato   BIT            NOT NULL CONSTRAINT DF_RuffiniEventi_Elim DEFAULT (0),
    creatoIl    DATETIME2(0)   NOT NULL CONSTRAINT DF_RuffiniEventi_Creato DEFAULT (SYSUTCDATETIME()),
    modificatoIl DATETIME2(0)  NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RuffiniEventi_Data' AND object_id = OBJECT_ID(N'ruffini.Eventi'))
CREATE INDEX IX_RuffiniEventi_Data ON ruffini.Eventi (data) INCLUDE (materia, tipo, eliminato);
GO

/* Un gruppo di pagine da studiare (un capitolo, un argomento) con le domande preparate da Claude.
   testo = trascrizione delle scansioni; domande = JSON [{q, a, k:[punti chiave], p}]. */
IF OBJECT_ID(N'ruffini.Materiali') IS NULL
CREATE TABLE ruffini.Materiali (
    id          INT IDENTITY(1,1) CONSTRAINT PK_RuffiniMateriali PRIMARY KEY,
    materia     VARCHAR(10)    NOT NULL,
    titolo      NVARCHAR(300)  NOT NULL,
    eventoId    INT            NULL CONSTRAINT FK_RuffiniMateriali_Evento REFERENCES ruffini.Eventi(id),
    stato       VARCHAR(20)    NOT NULL CONSTRAINT DF_RuffiniMateriali_Stato DEFAULT ('BOZZA')
                CONSTRAINT CK_RuffiniMateriali_Stato CHECK (stato IN ('BOZZA','IN_PREPARAZIONE','PRONTO','ERRORE')),
    avanzamento NVARCHAR(300)  NULL,
    errore      NVARCHAR(1000) NULL,
    testo       NVARCHAR(MAX)  NULL,
    domande     NVARCHAR(MAX)  NULL,
    eliminato   BIT            NOT NULL CONSTRAINT DF_RuffiniMateriali_Elim DEFAULT (0),
    creatoIl    DATETIME2(0)   NOT NULL CONSTRAINT DF_RuffiniMateriali_Creato DEFAULT (SYSUTCDATETIME()),
    preparatoIl DATETIME2(0)   NULL
);
GO

/* Le scansioni: immagini (JPEG/PNG) o PDF, salvate nel database. */
IF OBJECT_ID(N'ruffini.Pagine') IS NULL
CREATE TABLE ruffini.Pagine (
    id            INT IDENTITY(1,1) CONSTRAINT PK_RuffiniPagine PRIMARY KEY,
    materialeId   INT            NOT NULL CONSTRAINT FK_RuffiniPagine_Materiale REFERENCES ruffini.Materiali(id),
    ordine        INT            NOT NULL,
    nomeFile      NVARCHAR(260)  NULL,
    tipoContenuto VARCHAR(100)   NOT NULL,
    dimensione    INT            NOT NULL,
    dati          VARBINARY(MAX) NOT NULL,
    eliminato     BIT            NOT NULL CONSTRAINT DF_RuffiniPagine_Elim DEFAULT (0),
    caricataIl    DATETIME2(0)   NOT NULL CONSTRAINT DF_RuffiniPagine_Caricata DEFAULT (SYSUTCDATETIME())
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RuffiniPagine_Materiale' AND object_id = OBJECT_ID(N'ruffini.Pagine'))
CREATE INDEX IX_RuffiniPagine_Materiale ON ruffini.Pagine (materialeId, ordine);
GO

/* Ogni test svolto. domandeUsate = JSON con gli indici delle domande estratte; risposte e dettaglio = JSON.
   superato = percentuale > 60: con 60% o meno il test va ripetuto. */
IF OBJECT_ID(N'ruffini.Tentativi') IS NULL
CREATE TABLE ruffini.Tentativi (
    id            INT IDENTITY(1,1) CONSTRAINT PK_RuffiniTentativi PRIMARY KEY,
    materialeId   INT            NOT NULL CONSTRAINT FK_RuffiniTentativi_Materiale REFERENCES ruffini.Materiali(id),
    studente      NVARCHAR(100)  NOT NULL,
    stato         VARCHAR(20)    NOT NULL CONSTRAINT DF_RuffiniTentativi_Stato DEFAULT ('IN_CORSO')
                  CONSTRAINT CK_RuffiniTentativi_Stato CHECK (stato IN ('IN_CORSO','IN_CORREZIONE','CORRETTO','ERRORE')),
    domandeUsate  NVARCHAR(MAX)  NOT NULL,
    risposte      NVARCHAR(MAX)  NULL,
    dettaglio     NVARCHAR(MAX)  NULL,
    percentuale   INT            NULL,
    superato      BIT            NULL,
    errore        NVARCHAR(1000) NULL,
    iniziatoIl    DATETIME2(0)   NOT NULL CONSTRAINT DF_RuffiniTentativi_Inizio DEFAULT (SYSUTCDATETIME()),
    consegnatoIl  DATETIME2(0)   NULL,
    correttoIl    DATETIME2(0)   NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RuffiniTentativi_Studente' AND object_id = OBJECT_ID(N'ruffini.Tentativi'))
CREATE INDEX IX_RuffiniTentativi_Studente ON ruffini.Tentativi (studente, materialeId, iniziatoIl);
GO

/* Audio (lezioni registrate, .m4a ecc.): il browser manda il file a fette da 20 MB, una riga per fetta con lo stesso gruppo
   (parte 1..parti, la riga della parte 1 rappresenta il file). La trascrizione (Whisper sul server) e gli appunti ordinati
   scritti da Claude si salvano sulla parte 1, così "Rigenera domande" non trascrive di nuovo. */
IF COL_LENGTH(N'ruffini.Pagine', N'gruppo') IS NULL ALTER TABLE ruffini.Pagine ADD gruppo VARCHAR(40) NULL;
IF COL_LENGTH(N'ruffini.Pagine', N'parte') IS NULL ALTER TABLE ruffini.Pagine ADD parte INT NULL;
IF COL_LENGTH(N'ruffini.Pagine', N'parti') IS NULL ALTER TABLE ruffini.Pagine ADD parti INT NULL;
IF COL_LENGTH(N'ruffini.Pagine', N'trascrizione') IS NULL ALTER TABLE ruffini.Pagine ADD trascrizione NVARCHAR(MAX) NULL;
IF COL_LENGTH(N'ruffini.Pagine', N'appunti') IS NULL ALTER TABLE ruffini.Pagine ADD appunti NVARCHAR(MAX) NULL;
IF COL_LENGTH(N'ruffini.Pagine', N'durataSecondi') IS NULL ALTER TABLE ruffini.Pagine ADD durataSecondi INT NULL;
GO
