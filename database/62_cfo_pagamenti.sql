/* =====================================================================
   Gestione pagamenti della pagina CFO (/cfo): uscite previste giorno per giorno (giorni lavorativi) e per voce.
   Una riga per giorno e voce; un importo tolto resta come riga NULL. Ogni modifica lascia il valore precedente in
   prospetto.CfoPagamentiStorico. Nulla si cancella. Le voci sono in PagamentiCfo.Voci (src/Previsio.Core/Prospetto).
   Idempotente: crea solo ciò che manca. Nessun dato aziendale in questo script.
   ===================================================================== */

IF OBJECT_ID(N'prospetto.CfoPagamenti') IS NULL
CREATE TABLE prospetto.CfoPagamenti (
    data          DATE           NOT NULL,
    voce          VARCHAR(40)    NOT NULL,
    importo       DECIMAL(15,2)  NULL,
    aggiornatoIl  DATETIME2(0)   NOT NULL CONSTRAINT DF_CfoPagamenti_Il DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa  NVARCHAR(100)  NULL,
    CONSTRAINT PK_CfoPagamenti PRIMARY KEY (data, voce)
);
GO

IF OBJECT_ID(N'prospetto.CfoPagamentiStorico') IS NULL
CREATE TABLE prospetto.CfoPagamentiStorico (
    id            INT IDENTITY(1,1) CONSTRAINT PK_CfoPagamentiStorico PRIMARY KEY,
    data          DATE           NOT NULL,
    voce          VARCHAR(40)    NOT NULL,
    prima         DECIMAL(15,2)  NULL,
    dopo          DECIMAL(15,2)  NULL,
    modificatoIl  DATETIME2(0)   NOT NULL CONSTRAINT DF_CfoPagamentiStorico_Il DEFAULT (SYSUTCDATETIME()),
    modificatoDa  NVARCHAR(100)  NULL
);
GO

/* Fornitori aggiunti dalla pagina «Gestione pagamenti» («Nuovo fornitore»): si aggiungono alle voci di PagamentiCfo.Voci,
   in fondo al gruppo scelto. Codice della voce = FORN_ + id. Nulla si cancella. */
IF OBJECT_ID(N'prospetto.CfoPagamentiFornitori') IS NULL
CREATE TABLE prospetto.CfoPagamentiFornitori (
    id        INT IDENTITY(1,1) CONSTRAINT PK_CfoPagamentiFornitori PRIMARY KEY,
    codice    AS ('FORN_' + CAST(id AS VARCHAR(10))) PERSISTED,
    nome      NVARCHAR(100)  NOT NULL,
    gruppo    NVARCHAR(100)  NOT NULL,
    creatoIl  DATETIME2(0)   NOT NULL CONSTRAINT DF_CfoPagamentiFornitori_Il DEFAULT (SYSUTCDATETIME()),
    creatoDa  NVARCHAR(100)  NULL
);
GO

/* Target di spesa massimo per voce e mese, deciso dall'amministratore (solo ADMIN lo scrive; il CFO lo vede).
   mese = primo giorno del mese. Un target tolto resta come riga NULL; ogni modifica resta in CfoPagamentiTargetStorico. */
IF OBJECT_ID(N'prospetto.CfoPagamentiTarget') IS NULL
CREATE TABLE prospetto.CfoPagamentiTarget (
    mese          DATE           NOT NULL,
    voce          VARCHAR(40)    NOT NULL,
    importo       DECIMAL(15,2)  NULL,
    aggiornatoIl  DATETIME2(0)   NOT NULL CONSTRAINT DF_CfoPagamentiTarget_Il DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa  NVARCHAR(100)  NULL,
    CONSTRAINT PK_CfoPagamentiTarget PRIMARY KEY (mese, voce)
);
GO

IF OBJECT_ID(N'prospetto.CfoPagamentiTargetStorico') IS NULL
CREATE TABLE prospetto.CfoPagamentiTargetStorico (
    id            INT IDENTITY(1,1) CONSTRAINT PK_CfoPagamentiTargetStorico PRIMARY KEY,
    mese          DATE           NOT NULL,
    voce          VARCHAR(40)    NOT NULL,
    prima         DECIMAL(15,2)  NULL,
    dopo          DECIMAL(15,2)  NULL,
    modificatoIl  DATETIME2(0)   NOT NULL CONSTRAINT DF_CfoPagamentiTargetStorico_Il DEFAULT (SYSUTCDATETIME()),
    modificatoDa  NVARCHAR(100)  NULL
);
GO

/* Incassi ricorrenti (richiesta di paolo 19/12/2026): un importo che entra ogni mese nello stesso giorno (giorno non lavorativo → il primo lavorativo dopo).
   Nomi e importi sono dati aziendali: si inseriscono dalla pagina, non stanno nel repository. Un incasso tolto resta con attivo = 0;
   ogni modifica resta in CfoIncassiRicorrentiStorico. Le celle del giorno scritte a mano stanno in CfoPagamenti con voce = codice. */
IF OBJECT_ID(N'prospetto.CfoIncassiRicorrenti') IS NULL
CREATE TABLE prospetto.CfoIncassiRicorrenti (
    id        INT IDENTITY(1,1) CONSTRAINT PK_CfoIncassiRicorrenti PRIMARY KEY,
    codice    AS ('RIC_' + CAST(id AS VARCHAR(10))) PERSISTED,
    nome      NVARCHAR(100)  NOT NULL,
    giorno    TINYINT        NOT NULL,
    importo   DECIMAL(15,2)  NOT NULL,
    attivo    BIT            NOT NULL CONSTRAINT DF_CfoIncassiRicorrenti_Attivo DEFAULT (1),
    creatoIl  DATETIME2(0)   NOT NULL CONSTRAINT DF_CfoIncassiRicorrenti_Il DEFAULT (SYSUTCDATETIME()),
    creatoDa  NVARCHAR(100)  NULL
);
GO

IF OBJECT_ID(N'prospetto.CfoIncassiRicorrentiStorico') IS NULL
CREATE TABLE prospetto.CfoIncassiRicorrentiStorico (
    id              INT IDENTITY(1,1) CONSTRAINT PK_CfoIncassiRicorrentiStorico PRIMARY KEY,
    ricorrenteId    INT            NOT NULL,
    giornoPrima     TINYINT        NULL,
    importoPrima    DECIMAL(15,2)  NULL,
    attivoPrima     BIT            NULL,
    giornoDopo      TINYINT        NULL,
    importoDopo     DECIMAL(15,2)  NULL,
    attivoDopo      BIT            NULL,
    modificatoIl    DATETIME2(0)   NOT NULL CONSTRAINT DF_CfoIncassiRicorrentiStorico_Il DEFAULT (SYSUTCDATETIME()),
    modificatoDa    NVARCHAR(100)  NULL
);
GO
