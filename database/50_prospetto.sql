/* =====================================================================
   Prospetto finanziario 2027–2030 su /prospetto_finanziario
   Flussi di cassa per voce (incassi, uscite operative, gestione straordinaria)
   proiettati anno per anno con ipotesi di variazione modificabili, per scenario.
   Idempotente: crea solo ciò che manca. I valori delle voci NON stanno qui
   (sono dati aziendali): si caricano con "Previsio.Importer prospetto-dati"
   o dalla pagina (ADMIN) con il file prospetto-dati.json.
   Le ipotesi tolte dall'interfaccia restano come righe con valori NULL.
   ===================================================================== */

IF SCHEMA_ID(N'prospetto') IS NULL EXEC(N'CREATE SCHEMA prospetto AUTHORIZATION dbo');
GO

/* sezione: INC incassi, USC uscite operative, STR gestione straordinaria.
   tipo: agg (somma delle voci figlie), ric (ricorrente: cresce con la % annua), punt (puntuale: importo anno per anno).
   valoreBase: importo dell'anno base con il segno di cassa (uscite negative). */
IF OBJECT_ID(N'prospetto.Voci') IS NULL
CREATE TABLE prospetto.Voci (
    id             INT IDENTITY(1,1) CONSTRAINT PK_ProspettoVoci PRIMARY KEY,
    codice         VARCHAR(30)    NOT NULL CONSTRAINT UQ_ProspettoVoci_Codice UNIQUE,
    nome           NVARCHAR(100)  NOT NULL,
    sezione        CHAR(3)        NOT NULL CONSTRAINT CK_ProspettoVoci_Sezione CHECK (sezione IN ('INC','USC','STR')),
    tipo           VARCHAR(4)     NOT NULL CONSTRAINT CK_ProspettoVoci_Tipo CHECK (tipo IN ('agg','ric','punt')),
    padre          VARCHAR(30)    NULL CONSTRAINT FK_ProspettoVoci_Padre REFERENCES prospetto.Voci(codice),
    ordine         INT            NOT NULL,
    valoreBase     DECIMAL(18,2)  NOT NULL CONSTRAINT DF_ProspettoVoci_Base DEFAULT (0),
    formulaOrigine NVARCHAR(300)  NULL,
    daVerificare   BIT            NOT NULL CONSTRAINT DF_ProspettoVoci_Verif DEFAULT (0),
    modificatoIl   DATETIME2(0)   NOT NULL CONSTRAINT DF_ProspettoVoci_Mod DEFAULT (SYSUTCDATETIME())
);
GO

IF OBJECT_ID(N'prospetto.Scenari') IS NULL
CREATE TABLE prospetto.Scenari (
    id             INT IDENTITY(1,1) CONSTRAINT PK_ProspettoScenari PRIMARY KEY,
    nome           NVARCHAR(100)  NOT NULL CONSTRAINT UQ_ProspettoScenari_Nome UNIQUE,
    descrizione    NVARCHAR(400)  NULL,
    annoBase       SMALLINT       NOT NULL CONSTRAINT DF_ProspettoScenari_AnnoBase DEFAULT (2027),
    annoFine       SMALLINT       NOT NULL CONSTRAINT DF_ProspettoScenari_AnnoFine DEFAULT (2030),
    cassaIniziale  DECIMAL(18,2)  NOT NULL CONSTRAINT DF_ProspettoScenari_Cassa DEFAULT (0),
    predefinito    BIT            NOT NULL CONSTRAINT DF_ProspettoScenari_Pred DEFAULT (0),
    creatoIl       DATETIME2(0)   NOT NULL CONSTRAINT DF_ProspettoScenari_Creato DEFAULT (SYSUTCDATETIME()),
    aggiornatoIl   DATETIME2(0)   NOT NULL CONSTRAINT DF_ProspettoScenari_Agg DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa   NVARCHAR(100)  NULL,
    CONSTRAINT CK_ProspettoScenari_Anni CHECK (annoFine >= annoBase AND annoFine - annoBase <= 10)
);
GO

/* Ipotesi per voce e anno. Nell'anno base importoManuale sostituisce valoreBase.
   Negli anni dopo: importoManuale se valorizzato, altrimenti
   valore dell'anno prima * (1 + (variazionePct + variazione della sezione) / 100); voce puntuale senza importo = 0. */
IF OBJECT_ID(N'prospetto.Ipotesi') IS NULL
CREATE TABLE prospetto.Ipotesi (
    scenarioId     INT            NOT NULL CONSTRAINT FK_ProspettoIpotesi_Scenario REFERENCES prospetto.Scenari(id),
    voceId         INT            NOT NULL CONSTRAINT FK_ProspettoIpotesi_Voce REFERENCES prospetto.Voci(id),
    anno           SMALLINT       NOT NULL,
    variazionePct  DECIMAL(9,4)   NULL,
    importoManuale DECIMAL(18,2)  NULL,
    CONSTRAINT PK_ProspettoIpotesi PRIMARY KEY (scenarioId, voceId, anno)
);
GO

/* Variazione % applicata a tutte le voci ricorrenti di una sezione (scenario macro). */
IF OBJECT_ID(N'prospetto.IpotesiSezioni') IS NULL
CREATE TABLE prospetto.IpotesiSezioni (
    scenarioId     INT            NOT NULL CONSTRAINT FK_ProspettoIpSez_Scenario REFERENCES prospetto.Scenari(id),
    sezione        CHAR(3)        NOT NULL CONSTRAINT CK_ProspettoIpSez_Sezione CHECK (sezione IN ('INC','USC')),
    anno           SMALLINT       NOT NULL,
    variazionePct  DECIMAL(9,4)   NULL,
    CONSTRAINT PK_ProspettoIpotesiSezioni PRIMARY KEY (scenarioId, sezione, anno)
);
GO

IF NOT EXISTS (SELECT 1 FROM prospetto.Scenari WHERE nome = N'Base')
    INSERT INTO prospetto.Scenari (nome, descrizione, predefinito)
    VALUES (N'Base', N'Valori dell''anno base, anni successivi a variazione zero', 1);
IF NOT EXISTS (SELECT 1 FROM prospetto.Scenari WHERE nome = N'Prudente')
    INSERT INTO prospetto.Scenari (nome, descrizione) VALUES (N'Prudente', N'Incassi -3% e uscite operative +2,5% ogni anno dopo l''anno base');
IF NOT EXISTS (SELECT 1 FROM prospetto.Scenari WHERE nome = N'Espansione')
    INSERT INTO prospetto.Scenari (nome, descrizione) VALUES (N'Espansione', N'Incassi +6% e uscite operative +4% ogni anno dopo l''anno base');
GO

INSERT INTO prospetto.IpotesiSezioni (scenarioId, sezione, anno, variazionePct)
SELECT s.id, x.sezione, a.anno, CASE WHEN s.nome = N'Prudente' THEN x.prud ELSE x.esp END
FROM prospetto.Scenari s
CROSS JOIN (VALUES ('INC', -3.0, 6.0), ('USC', 2.5, 4.0)) x(sezione, prud, esp)
CROSS JOIN (VALUES (2028), (2029), (2030)) a(anno)
WHERE s.nome IN (N'Prudente', N'Espansione')
  AND NOT EXISTS (SELECT 1 FROM prospetto.IpotesiSezioni i WHERE i.scenarioId = s.id AND i.sezione = x.sezione AND i.anno = a.anno);
GO
