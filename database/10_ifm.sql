/* =====================================================================
   Cruscotto IFM — pianificazione finanziaria Active Network
   Progetto distinto dal comparatore: tutte le tabelle stanno nello schema "ifm".
   Eseguito da: TariffeIt.Importer db-init  (idempotente: crea solo ciò che manca)
   ===================================================================== */

IF SCHEMA_ID(N'ifm') IS NULL EXEC(N'CREATE SCHEMA ifm AUTHORIZATION dbo');
GO

/* ---------- Operazioni pianificate (pagina Tesoreria del cruscotto) ---------- */
IF OBJECT_ID(N'ifm.OperazioniPianificate') IS NULL
CREATE TABLE ifm.OperazioniPianificate (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_IfmOperazioni PRIMARY KEY,
    Data          DATE           NOT NULL,                -- giorno previsto della (prima) operazione
    Descrizione   NVARCHAR(300)  NOT NULL,
    Tipo          VARCHAR(20)    NOT NULL CONSTRAINT CK_IfmOperazioni_Tipo CHECK (Tipo IN ('uscita','entrata','finanziamento','rimborso')),
    Importo       DECIMAL(15,2)  NOT NULL CONSTRAINT CK_IfmOperazioni_Importo CHECK (Importo > 0),
    Voce          NVARCHAR(200)  NULL,                    -- voce del piano collegata (tabella voci del cruscotto)
    Natura        VARCHAR(20)    NOT NULL CONSTRAINT DF_IfmOperazioni_Natura DEFAULT ('aggiuntiva')
                                 CONSTRAINT CK_IfmOperazioni_Natura CHECK (Natura IN ('aggiuntiva','rettifica')),
    Ripetizioni   INT            NOT NULL CONSTRAINT DF_IfmOperazioni_Ripetizioni DEFAULT (1)
                                 CONSTRAINT CK_IfmOperazioni_Ripetizioni CHECK (Ripetizioni BETWEEN 1 AND 120),
    Note          NVARCHAR(1000) NULL,
    CreataDa      NVARCHAR(200)  NULL,
    CreataIl      DATETIME2(0)   NOT NULL CONSTRAINT DF_IfmOperazioni_CreataIl DEFAULT (SYSUTCDATETIME()),
    ModificataDa  NVARCHAR(200)  NULL,
    ModificataIl  DATETIME2(0)   NULL,
    EliminataDa   NVARCHAR(200)  NULL,                    -- eliminazione logica: la riga resta per lo storico
    EliminataIl   DATETIME2(0)   NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_IfmOperazioni_Data' AND object_id = OBJECT_ID(N'ifm.OperazioniPianificate'))
CREATE INDEX IX_IfmOperazioni_Data ON ifm.OperazioniPianificate (Data) WHERE EliminataIl IS NULL;
GO

/* ---------- Tesoreria giornaliera modificabile (griglia della pagina "Tesoreria giornaliera") ----------
   Le previsioni restano nel cruscotto (foglio Pianificazione AFC Evolution): qui si salvano solo le celle
   modificate (giorno × riga), che sostituiscono la previsione. Ogni modifica finisce anche nello storico. */
IF OBJECT_ID(N'ifm.TesoreriaCelle') IS NULL
CREATE TABLE ifm.TesoreriaCelle (
    Data          DATE           NOT NULL,
    Codice        VARCHAR(80)    NOT NULL,                -- codice riga (tabella tesoreria_righe del cruscotto)
    Valore        DECIMAL(15,2)  NOT NULL,
    ModificataDa  NVARCHAR(200)  NULL,
    ModificataIl  DATETIME2(0)   NOT NULL CONSTRAINT DF_IfmTesoreriaCelle_Il DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT PK_IfmTesoreriaCelle PRIMARY KEY (Data, Codice)
);
GO

IF OBJECT_ID(N'ifm.TesoreriaCelleStorico') IS NULL
CREATE TABLE ifm.TesoreriaCelleStorico (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_IfmTesoreriaStorico PRIMARY KEY,
    Data              DATE           NOT NULL,
    Codice            VARCHAR(80)    NOT NULL,
    ValorePrecedente  DECIMAL(15,2)  NULL,                -- NULL = prima valeva la previsione
    ValoreNuovo       DECIMAL(15,2)  NULL,                -- NULL = ripristinata la previsione
    Utente            NVARCHAR(200)  NULL,
    Il                DATETIME2(0)   NOT NULL CONSTRAINT DF_IfmTesoreriaStorico_Il DEFAULT (SYSUTCDATETIME())
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_IfmTesoreriaStorico_Cella' AND object_id = OBJECT_ID(N'ifm.TesoreriaCelleStorico'))
CREATE INDEX IX_IfmTesoreriaStorico_Cella ON ifm.TesoreriaCelleStorico (Data, Codice, Il);
GO

/* ---------- Dati di base del cruscotto (prima nei file CSV della cartella IFM/data) ----------
   Una tabella per ogni tabella del cruscotto (IFM/SCHEMA.md), con le colonne chiamate come nel cruscotto.
   "riga" conserva l'ordine del file di origine. Si caricano con:  TariffeIt.Importer ifm-dati --cartella <cartella con i CSV>
   Il sito le legge da /admin/api/ifm/dati/<tabella>, solo con l'accesso del back office. */
IF OBJECT_ID(N'ifm.Voci') IS NULL
CREATE TABLE ifm.Voci (
    riga                        INT NOT NULL CONSTRAINT PK_IfmVoci PRIMARY KEY,
    voce                        NVARCHAR(400) NOT NULL,
    tipo                        NVARCHAR(40) NULL,
    macrocategoria              NVARCHAR(400) NULL,
    core                        NVARCHAR(40) NULL,
    in_valore_aggiunto          NVARCHAR(40) NULL,
    aliquota_iva                DECIMAL(38,18) NULL,
    quota_iva_recuperabile      DECIMAL(38,18) NULL,
    personale                   NVARCHAR(40) NULL,
    regola                      NVARCHAR(40) NULL,
    base_nov26                  DECIMAL(38,18) NULL,
    parametro                   DECIMAL(38,18) NULL,
    minimo                      DECIMAL(38,18) NULL,
    CONSTRAINT UX_IfmVoci_Voce UNIQUE (voce)
);
GO

IF OBJECT_ID(N'ifm.CostiMensili') IS NULL
CREATE TABLE ifm.CostiMensili (
    riga                        INT NOT NULL CONSTRAINT PK_IfmCostiMensili PRIMARY KEY,
    mese                        DATE NULL,
    voce                        NVARCHAR(400) NULL,
    importo                     DECIMAL(38,18) NULL
);
GO

IF OBJECT_ID(N'ifm.EntrateMensili') IS NULL
CREATE TABLE ifm.EntrateMensili (
    riga                        INT NOT NULL CONSTRAINT PK_IfmEntrateMensili PRIMARY KEY,
    mese                        DATE NULL,
    voce                        NVARCHAR(400) NULL,
    importo                     DECIMAL(38,18) NULL
);
GO

IF OBJECT_ID(N'ifm.DebitoMensile') IS NULL
CREATE TABLE ifm.DebitoMensile (
    riga                        INT NOT NULL CONSTRAINT PK_IfmDebitoMensile PRIMARY KEY,
    mese                        DATE NULL,
    debito_ml                   DECIMAL(38,18) NULL,
    utilizzo_castelletti        DECIMAL(38,18) NULL,
    servizio_debito             DECIMAL(38,18) NULL
);
GO

IF OBJECT_ID(N'ifm.Finanziamenti') IS NULL
CREATE TABLE ifm.Finanziamenti (
    riga                        INT NOT NULL CONSTRAINT PK_IfmFinanziamenti PRIMARY KEY,
    id                          NVARCHAR(400) NOT NULL,
    banca                       NVARCHAR(400) NULL,
    contratto                   NVARCHAR(400) NULL,
    data_stipula                DATE NULL,
    importo                     DECIMAL(38,18) NULL,
    tasso_annuo                 DECIMAL(38,18) NULL,
    indicizzazione              NVARCHAR(400) NULL,
    tipo_tasso                  NVARCHAR(40) NULL,
    n_rate                      NVARCHAR(400) NULL,
    periodicita_rata_in_mesi    DECIMAL(38,18) NULL,
    scadenza_rata               NVARCHAR(400) NULL,
    natura                      NVARCHAR(1000) NULL,
    debito_residuo              DECIMAL(38,18) NULL,
    data_residuo                DATE NULL,
    fine_mutuo                  NVARCHAR(400) NULL,
    CONSTRAINT UX_IfmFinanziamenti_Id UNIQUE (id)
);
GO

IF OBJECT_ID(N'ifm.RateFinanziamenti') IS NULL
CREATE TABLE ifm.RateFinanziamenti (
    riga                        INT NOT NULL CONSTRAINT PK_IfmRateFinanziamenti PRIMARY KEY,
    mese                        DATE NULL,
    id_finanziamento            NVARCHAR(400) NULL,
    rata                        DECIMAL(38,18) NULL,
    quota_interessi             DECIMAL(38,18) NULL,
    quota_capitale              DECIMAL(38,18) NULL
);
GO

/* Piano dei finanziamenti con interessi e quota capitale per rata (dall'Excel dei finanziamenti del cruscotto).
   Vuote = il cruscotto stima la divisione dal debito residuo e dal tasso. */
IF COL_LENGTH(N'ifm.RateFinanziamenti', N'quota_interessi') IS NULL ALTER TABLE ifm.RateFinanziamenti ADD quota_interessi DECIMAL(38,18) NULL;
IF COL_LENGTH(N'ifm.RateFinanziamenti', N'quota_capitale') IS NULL ALTER TABLE ifm.RateFinanziamenti ADD quota_capitale DECIMAL(38,18) NULL;
GO

/* Periodicità della rata in mesi (1 mensile, 3 trimestrale, 6 semestrale), dall'Excel dei finanziamenti */
IF COL_LENGTH(N'ifm.Finanziamenti', N'periodicita_rata_in_mesi') IS NULL ALTER TABLE ifm.Finanziamenti ADD periodicita_rata_in_mesi DECIMAL(38,18) NULL;
GO

IF OBJECT_ID(N'ifm.Fidi') IS NULL
CREATE TABLE ifm.Fidi (
    riga                        INT NOT NULL CONSTRAINT PK_IfmFidi PRIMARY KEY,
    categoria                   NVARCHAR(400) NULL,
    forma_tecnica               NVARCHAR(400) NULL,
    banca                       NVARCHAR(400) NULL,
    accordato                   DECIMAL(38,18) NULL,
    utilizzato                  DECIMAL(38,18) NULL,
    garanzia                    NVARCHAR(400) NULL,
    importo_garanzia            DECIMAL(38,18) NULL
);
GO

IF OBJECT_ID(N'ifm.ErarioDebito2026') IS NULL
CREATE TABLE ifm.ErarioDebito2026 (
    riga                        INT NOT NULL CONSTRAINT PK_IfmErarioDebito2026 PRIMARY KEY,
    componente                  NVARCHAR(400) NULL,
    periodo                     NVARCHAR(400) NULL,
    importo                     DECIMAL(38,18) NULL,
    stato                       NVARCHAR(400) NULL
);
GO

IF OBJECT_ID(N'ifm.Parametri') IS NULL
CREATE TABLE ifm.Parametri (
    riga                        INT NOT NULL CONSTRAINT PK_IfmParametri PRIMARY KEY,
    chiave                      NVARCHAR(400) NOT NULL,
    valore                      NVARCHAR(400) NULL,
    descrizione                 NVARCHAR(1000) NULL,
    CONSTRAINT UX_IfmParametri_Chiave UNIQUE (chiave)
);
GO

IF OBJECT_ID(N'ifm.ParametriAnnui') IS NULL
CREATE TABLE ifm.ParametriAnnui (
    riga                        INT NOT NULL CONSTRAINT PK_IfmParametriAnnui PRIMARY KEY,
    anno                        DECIMAL(38,18) NOT NULL,
    aliquota_fiscale            DECIMAL(38,18) NULL,
    credito_rs                  DECIMAL(38,18) NULL,
    f24_figurativo_personale    DECIMAL(38,18) NULL,
    interessi_mutui             DECIMAL(38,18) NULL,
    interessi_leasing           DECIMAL(38,18) NULL,
    interessi_deducibili_extra  DECIMAL(38,18) NULL,
    quota_saldo_corrente_iva    DECIMAL(38,18) NULL,
    CONSTRAINT UX_IfmParametriAnnui_Anno UNIQUE (anno)
);
GO

IF OBJECT_ID(N'ifm.StrategiaPiano') IS NULL
CREATE TABLE ifm.StrategiaPiano (
    riga                        INT NOT NULL CONSTRAINT PK_IfmStrategiaPiano PRIMARY KEY,
    anno                        DECIMAL(38,18) NOT NULL,
    liquidita_esercizio         DECIMAL(38,18) NULL,
    cuscinetto_minimo           DECIMAL(38,18) NULL,
    rimborso_tributario         DECIMAL(38,18) NULL,
    rimborso_bancario           DECIMAL(38,18) NULL,
    rateizzazioni_incluse       DECIMAL(38,18) NULL,
    rate_ml_ordinarie           DECIMAL(38,18) NULL,
    azione                      NVARCHAR(1000) NULL,
    CONSTRAINT UX_IfmStrategiaPiano_Anno UNIQUE (anno)
);
GO

IF OBJECT_ID(N'ifm.StrategiaVoci') IS NULL
CREATE TABLE ifm.StrategiaVoci (
    riga                        INT NOT NULL CONSTRAINT PK_IfmStrategiaVoci PRIMARY KEY,
    anno                        DECIMAL(38,18) NULL,
    voce                        NVARCHAR(400) NULL,
    importo                     DECIMAL(38,18) NULL,
    natura                      NVARCHAR(40) NULL
);
GO

IF OBJECT_ID(N'ifm.TesoreriaGiornaliera') IS NULL
CREATE TABLE ifm.TesoreriaGiornaliera (
    riga                        INT NOT NULL CONSTRAINT PK_IfmTesoreriaGiornaliera PRIMARY KEY,
    data                        DATE NULL,
    sezione                     NVARCHAR(40) NULL,
    voce                        NVARCHAR(400) NULL,
    importo                     DECIMAL(38,18) NULL
);
GO

IF OBJECT_ID(N'ifm.TesoreriaRighe') IS NULL
CREATE TABLE ifm.TesoreriaRighe (
    riga                        INT NOT NULL CONSTRAINT PK_IfmTesoreriaRighe PRIMARY KEY,
    codice                      NVARCHAR(400) NOT NULL,
    etichetta                   NVARCHAR(400) NULL,
    sezione                     NVARCHAR(40) NULL,
    banca                       NVARCHAR(400) NULL,
    anticipo                    NVARCHAR(40) NULL,
    ordine                      DECIMAL(38,18) NULL,
    CONSTRAINT UX_IfmTesoreriaRighe_Codice UNIQUE (codice)
);
GO

IF OBJECT_ID(N'ifm.TesoreriaPrevisione') IS NULL
CREATE TABLE ifm.TesoreriaPrevisione (
    riga                        INT NOT NULL CONSTRAINT PK_IfmTesoreriaPrevisione PRIMARY KEY,
    data                        DATE NULL,
    codice                      NVARCHAR(400) NULL,
    importo                     DECIMAL(38,18) NULL
);
GO

IF OBJECT_ID(N'ifm.Fornitori') IS NULL
CREATE TABLE ifm.Fornitori (
    riga                        INT NOT NULL CONSTRAINT PK_IfmFornitori PRIMARY KEY,
    ragione_sociale             NVARCHAR(400) NULL,
    codice                      NVARCHAR(400) NULL,
    saldo                       DECIMAL(38,18) NULL,
    saldo_rettificato           DECIMAL(38,18) NULL,
    saldo_prospettico           DECIMAL(38,18) NULL,
    pagamenti_non_registrati    DECIMAL(38,18) NULL,
    pagamenti_da_effettuare     DECIMAL(38,18) NULL,
    note_credito_da_ricevere    DECIMAL(38,18) NULL,
    fatture_in_arrivo           DECIMAL(38,18) NULL,
    note                        NVARCHAR(1000) NULL
);
GO

IF OBJECT_ID(N'ifm.Immobili') IS NULL
CREATE TABLE ifm.Immobili (
    riga                        INT NOT NULL CONSTRAINT PK_IfmImmobili PRIMARY KEY,
    tipo                        NVARCHAR(400) NULL,
    indirizzo                   NVARCHAR(400) NULL,
    comune                      NVARCHAR(400) NULL,
    mq                          DECIMAL(38,18) NULL,
    valore_commerciale          DECIMAL(38,18) NULL,
    titolo                      NVARCHAR(400) NULL,
    gravami                     NVARCHAR(1000) NULL
);
GO

/* Registro dei caricamenti: quando e da dove sono arrivati i dati di ogni tabella */
IF OBJECT_ID(N'ifm.DatiCaricamenti') IS NULL
CREATE TABLE ifm.DatiCaricamenti (
    Tabella       VARCHAR(60)    NOT NULL CONSTRAINT PK_IfmDatiCaricamenti PRIMARY KEY,
    Righe         INT            NOT NULL,
    Origine       NVARCHAR(400)  NULL,
    CaricatiDa    NVARCHAR(200)  NULL,
    CaricatiIl    DATETIME2(0)   NOT NULL CONSTRAINT DF_IfmDatiCaricamenti_Il DEFAULT (SYSUTCDATETIME())
);
GO
