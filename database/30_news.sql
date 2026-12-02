/* =====================================================================
   Previsio — news fiscali (box sotto l'assistente e archivio con ricerca)
   Le notizie arrivano ogni notte dai feed RSS ufficiali (Previsio.Importer news).
   Idempotente: crea solo ciò che manca. Le notizie non si cancellano mai:
   quando escono dal box restano in archivio.
   ===================================================================== */

IF SCHEMA_ID(N'previsio') IS NULL EXEC(N'CREATE SCHEMA previsio AUTHORIZATION dbo');
GO

/* Fonti: feed RSS da leggere. soloPertinenti = 1 tiene solo le notizie che parlano di fisco
   (serve per i feed generalisti come la Gazzetta Ufficiale). peso alza o abbassa il punteggio della fonte. */
IF OBJECT_ID(N'previsio.NewsFonti') IS NULL
CREATE TABLE previsio.NewsFonti (
    id                  INT IDENTITY(1,1) CONSTRAINT PK_PrevisioNewsFonti PRIMARY KEY,
    codice              VARCHAR(40)    NOT NULL CONSTRAINT UQ_PrevisioNewsFonti UNIQUE,
    nome                NVARCHAR(200)  NOT NULL,
    url                 NVARCHAR(500)  NOT NULL,
    attiva              BIT            NOT NULL CONSTRAINT DF_PrevisioNewsFonti_Att DEFAULT (1),
    soloPertinenti      BIT            NOT NULL CONSTRAINT DF_PrevisioNewsFonti_Pert DEFAULT (0),
    peso                INT            NOT NULL CONSTRAINT DF_PrevisioNewsFonti_Peso DEFAULT (0),
    ultimoAggiornamento DATETIME2(0)   NULL,
    ultimoEsito         NVARCHAR(500)  NULL
);
GO

IF OBJECT_ID(N'previsio.News') IS NULL
CREATE TABLE previsio.News (
    id              INT IDENTITY(1,1) CONSTRAINT PK_PrevisioNews PRIMARY KEY,
    chiave          CHAR(64)        NOT NULL CONSTRAINT UQ_PrevisioNews_Chiave UNIQUE,  -- SHA-256 dell'indirizzo: niente doppioni
    fonteId         INT             NULL CONSTRAINT FK_PrevisioNews_Fonte REFERENCES previsio.NewsFonti(id),
    fonte           NVARCHAR(200)   NOT NULL,
    titolo          NVARCHAR(1000)  NOT NULL,
    sommario        NVARCHAR(4000)  NULL,
    url             NVARCHAR(1000)  NOT NULL,
    pubblicataIl    DATETIME2(0)    NOT NULL,
    scaricataIl     DATETIME2(0)    NOT NULL CONSTRAINT DF_PrevisioNews_Scar DEFAULT (SYSUTCDATETIME()),
    punteggio       INT             NOT NULL CONSTRAINT DF_PrevisioNews_Punt DEFAULT (0),
    argomenti       NVARCHAR(400)   NULL,      -- es. "IVA, Fatturazione elettronica"
    impattoSoftware BIT             NOT NULL CONSTRAINT DF_PrevisioNews_Imp DEFAULT (0),
    areeImpatto     NVARCHAR(400)   NULL,      -- parti di Previsio toccate dalla novità
    statoImpatto    VARCHAR(20)     NULL CONSTRAINT CK_PrevisioNews_Stato CHECK (statoImpatto IN ('DA_VALUTARE','IN_LAVORAZIONE','RECEPITA','NON_PERTINENTE')),
    notaImpatto     NVARCHAR(2000)  NULL,
    impattoManuale  BIT             NOT NULL CONSTRAINT DF_PrevisioNews_ImpMan DEFAULT (0),  -- deciso da una persona: l'aggiornamento non lo cambia
    impattoAggiornatoDa NVARCHAR(100) NULL,
    impattoAggiornatoIl DATETIME2(0)  NULL,
    inEvidenza      BIT             NOT NULL CONSTRAINT DF_PrevisioNews_Evid DEFAULT (0),    -- una delle 6 del box
    inEvidenzaDal   DATETIME2(0)    NULL,
    archiviataIl    DATETIME2(0)    NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PrevisioNews_Data' AND object_id = OBJECT_ID(N'previsio.News'))
CREATE INDEX IX_PrevisioNews_Data ON previsio.News (pubblicataIl DESC) INCLUDE (punteggio, inEvidenza, impattoSoftware);
GO

/* Registro degli aggiornamenti (notturni o lanciati a mano). */
IF OBJECT_ID(N'previsio.NewsAggiornamenti') IS NULL
CREATE TABLE previsio.NewsAggiornamenti (
    id        INT IDENTITY(1,1) CONSTRAINT PK_PrevisioNewsAgg PRIMARY KEY,
    iniziato  DATETIME2(0)   NOT NULL,
    finito    DATETIME2(0)   NULL,
    origine   NVARCHAR(100)  NOT NULL,          -- "notte" o il nome di chi l'ha lanciato
    lette     INT            NOT NULL CONSTRAINT DF_PrevisioNewsAgg_Lette DEFAULT (0),
    nuove     INT            NOT NULL CONSTRAINT DF_PrevisioNewsAgg_Nuove DEFAULT (0),
    esito     NVARCHAR(2000) NULL
);
GO

/* Fonti iniziali (indirizzi controllati il 2026-12-02). Si aggiungono solo se mancano. */
IF NOT EXISTS (SELECT 1 FROM previsio.NewsFonti WHERE codice = 'ADE-PRASSI')
INSERT INTO previsio.NewsFonti (codice, nome, url, soloPertinenti, peso) VALUES
('ADE-PRASSI', N'Agenzia delle Entrate · Normativa e prassi', N'https://www.agenziaentrate.gov.it/portale/c/portal/rss/entrate?idrss=0753fcb1-1a42-4f8c-f40d-02793c6aefb4', 0, 3);
IF NOT EXISTS (SELECT 1 FROM previsio.NewsFonti WHERE codice = 'ADE-NEWS')
INSERT INTO previsio.NewsFonti (codice, nome, url, soloPertinenti, peso) VALUES
('ADE-NEWS', N'Agenzia delle Entrate · Notizie', N'https://www.agenziaentrate.gov.it/portale/c/portal/rss/entrate?idrss=79b071d0-a537-4a3d-86cc-7a7d5a36f2a9', 0, 2);
IF NOT EXISTS (SELECT 1 FROM previsio.NewsFonti WHERE codice = 'FISCOOGGI-NORMATIVA')
INSERT INTO previsio.NewsFonti (codice, nome, url, soloPertinenti, peso) VALUES
('FISCOOGGI-NORMATIVA', N'FiscoOggi · Normativa e prassi', N'https://www.fiscooggi.it/portale/o/fisco-oggi/rss/normativa-e-prassi', 0, 3);
IF NOT EXISTS (SELECT 1 FROM previsio.NewsFonti WHERE codice = 'FISCOOGGI-ATTUALITA')
INSERT INTO previsio.NewsFonti (codice, nome, url, soloPertinenti, peso) VALUES
('FISCOOGGI-ATTUALITA', N'FiscoOggi · Attualità', N'https://www.fiscooggi.it/portale/o/fisco-oggi/rss/attualit', 0, 1);
IF NOT EXISTS (SELECT 1 FROM previsio.NewsFonti WHERE codice = 'FISCOOGGI-ANALISI')
INSERT INTO previsio.NewsFonti (codice, nome, url, soloPertinenti, peso) VALUES
('FISCOOGGI-ANALISI', N'FiscoOggi · Analisi e commenti', N'https://www.fiscooggi.it/portale/o/fisco-oggi/rss/analisi-e-commenti', 0, 1);
IF NOT EXISTS (SELECT 1 FROM previsio.NewsFonti WHERE codice = 'MEF-FINANZE')
INSERT INTO previsio.NewsFonti (codice, nome, url, soloPertinenti, peso) VALUES
('MEF-FINANZE', N'MEF · Dipartimento delle Finanze', N'https://www.finanze.gov.it/opencms/it/rss.xml', 1, 2);
IF NOT EXISTS (SELECT 1 FROM previsio.NewsFonti WHERE codice = 'MEF-COMUNICATI')
INSERT INTO previsio.NewsFonti (codice, nome, url, soloPertinenti, peso) VALUES
('MEF-COMUNICATI', N'MEF · Comunicati stampa', N'https://www.mef.gov.it/rss/rss.asp?t=4', 1, 1);
IF NOT EXISTS (SELECT 1 FROM previsio.NewsFonti WHERE codice = 'GU-SG')
INSERT INTO previsio.NewsFonti (codice, nome, url, soloPertinenti, peso) VALUES
('GU-SG', N'Gazzetta Ufficiale · Serie generale', N'https://www.gazzettaufficiale.it/rss/SG', 1, 2);
GO
