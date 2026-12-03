/* =====================================================================
   BERP — gestionale contabile di Active Network (marchio Beactive)
   Tutte le tabelle stanno nello schema "berp". I nomi delle colonne sono
   quelli che l'interfaccia di BERP si aspetta nelle risposte JSON (camelCase),
   così le righe lette con Dapper si restituiscono senza conversioni.
   Idempotente: crea solo ciò che manca, non cancella e non modifica mai dati.
   ===================================================================== */

IF SCHEMA_ID(N'berp') IS NULL EXEC(N'CREATE SCHEMA berp AUTHORIZATION dbo');
GO

/* ---------------- Piano dei conti e tabelle di base ---------------- */
IF OBJECT_ID(N'berp.Conti') IS NULL
CREATE TABLE berp.Conti (
    id             INT IDENTITY(1,1) CONSTRAINT PK_BerpConti PRIMARY KEY,
    codice         VARCHAR(30)   NOT NULL CONSTRAINT UQ_BerpConti_Codice UNIQUE,
    descrizione    NVARCHAR(200) NOT NULL,
    livello        TINYINT       NOT NULL,
    sezione        CHAR(1)       NULL,         -- A attivo, P passivo, C costi, R ricavi, O ordine
    tipo           CHAR(1)       NULL,         -- G generico, C clienti, F fornitori…
    cee            VARCHAR(30)   NULL,         -- voce dello schema CEE
    ceeOpposto     VARCHAR(30)   NULL,         -- voce CEE se il saldo è di segno opposto
    movimentabile  BIT           NOT NULL CONSTRAINT DF_BerpConti_Mov DEFAULT (1),
    attivo         BIT           NOT NULL CONSTRAINT DF_BerpConti_Att DEFAULT (1)
);
GO

IF OBJECT_ID(N'berp.SchemaCee') IS NULL
CREATE TABLE berp.SchemaCee (
    codice       VARCHAR(30)   NOT NULL CONSTRAINT PK_BerpSchemaCee PRIMARY KEY,
    prospetto    VARCHAR(5)    NOT NULL,       -- SPA, SPP, CE
    ordine       INT           NOT NULL,
    livello      TINYINT       NOT NULL,
    descrizione  NVARCHAR(300) NOT NULL
);
GO

IF OBJECT_ID(N'berp.CodiciIva') IS NULL
CREATE TABLE berp.CodiciIva (
    id                   INT IDENTITY(1,1) CONSTRAINT PK_BerpCodiciIva PRIMARY KEY,
    codice               VARCHAR(10)   NOT NULL CONSTRAINT UQ_BerpCodiciIva UNIQUE,
    descrizione          NVARCHAR(200) NOT NULL,
    aliquota             DECIMAL(5,2)  NOT NULL CONSTRAINT DF_BerpCodiciIva_Aliq DEFAULT (0),
    natura               VARCHAR(10)   NULL,
    percDetraibile       DECIMAL(5,2)  NOT NULL CONSTRAINT DF_BerpCodiciIva_Det DEFAULT (100),
    tipo                 VARCHAR(5)    NULL,
    esigibilitaIVA       CHAR(1)       NULL,
    riferimentoNormativo NVARCHAR(200) NULL,
    inLIPE               BIT           NOT NULL CONSTRAINT DF_BerpCodiciIva_Lipe DEFAULT (1),
    bollo                BIT           NOT NULL CONSTRAINT DF_BerpCodiciIva_Bollo DEFAULT (0),
    attivo               BIT           NOT NULL CONSTRAINT DF_BerpCodiciIva_Att DEFAULT (1)
);
GO

IF OBJECT_ID(N'berp.RegistriIva') IS NULL
CREATE TABLE berp.RegistriIva (
    id           INT IDENTITY(1,1) CONSTRAINT PK_BerpRegistriIva PRIMARY KEY,
    codice       VARCHAR(10)   NOT NULL CONSTRAINT UQ_BerpRegistriIva UNIQUE,
    descrizione  NVARCHAR(200) NOT NULL,
    tipo         CHAR(1)       NOT NULL,       -- V vendite, A acquisti, C corrispettivi
    sezionale    VARCHAR(10)   NOT NULL CONSTRAINT DF_BerpRegistriIva_Sez DEFAULT (''),
    attivo       BIT           NOT NULL CONSTRAINT DF_BerpRegistriIva_Att DEFAULT (1)
);
GO

IF OBJECT_ID(N'berp.Causali') IS NULL
CREATE TABLE berp.Causali (
    id                 INT IDENTITY(1,1) CONSTRAINT PK_BerpCausali PRIMARY KEY,
    codice             VARCHAR(10)   NOT NULL CONSTRAINT UQ_BerpCausali UNIQUE,
    descrizione        NVARCHAR(200) NOT NULL,
    tipo               VARCHAR(5)    NULL,
    registroIVAId      INT           NULL,
    richiedeAnagrafica BIT           NOT NULL CONSTRAINT DF_BerpCausali_Ana DEFAULT (0),
    generaScadenze     BIT           NOT NULL CONSTRAINT DF_BerpCausali_Sca DEFAULT (0),
    attivo             BIT           NOT NULL CONSTRAINT DF_BerpCausali_Att DEFAULT (1)
);
GO

IF OBJECT_ID(N'berp.Banche') IS NULL
CREATE TABLE berp.Banche (
    id             INT IDENTITY(1,1) CONSTRAINT PK_BerpBanche PRIMARY KEY,
    codice         VARCHAR(10)   NOT NULL CONSTRAINT UQ_BerpBanche UNIQUE,
    descrizione    NVARCHAR(200) NOT NULL,
    iban           VARCHAR(34)   NULL,
    bic            VARCHAR(11)   NULL,
    contoId        INT           NULL,
    creditorIdSDD  VARCHAR(35)   NULL,
    codiceCUC      VARCHAR(20)   NULL,
    attivo         BIT           NOT NULL CONSTRAINT DF_BerpBanche_Att DEFAULT (1)
);
GO

IF OBJECT_ID(N'berp.CondizioniPagamento') IS NULL
CREATE TABLE berp.CondizioniPagamento (
    id                 INT IDENTITY(1,1) CONSTRAINT PK_BerpCondPag PRIMARY KEY,
    codice             VARCHAR(20)   NOT NULL CONSTRAINT UQ_BerpCondPag UNIQUE,
    descrizione        NVARCHAR(200) NOT NULL,
    modalitaPagamento  VARCHAR(5)    NULL,
    fineMese           BIT           NOT NULL CONSTRAINT DF_BerpCondPag_FM DEFAULT (0),
    giornoFisso        TINYINT       NULL,
    attivo             BIT           NOT NULL CONSTRAINT DF_BerpCondPag_Att DEFAULT (1),
    rate               NVARCHAR(MAX) NOT NULL CONSTRAINT DF_BerpCondPag_Rate DEFAULT (N'[]')  -- JSON [{numeroRata,giorni,percentuale}]
);
GO

IF OBJECT_ID(N'berp.Esercizi') IS NULL
CREATE TABLE berp.Esercizi (
    anno   SMALLINT NOT NULL CONSTRAINT PK_BerpEsercizi PRIMARY KEY,
    stato  CHAR(1)  NOT NULL CONSTRAINT DF_BerpEsercizi_Stato DEFAULT ('A')   -- A aperto, C chiuso
);
GO

/* Parametri dell'azienda: una sola riga, i campi in JSON (sono tanti e cambiano raramente). */
IF OBJECT_ID(N'berp.Parametri') IS NULL
CREATE TABLE berp.Parametri (
    id     INT           NOT NULL CONSTRAINT PK_BerpParametri PRIMARY KEY CONSTRAINT CK_BerpParametri_Uno CHECK (id = 1),
    dati   NVARCHAR(MAX) NOT NULL
);
GO

/* ---------------- Anagrafiche clienti e fornitori ---------------- */
IF OBJECT_ID(N'berp.Anagrafiche') IS NULL
CREATE TABLE berp.Anagrafiche (
    id                      INT           NOT NULL CONSTRAINT PK_BerpAnagrafiche PRIMARY KEY,
    tipo                    CHAR(1)       NOT NULL,     -- C cliente, F fornitore, E entrambi
    ragioneSociale          NVARCHAR(300) NOT NULL,
    nome                    NVARCHAR(100) NULL,
    cognome                 NVARCHAR(100) NULL,
    partitaIVA              VARCHAR(30)   NULL,
    codiceFiscale           VARCHAR(30)   NULL,
    indirizzo               NVARCHAR(300) NULL,
    cap                     VARCHAR(10)   NULL,
    comune                  NVARCHAR(100) NULL,
    provincia               VARCHAR(5)    NULL,
    nazione                 VARCHAR(2)    NULL,
    idPaese                 VARCHAR(2)    NULL,
    email                   NVARCHAR(200) NULL,
    pec                     NVARCHAR(200) NULL,
    codiceDestinatario      VARCHAR(10)   NULL,
    iban                    VARCHAR(34)   NULL,
    mandatoSDD              VARCHAR(50)   NULL,
    dataMandato             DATE          NULL,
    sequenzaSDD             VARCHAR(5)    NULL,
    contoContropartitaId    INT           NULL,
    condizionePagamentoId   INT           NULL,
    aliquotaRitenuta        DECIMAL(5,2)  NULL,
    personaFisica           BIT           NOT NULL CONSTRAINT DF_BerpAna_PF DEFAULT (0),
    splitPayment            BIT           NOT NULL CONSTRAINT DF_BerpAna_SP DEFAULT (0),
    pubblicaAmministrazione BIT           NOT NULL CONSTRAINT DF_BerpAna_PA DEFAULT (0),
    soggettoRitenuta        BIT           NOT NULL CONSTRAINT DF_BerpAna_Rit DEFAULT (0),
    extKey                  VARCHAR(50)   NULL,         -- chiave nel CRM
    note                    NVARCHAR(1000) NULL,
    attivo                  BIT           NOT NULL CONSTRAINT DF_BerpAna_Att DEFAULT (1)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpAnagrafiche_Ragione')
CREATE INDEX IX_BerpAnagrafiche_Ragione ON berp.Anagrafiche (tipo, ragioneSociale);
GO

/* ---------------- Prima nota ---------------- */
IF OBJECT_ID(N'berp.Movimenti') IS NULL
CREATE TABLE berp.Movimenti (
    id                  INT           NOT NULL CONSTRAINT PK_BerpMovimenti PRIMARY KEY,
    anno                SMALLINT      NOT NULL,
    numeroRegistrazione INT           NOT NULL,
    dataRegistrazione   DATE          NOT NULL,
    causaleCodice       VARCHAR(10)   NOT NULL,
    descrizione         NVARCHAR(500) NOT NULL,
    anagraficaId        INT           NULL,
    ragioneSociale      NVARCHAR(300) NULL,
    numeroDocumento     NVARCHAR(50)  NULL,
    dataDocumento       DATE          NULL,
    protocollo          INT           NULL,
    registroIVAId       INT           NULL,
    dataCompetenzaIVA   DATE          NULL,
    totale              DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpMov_Tot DEFAULT (0),
    origine             VARCHAR(10)   NOT NULL,     -- MAN, SYSDAT, ASSEST, FIN, BAN, CRM…
    creatoDa            NVARCHAR(100) NULL,
    creatoIl            DATETIME2(0)  NOT NULL CONSTRAINT DF_BerpMov_Creato DEFAULT (SYSUTCDATETIME())
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpMovimenti_Data')
CREATE INDEX IX_BerpMovimenti_Data ON berp.Movimenti (dataRegistrazione, id);
GO

IF OBJECT_ID(N'berp.MovimentiRighe') IS NULL
CREATE TABLE berp.MovimentiRighe (
    movimentoId   INT           NOT NULL CONSTRAINT FK_BerpMovRighe_Mov REFERENCES berp.Movimenti(id),
    riga          INT           NOT NULL,
    conto         VARCHAR(30)   NOT NULL,     -- codice del conto (come nel giornale)
    anagraficaId  INT           NULL,
    dare          DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpMovRighe_Dare DEFAULT (0),
    avere         DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpMovRighe_Avere DEFAULT (0),
    descrizione   NVARCHAR(500) NULL,
    CONSTRAINT PK_BerpMovimentiRighe PRIMARY KEY (movimentoId, riga)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpMovRighe_Conto')
CREATE INDEX IX_BerpMovRighe_Conto ON berp.MovimentiRighe (conto) INCLUDE (dare, avere);
GO

IF OBJECT_ID(N'berp.MovimentiIva') IS NULL
CREATE TABLE berp.MovimentiIva (
    movimentoId          INT           NOT NULL CONSTRAINT FK_BerpMovIva_Mov REFERENCES berp.Movimenti(id),
    riga                 INT           NOT NULL,
    registro             VARCHAR(10)   NULL,     -- codice registro (VCR, ACQ…)
    tipoRegistro         CHAR(1)       NULL,     -- V / A
    codiceIva            VARCHAR(10)   NULL,
    imponibile           DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpMovIva_Imp DEFAULT (0),
    imposta              DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpMovIva_Iva DEFAULT (0),
    impostaIndetraibile  DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpMovIva_Ind DEFAULT (0),
    split                BIT           NOT NULL CONSTRAINT DF_BerpMovIva_Split DEFAULT (0),
    reverseCharge        BIT           NOT NULL CONSTRAINT DF_BerpMovIva_RC DEFAULT (0),
    numeroDocumenti      INT           NULL,
    CONSTRAINT PK_BerpMovimentiIva PRIMARY KEY (movimentoId, riga)
);
GO

/* Registro IVA importato dal gestionale precedente (Sysdat), riga per riga. */
IF OBJECT_ID(N'berp.RegistroIvaStorico') IS NULL
CREATE TABLE berp.RegistroIvaStorico (
    id                   INT IDENTITY(1,1) CONSTRAINT PK_BerpRegIvaSto PRIMARY KEY,
    registro             VARCHAR(10)   NOT NULL,
    tipoRegistro         CHAR(1)       NOT NULL,
    protocollo           INT           NULL,
    dataRegistrazione    DATE          NOT NULL,
    numeroDocumento      NVARCHAR(50)  NULL,
    dataDocumento        DATE          NULL,
    ragioneSociale       NVARCHAR(300) NULL,
    codiceIVA            VARCHAR(10)   NULL,
    aliquota             DECIMAL(5,2)  NULL,
    imponibile           DECIMAL(15,2) NOT NULL,
    imposta              DECIMAL(15,2) NOT NULL,
    impostaIndetraibile  DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpRegIvaSto_Ind DEFAULT (0)
);
GO

/* Prima nota analitica di tesoreria del gestionale precedente (righe per conto banca). */
IF OBJECT_ID(N'berp.PrimaNotaStorico') IS NULL
CREATE TABLE berp.PrimaNotaStorico (
    id            INT IDENTITY(1,1) CONSTRAINT PK_BerpPrimaNotaSto PRIMARY KEY,
    registrazione INT           NULL,
    data          DATE          NOT NULL,
    conto         NVARCHAR(200) NULL,
    importo       DECIMAL(15,2) NOT NULL,
    controparte   NVARCHAR(300) NULL,
    descrizione   NVARCHAR(500) NULL,
    categoria     NVARCHAR(100) NULL,
    interno       BIT           NOT NULL CONSTRAINT DF_BerpPNS_Int DEFAULT (0),
    versamento    BIT           NOT NULL CONSTRAINT DF_BerpPNS_Ver DEFAULT (0),
    rettifica     BIT           NOT NULL CONSTRAINT DF_BerpPNS_Ret DEFAULT (0),
    storno        BIT           NOT NULL CONSTRAINT DF_BerpPNS_Sto DEFAULT (0)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpPrimaNotaSto_Data')
CREATE INDEX IX_BerpPrimaNotaSto_Data ON berp.PrimaNotaStorico (data);
GO

/* ---------------- Fatture ---------------- */
IF OBJECT_ID(N'berp.FattureAttive') IS NULL
CREATE TABLE berp.FattureAttive (
    id               INT           NOT NULL CONSTRAINT PK_BerpFattAtt PRIMARY KEY,
    registroIVAId    INT           NULL,
    anno             SMALLINT      NOT NULL,
    numero           INT           NULL,
    numeroCompleto   NVARCHAR(50)  NOT NULL,
    data             DATE          NOT NULL,
    tipoDocumento    VARCHAR(5)    NOT NULL CONSTRAINT DF_BerpFattAtt_Tipo DEFAULT ('TD01'),
    anagraficaId     INT           NULL,
    extKeyCliente    VARCHAR(50)   NULL,
    ragioneSociale   NVARCHAR(300) NULL,
    partitaIVA       VARCHAR(30)   NULL,
    imponibile       DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFattAtt_Imp DEFAULT (0),
    imposta          DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFattAtt_Iva DEFAULT (0),
    importoBollo     DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFattAtt_Bollo DEFAULT (0),
    totale           DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFattAtt_Tot DEFAULT (0),
    stato            VARCHAR(20)   NOT NULL CONSTRAINT DF_BerpFattAtt_Stato DEFAULT ('BOZZA'),
    origine          VARCHAR(10)   NULL,       -- CRM, FEXML, MAN
    divisa           CHAR(3)       NOT NULL CONSTRAINT DF_BerpFattAtt_Div DEFAULT ('EUR'),
    modalita         NVARCHAR(50)  NULL,
    scadenza         DATE          NULL,
    incasso          NVARCHAR(30)  NULL,
    incassoNota      NVARCHAR(500) NULL,
    movimentoId      INT           NULL,
    movimentoBancaId INT           NULL,
    statoContabile   NVARCHAR(50)  NULL,
    nomeFileXML      NVARCHAR(200) NULL,
    nLinee           INT           NULL,
    riepilogo        BIT           NOT NULL CONSTRAINT DF_BerpFattAtt_Riep DEFAULT (0),  -- riga riepilogativa (non un documento)
    ndoc             INT           NULL,
    condizionePagamentoId INT      NULL,
    note             NVARCHAR(1000) NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpFattAtt_Data')
CREATE INDEX IX_BerpFattAtt_Data ON berp.FattureAttive (anno, data) INCLUDE (numeroCompleto, ragioneSociale, totale, stato);
GO

IF OBJECT_ID(N'berp.FattureAttiveRighe') IS NULL
CREATE TABLE berp.FattureAttiveRighe (
    fatturaId       INT            NOT NULL CONSTRAINT FK_BerpFattAttRighe REFERENCES berp.FattureAttive(id),
    numeroLinea     INT            NOT NULL,
    descrizione     NVARCHAR(1000) NULL,
    quantita        DECIMAL(15,4)  NOT NULL CONSTRAINT DF_BerpFAR_Q DEFAULT (1),
    unitaMisura     NVARCHAR(10)   NULL,
    prezzoUnitario  DECIMAL(15,4)  NOT NULL CONSTRAINT DF_BerpFAR_P DEFAULT (0),
    scontoPerc      DECIMAL(5,2)   NOT NULL CONSTRAINT DF_BerpFAR_S DEFAULT (0),
    aliquota        DECIMAL(5,2)   NULL,
    codiceIVAId     INT            NULL,
    contoRicavoId   INT            NULL,
    competenzaDa    DATE           NULL,
    competenzaA     DATE           NULL,
    CONSTRAINT PK_BerpFattureAttiveRighe PRIMARY KEY (fatturaId, numeroLinea)
);
GO

IF OBJECT_ID(N'berp.FatturePassive') IS NULL
CREATE TABLE berp.FatturePassive (
    id                     INT           NOT NULL CONSTRAINT PK_BerpFattPass PRIMARY KEY,
    nomeFile               NVARCHAR(200) NULL,
    fornitoreId            INT           NULL,
    partitaIVAFornitore    VARCHAR(30)   NULL,
    denominazioneFornitore NVARCHAR(300) NULL,
    tipoDocumento          VARCHAR(5)    NOT NULL CONSTRAINT DF_BerpFattPass_Tipo DEFAULT ('TD01'),
    numero                 NVARCHAR(50)  NULL,
    data                   DATE          NOT NULL,
    imponibile             DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFattPass_Imp DEFAULT (0),
    imposta                DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFattPass_Iva DEFAULT (0),
    totale                 DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFattPass_Tot DEFAULT (0),
    ritenutaImporto        DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFattPass_Rit DEFAULT (0),
    stato                  CHAR(1)       NOT NULL CONSTRAINT DF_BerpFattPass_Stato DEFAULT ('D'),  -- D da registrare, I registrata…
    categoria              NVARCHAR(100) NULL,
    movimentoId            INT           NULL,
    scadenzeDoc            NVARCHAR(MAX) NULL,   -- JSON delle scadenze lette dall'XML
    xml                    NVARCHAR(MAX) NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpFattPass_Data')
CREATE INDEX IX_BerpFattPass_Data ON berp.FatturePassive (data);
GO

IF OBJECT_ID(N'berp.FatturePassiveRiepiloghi') IS NULL
CREATE TABLE berp.FatturePassiveRiepiloghi (
    id            INT IDENTITY(1,1) CONSTRAINT PK_BerpFattPassRiep PRIMARY KEY,
    fatturaId     INT           NOT NULL CONSTRAINT FK_BerpFattPassRiep REFERENCES berp.FatturePassive(id),
    aliquota      DECIMAL(5,2)  NULL,
    natura        VARCHAR(10)   NULL,
    imponibile    DECIMAL(15,2) NOT NULL,
    imposta       DECIMAL(15,2) NOT NULL,
    codice        VARCHAR(10)   NULL,        -- codice IVA
    conto         VARCHAR(30)   NULL         -- conto di costo
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpFattPassRiep_Fattura')
CREATE INDEX IX_BerpFattPassRiep_Fattura ON berp.FatturePassiveRiepiloghi (fatturaId);
GO

/* ---------------- Scadenzario ---------------- */
IF OBJECT_ID(N'berp.Scadenze') IS NULL
CREATE TABLE berp.Scadenze (
    id                 INT           NOT NULL CONSTRAINT PK_BerpScadenze PRIMARY KEY,
    anagraficaId       INT           NULL,
    tipo               CHAR(1)       NOT NULL,      -- C crediti verso clienti, F debiti verso fornitori
    movimentoId        INT           NULL,
    numeroDocumento    NVARCHAR(50)  NULL,
    dataDocumento      DATE          NULL,
    tipoDocumento      VARCHAR(5)    NULL,
    numeroRata         INT           NOT NULL CONSTRAINT DF_BerpSca_Rata DEFAULT (1),
    dataScadenza       DATE          NOT NULL,
    importo            DECIMAL(15,2) NOT NULL,
    importoPagato      DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpSca_Pag DEFAULT (0),
    residuo            DECIMAL(15,2) NOT NULL,
    modalitaPagamento  VARCHAR(5)    NULL,
    stato              CHAR(1)       NOT NULL CONSTRAINT DF_BerpSca_Stato DEFAULT ('A'),  -- A aperta, P parziale, S saldata
    livelloSollecito   TINYINT       NOT NULL CONSTRAINT DF_BerpSca_Soll DEFAULT (0),
    ragioneSociale     NVARCHAR(300) NULL,
    email              NVARCHAR(200) NULL,
    motivo             NVARCHAR(300) NULL,
    banca              NVARCHAR(100) NULL,
    abbinata           BIT           NULL,
    dataPagamento      DATE          NULL,
    pagatoCon          NVARCHAR(100) NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpScadenze_Tipo')
CREATE INDEX IX_BerpScadenze_Tipo ON berp.Scadenze (tipo, stato, dataScadenza);
GO

IF OBJECT_ID(N'berp.IbanFornitori') IS NULL
CREATE TABLE berp.IbanFornitori (
    anagraficaId INT           NOT NULL CONSTRAINT PK_BerpIbanForn PRIMARY KEY,
    iban         VARCHAR(34)   NOT NULL,
    fonte        NVARCHAR(200) NULL,
    bonifici     INT           NULL
);
GO

/* ---------------- Banche: estratti conto e connettori ---------------- */
IF OBJECT_ID(N'berp.Estratto') IS NULL
CREATE TABLE berp.Estratto (
    id              INT           NOT NULL CONSTRAINT PK_BerpEstratto PRIMARY KEY,
    bancaId         INT           NOT NULL,
    dataOperazione  DATE          NOT NULL,
    dataValuta      DATE          NULL,
    descrizione     NVARCHAR(1000) NULL,
    importo         DECIMAL(15,2) NOT NULL,
    stato           CHAR(1)       NOT NULL CONSTRAINT DF_BerpEstr_Stato DEFAULT ('N'),   -- N da riconciliare, R riconciliato, I ignorato
    classe          VARCHAR(30)   NULL,
    controparte     NVARCHAR(300) NULL,
    causaleAbi      VARCHAR(5)    NULL,
    chiave          NVARCHAR(900) NULL,         -- chiave anti-doppione dei flussi CBI
    movimentoFin    INT           NULL          -- registrazione di finanziamento collegata
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpEstratto_Banca')
CREATE INDEX IX_BerpEstratto_Banca ON berp.Estratto (bancaId, dataOperazione) INCLUDE (importo, stato);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BerpEstratto_Chiave')
CREATE UNIQUE INDEX UX_BerpEstratto_Chiave ON berp.Estratto (bancaId, chiave) WHERE chiave IS NOT NULL;
GO

IF OBJECT_ID(N'berp.EstrattoProposte') IS NULL
CREATE TABLE berp.EstrattoProposte (
    rigaEstrattoId INT           NOT NULL CONSTRAINT PK_BerpEstrProp PRIMARY KEY,
    proposte       NVARCHAR(MAX) NOT NULL       -- JSON
);
GO

IF OBJECT_ID(N'berp.Connettori') IS NULL
CREATE TABLE berp.Connettori (
    id                 INT IDENTITY(1,1) CONSTRAINT PK_BerpConnettori PRIMARY KEY,
    codice             VARCHAR(30)   NOT NULL CONSTRAINT UQ_BerpConnettori UNIQUE,
    nome               NVARCHAR(200) NOT NULL,
    tipo               VARCHAR(30)   NOT NULL,
    bancaId            INT           NULL,
    bancaPrincipale    BIT           NOT NULL CONSTRAINT DF_BerpConn_Princ DEFAULT (0),
    cartella           NVARCHAR(400) NULL,
    cartellaElaborati  NVARCHAR(400) NULL,
    mascheraFile       NVARCHAR(50)  NULL,
    oraEsecuzione      VARCHAR(8)    NULL,
    attivo             BIT           NOT NULL CONSTRAINT DF_BerpConn_Att DEFAULT (0),
    ultimaEsecuzione   DATETIME2(0)  NULL,
    ultimoEsito        VARCHAR(10)   NULL
);
GO

IF OBJECT_ID(N'berp.ProfiliEstratto') IS NULL
CREATE TABLE berp.ProfiliEstratto (
    id                 INT IDENTITY(1,1) CONSTRAINT PK_BerpProfEstr PRIMARY KEY,
    nome               NVARCHAR(200) NOT NULL,
    separatore         NVARCHAR(5)   NOT NULL CONSTRAINT DF_BerpProfEstr_Sep DEFAULT (N';'),
    righeIntestazione  INT           NOT NULL CONSTRAINT DF_BerpProfEstr_Int DEFAULT (1),
    colData            INT           NULL,
    colValuta          INT           NULL,
    colDescrizione     INT           NULL,
    colImporto         INT           NULL,
    colDare            INT           NULL,
    colAvere           INT           NULL,
    formatoData        VARCHAR(20)   NULL,
    decimaleVirgola    BIT           NOT NULL CONSTRAINT DF_BerpProfEstr_Dec DEFAULT (1)
);
GO

IF OBJECT_ID(N'berp.ConnettoriLog') IS NULL
CREATE TABLE berp.ConnettoriLog (
    id              INT IDENTITY(1,1) CONSTRAINT PK_BerpConnLog PRIMARY KEY,
    connettoreId    INT           NOT NULL,
    dataOra         DATETIME2(0)  NOT NULL,
    origine         VARCHAR(10)   NULL,
    nomeFile        NVARCHAR(260) NULL,
    formato         NVARCHAR(50)  NULL,
    movimenti       INT           NOT NULL CONSTRAINT DF_BerpConnLog_M DEFAULT (0),
    importati       INT           NOT NULL CONSTRAINT DF_BerpConnLog_I DEFAULT (0),
    duplicati       INT           NOT NULL CONSTRAINT DF_BerpConnLog_D DEFAULT (0),
    entrate         DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpConnLog_E DEFAULT (0),
    uscite          DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpConnLog_U DEFAULT (0),
    saldoIniziale   DECIMAL(15,2) NULL,
    saldoFinale     DECIMAL(15,2) NULL,
    squadratura     DECIMAL(15,2) NULL,
    esito           VARCHAR(10)   NOT NULL,
    messaggio       NVARCHAR(MAX) NULL,
    utente          NVARCHAR(100) NULL
);
GO

/* ---------------- Finanziamenti ---------------- */
IF OBJECT_ID(N'berp.Finanziamenti') IS NULL
CREATE TABLE berp.Finanziamenti (
    id                INT IDENTITY(1,1) CONSTRAINT PK_BerpFin PRIMARY KEY,
    codice            VARCHAR(30)   NOT NULL,
    descrizione       NVARCHAR(200) NOT NULL,
    tipo              VARCHAR(20)   NOT NULL CONSTRAINT DF_BerpFin_Tipo DEFAULT ('FINANZIAMENTO'),
    ente              NVARCHAR(200) NULL,
    numeroContratto   NVARCHAR(100) NULL,
    contoDebitoId     INT           NOT NULL,
    contoBancaId      INT           NULL,
    contoInteressiId  INT           NULL,
    contoSpeseId      INT           NULL,
    dataStipula       DATE          NULL,
    dataScadenza      DATE          NULL,
    importoOriginario DECIMAL(15,2) NULL,
    tasso             DECIMAL(7,4)  NULL,
    periodicita       VARCHAR(5)    NULL,
    attivo            BIT           NOT NULL CONSTRAINT DF_BerpFin_Att DEFAULT (1),
    note              NVARCHAR(1000) NULL
);
GO

IF OBJECT_ID(N'berp.FinanziamentiVariazioni') IS NULL
CREATE TABLE berp.FinanziamentiVariazioni (
    id                    INT IDENTITY(1,1) CONSTRAINT PK_BerpFinVar PRIMARY KEY,
    finanziamentoId       INT           NOT NULL,
    data                  DATE          NOT NULL,
    tipo                  VARCHAR(15)   NOT NULL,   -- RATA, EROGAZIONE, ESTINZIONE, RETTIFICA
    quotaCapitale         DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFinVar_C DEFAULT (0),
    quotaInteressi        DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFinVar_I DEFAULT (0),
    spese                 DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpFinVar_S DEFAULT (0),
    contoBancaId          INT           NULL,
    contoContropartitaId  INT           NULL,
    descrizione           NVARCHAR(500) NULL,
    movimentoId           INT           NULL,
    estrattoContoId       INT           NULL,
    origine               VARCHAR(10)   NOT NULL CONSTRAINT DF_BerpFinVar_Or DEFAULT ('BERP')   -- SYSDAT importata, BERP inserita qui
);
GO

IF OBJECT_ID(N'berp.FinanziamentiPiano') IS NULL
CREATE TABLE berp.FinanziamentiPiano (
    id               INT IDENTITY(1,1) CONSTRAINT PK_BerpFinPiano PRIMARY KEY,
    rif              VARCHAR(20)   NOT NULL,       -- riferimento del prospetto rate (Fin.1, Fin.2…)
    mese             DATE          NOT NULL,
    importo          DECIMAL(15,2) NOT NULL,
    finanziamentoId  INT           NULL,
    fonte            NVARCHAR(200) NULL
);
GO

IF OBJECT_ID(N'berp.FinanziamentiStock') IS NULL
CREATE TABLE berp.FinanziamentiStock (
    finanziamentoId  INT           NOT NULL,
    anno             SMALLINT      NOT NULL,
    stock            DECIMAL(15,2) NULL,         -- debito residuo all'inizio dell'anno
    nota             NVARCHAR(500) NULL,
    CONSTRAINT PK_BerpFinStock PRIMARY KEY (finanziamentoId, anno)
);
GO

/* ---------------- IVA e F24 ---------------- */
IF OBJECT_ID(N'berp.LiquidazioniIva') IS NULL
CREATE TABLE berp.LiquidazioniIva (
    id                     INT IDENTITY(1,1) CONSTRAINT PK_BerpLiqIva PRIMARY KEY,
    anno                   SMALLINT      NOT NULL,
    periodo                TINYINT       NOT NULL,
    periodicita            CHAR(1)       NOT NULL CONSTRAINT DF_BerpLiq_Per DEFAULT ('M'),
    dataInizio             DATE          NOT NULL,
    dataFine               DATE          NOT NULL,
    totOperazioniAttive    DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_1 DEFAULT (0),
    totOperazioniPassive   DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_2 DEFAULT (0),
    ivaEsigibile           DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_3 DEFAULT (0),
    ivaDetratta            DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_4 DEFAULT (0),
    ivaDovuta              DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_5 DEFAULT (0),
    debitoPrecedente       DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_6 DEFAULT (0),
    creditoPrecedente      DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_7 DEFAULT (0),
    creditoAnnoPrecedente  DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_8 DEFAULT (0),
    creditiImposta         DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_9 DEFAULT (0),
    interessi              DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_10 DEFAULT (0),
    acconto                DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_11 DEFAULT (0),
    importoDaVersare       DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_12 DEFAULT (0),
    importoACredito        DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpLiq_13 DEFAULT (0),
    definitiva             BIT           NOT NULL CONSTRAINT DF_BerpLiq_Def DEFAULT (0),
    movimentoId            INT           NULL,
    f24Id                  INT           NULL,
    CONSTRAINT UQ_BerpLiqIva UNIQUE (anno, periodo)
);
GO

IF OBJECT_ID(N'berp.F24') IS NULL
CREATE TABLE berp.F24 (
    id             INT IDENTITY(1,1) CONSTRAINT PK_BerpF24 PRIMARY KEY,
    dataScadenza   DATE          NOT NULL,
    descrizione    NVARCHAR(200) NOT NULL,
    totale         DECIMAL(15,2) NOT NULL,
    stato          CHAR(1)       NOT NULL CONSTRAINT DF_BerpF24_Stato DEFAULT ('B'),   -- B bozza, P pagato
    dataPagamento  DATE          NULL,
    righe          NVARCHAR(MAX) NOT NULL CONSTRAINT DF_BerpF24_Righe DEFAULT (N'[]')    -- JSON [{codiceTributo,annoRiferimento,importoDebito,importoCredito}]
);
GO

/* ---------------- Cespiti ---------------- */
IF OBJECT_ID(N'berp.CategorieCespiti') IS NULL
CREATE TABLE berp.CategorieCespiti (
    id                      INT IDENTITY(1,1) CONSTRAINT PK_BerpCatCesp PRIMARY KEY,
    codice                  VARCHAR(20)   NOT NULL CONSTRAINT UQ_BerpCatCesp UNIQUE,
    descrizione             NVARCHAR(200) NOT NULL,
    coefficiente            DECIMAL(6,2)  NOT NULL,
    contoCespiteId          INT           NULL,
    contoFondoId            INT           NULL,
    contoAmmortamentoId     INT           NULL,
    mezzaAliquotaPrimoAnno  BIT           NOT NULL CONSTRAINT DF_BerpCatCesp_Mezza DEFAULT (1)
);
GO

IF OBJECT_ID(N'berp.Cespiti') IS NULL
CREATE TABLE berp.Cespiti (
    id             INT IDENTITY(1,1) CONSTRAINT PK_BerpCespiti PRIMARY KEY,
    codice         VARCHAR(30)   NOT NULL CONSTRAINT UQ_BerpCespiti UNIQUE,
    descrizione    NVARCHAR(300) NOT NULL,
    categoriaId    INT           NOT NULL,
    dataAcquisto   DATE          NOT NULL,
    costoStorico   DECIMAL(15,2) NOT NULL,
    fondoIniziale  DECIMAL(15,2) NOT NULL CONSTRAINT DF_BerpCespiti_Fondo DEFAULT (0),
    dataDismissione DATE         NULL,
    attivo         BIT           NOT NULL CONSTRAINT DF_BerpCespiti_Att DEFAULT (1)
);
GO

/* ---------------- Importazioni dal CRM ---------------- */
IF OBJECT_ID(N'berp.SorgentiImport') IS NULL
CREATE TABLE berp.SorgentiImport (
    id                        INT IDENTITY(1,1) CONSTRAINT PK_BerpSorgImp PRIMARY KEY,
    nome                      NVARCHAR(200) NOT NULL,
    entita                    VARCHAR(20)   NOT NULL,     -- CLIENTI, FORNITORI, FATTURE, INCASSI
    nomeDatabase              NVARCHAR(128) NULL,
    nomeSchema                NVARCHAR(128) NULL,
    nomeOggetto               NVARCHAR(128) NULL,
    campoIncrementale         NVARCHAR(128) NULL,
    ultimoValoreIncrementale  NVARCHAR(100) NULL,
    modalitaFatture           VARCHAR(20)   NULL,
    registroIVAId             INT           NULL,
    attivo                    BIT           NOT NULL CONSTRAINT DF_BerpSorgImp_Att DEFAULT (1),
    mappa                     NVARCHAR(MAX) NOT NULL CONSTRAINT DF_BerpSorgImp_Mappa DEFAULT (N'[]')   -- JSON
);
GO

IF OBJECT_ID(N'berp.ImportLog') IS NULL
CREATE TABLE berp.ImportLog (
    id           INT IDENTITY(1,1) CONSTRAINT PK_BerpImpLog PRIMARY KEY,
    sorgenteId   INT           NOT NULL,
    dataInizio   DATETIME2(0)  NOT NULL,
    letti        INT           NOT NULL CONSTRAINT DF_BerpImpLog_L DEFAULT (0),
    inseriti     INT           NOT NULL CONSTRAINT DF_BerpImpLog_I DEFAULT (0),
    aggiornati   INT           NOT NULL CONSTRAINT DF_BerpImpLog_A DEFAULT (0),
    scartati     INT           NOT NULL CONSTRAINT DF_BerpImpLog_S DEFAULT (0),
    esito        VARCHAR(10)   NOT NULL,
    simulazione  BIT           NOT NULL CONSTRAINT DF_BerpImpLog_Sim DEFAULT (0),
    errori       NVARCHAR(MAX) NOT NULL CONSTRAINT DF_BerpImpLog_Err DEFAULT (N'[]')   -- JSON
);
GO

/* ---------------- Registro dei caricamenti dei dati ---------------- */
IF OBJECT_ID(N'berp.DatiCaricamenti') IS NULL
CREATE TABLE berp.DatiCaricamenti (
    id        INT IDENTITY(1,1) CONSTRAINT PK_BerpDatiCar PRIMARY KEY,
    tabella   NVARCHAR(100) NOT NULL,
    righe     INT           NOT NULL,
    origine   NVARCHAR(400) NULL,
    utente    NVARCHAR(100) NULL,
    il        DATETIME2(0)  NOT NULL CONSTRAINT DF_BerpDatiCar_Il DEFAULT (SYSUTCDATETIME())
);
GO

/* Profili predefiniti per l'import dell'estratto conto da CSV: solo se la tabella è vuota. */
IF NOT EXISTS (SELECT 1 FROM berp.ProfiliEstratto)
INSERT INTO berp.ProfiliEstratto (nome, separatore, righeIntestazione, colData, colValuta, colDescrizione, colImporto, colDare, colAvere, formatoData, decimaleVirgola)
VALUES (N'CSV standard (Data;Valuta;Descrizione;Importo)', N';', 1, 1, 2, 3, 4, NULL, NULL, 'DD/MM/YYYY', 1),
       (N'CSV con Dare/Avere separati', N';', 1, 1, 2, 3, NULL, 4, 5, 'DD/MM/YYYY', 1);
GO

/* ---------------- Incassi delle fatture attive importati da CSV (pagina /incassi) ----------------
   Una riga per fattura incassata dall'import: impedisce di incassarla due volte. */
IF OBJECT_ID(N'berp.IncassiImportati') IS NULL
CREATE TABLE berp.IncassiImportati (
    fatturaId      INT           NOT NULL CONSTRAINT PK_BerpIncassiImportati PRIMARY KEY,
    movimentoId    INT           NOT NULL,
    dataPagamento  DATE          NOT NULL,
    importo        DECIMAL(15,2) NOT NULL,
    contoId        INT           NOT NULL,
    banca          NVARCHAR(200) NULL,
    modo           NVARCHAR(30)  NULL,
    utente         NVARCHAR(100) NULL,
    registratoIl   DATETIME2(0)  NOT NULL CONSTRAINT DF_BerpIncImp_Quando DEFAULT (SYSUTCDATETIME())
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpIncassiImportati_Mov')
CREATE INDEX IX_BerpIncassiImportati_Mov ON berp.IncassiImportati (movimentoId);
GO

/* ---------------- Dettaglio fatture passive (pagina /dettaglio-fatture-passive) ----------------
   Fatture dei fornitori caricate a mano (XML FatturaPA, .p7m, .zip) con testata, righe di dettaglio,
   riepiloghi IVA e pagamenti. Una fattura (fornitore + tipo + numero + data) si carica una volta sola.
   fatturaPassivaId la collega alla fattura in berp.FatturePassive (pagina Fatture passive SDI), quando c'è. */
IF OBJECT_ID(N'berp.FattureFornitori') IS NULL
CREATE TABLE berp.FattureFornitori (
    id                     INT IDENTITY(1,1) CONSTRAINT PK_BerpFattForn PRIMARY KEY,
    nomeFile               NVARCHAR(400)  NULL,
    hashFile               CHAR(64)       NULL,          -- SHA-256 dell'XML
    indiceNelFile          INT            NOT NULL CONSTRAINT DF_BerpFattForn_Ind DEFAULT (1),
    idFiscaleFornitore     VARCHAR(40)    NOT NULL,      -- paese + partita IVA (es. IT01234567890)
    partitaIVAFornitore    VARCHAR(30)    NOT NULL,
    codiceFiscaleFornitore VARCHAR(30)    NULL,
    denominazioneFornitore NVARCHAR(300)  NULL,
    indirizzoFornitore     NVARCHAR(400)  NULL,
    fornitoreId            INT            NULL,          -- berp.Anagrafiche
    idFiscaleCliente       VARCHAR(40)    NULL,
    denominazioneCliente   NVARCHAR(300)  NULL,
    tipoDocumento          VARCHAR(5)     NOT NULL,
    divisa                 VARCHAR(3)     NOT NULL CONSTRAINT DF_BerpFattForn_Div DEFAULT ('EUR'),
    numero                 NVARCHAR(50)   NOT NULL,
    data                   DATE           NOT NULL,
    imponibile             DECIMAL(15,2)  NOT NULL CONSTRAINT DF_BerpFattForn_Imp DEFAULT (0),
    imposta                DECIMAL(15,2)  NOT NULL CONSTRAINT DF_BerpFattForn_Iva DEFAULT (0),
    totale                 DECIMAL(15,2)  NOT NULL CONSTRAINT DF_BerpFattForn_Tot DEFAULT (0),
    ritenutaImporto        DECIMAL(15,2)  NOT NULL CONSTRAINT DF_BerpFattForn_Rit DEFAULT (0),
    importoBollo           DECIMAL(15,2)  NOT NULL CONSTRAINT DF_BerpFattForn_Bol DEFAULT (0),
    causale                NVARCHAR(MAX)  NULL,
    nRighe                 INT            NOT NULL CONSTRAINT DF_BerpFattForn_NR DEFAULT (0),
    fatturaPassivaId       INT            NULL,          -- berp.FatturePassive
    caricataDa             NVARCHAR(100)  NULL,
    caricataIl             DATETIME2(0)   NOT NULL CONSTRAINT DF_BerpFattForn_Il DEFAULT (SYSUTCDATETIME()),
    xml                    NVARCHAR(MAX)  NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BerpFattForn_Doc')
CREATE UNIQUE INDEX UX_BerpFattForn_Doc ON berp.FattureFornitori (idFiscaleFornitore, tipoDocumento, numero, data);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpFattForn_Data')
CREATE INDEX IX_BerpFattForn_Data ON berp.FattureFornitori (data);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpFattForn_Passiva')
CREATE INDEX IX_BerpFattForn_Passiva ON berp.FattureFornitori (fatturaPassivaId);
GO

IF OBJECT_ID(N'berp.FattureFornitoriRighe') IS NULL
CREATE TABLE berp.FattureFornitoriRighe (
    fatturaId                 INT            NOT NULL CONSTRAINT FK_BerpFattFornRighe REFERENCES berp.FattureFornitori(id),
    numeroLinea               INT            NOT NULL,
    tipoCessionePrestazione   VARCHAR(5)     NULL,      -- SC sconto, PR premio, AB abbuono, AC spesa accessoria
    codiceArticolo            NVARCHAR(200)  NULL,
    descrizione               NVARCHAR(1000) NOT NULL,
    quantita                  DECIMAL(21,8)  NULL,
    unitaMisura               NVARCHAR(20)   NULL,
    dataInizioPeriodo         DATE           NULL,
    dataFinePeriodo           DATE           NULL,
    prezzoUnitario            DECIMAL(21,8)  NOT NULL CONSTRAINT DF_BerpFFR_PU DEFAULT (0),
    scontoPerc                DECIMAL(9,4)   NULL,      -- negativo = maggiorazione
    scontoImporto             DECIMAL(21,8)  NULL,
    prezzoTotale              DECIMAL(21,8)  NOT NULL CONSTRAINT DF_BerpFFR_PT DEFAULT (0),
    aliquotaIVA               DECIMAL(6,2)   NOT NULL CONSTRAINT DF_BerpFFR_Al DEFAULT (0),
    natura                    VARCHAR(10)    NULL,
    ritenuta                  BIT            NOT NULL CONSTRAINT DF_BerpFFR_Rit DEFAULT (0),
    riferimentoAmministrazione NVARCHAR(50)  NULL,
    CONSTRAINT PK_BerpFattFornRighe PRIMARY KEY (fatturaId, numeroLinea)
);
GO

IF OBJECT_ID(N'berp.FattureFornitoriRiepiloghi') IS NULL
CREATE TABLE berp.FattureFornitoriRiepiloghi (
    id                   INT IDENTITY(1,1) CONSTRAINT PK_BerpFattFornRiep PRIMARY KEY,
    fatturaId            INT            NOT NULL CONSTRAINT FK_BerpFattFornRiep REFERENCES berp.FattureFornitori(id),
    aliquota             DECIMAL(6,2)   NOT NULL,
    natura               VARCHAR(10)    NULL,
    imponibile           DECIMAL(15,2)  NOT NULL,
    imposta              DECIMAL(15,2)  NOT NULL,
    esigibilita          CHAR(1)        NULL,      -- I immediata, D differita, S split payment
    riferimentoNormativo NVARCHAR(200)  NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpFattFornRiep_Fattura')
CREATE INDEX IX_BerpFattFornRiep_Fattura ON berp.FattureFornitoriRiepiloghi (fatturaId);
GO

IF OBJECT_ID(N'berp.FattureFornitoriPagamenti') IS NULL
CREATE TABLE berp.FattureFornitoriPagamenti (
    id             INT IDENTITY(1,1) CONSTRAINT PK_BerpFattFornPag PRIMARY KEY,
    fatturaId      INT            NOT NULL CONSTRAINT FK_BerpFattFornPag REFERENCES berp.FattureFornitori(id),
    condizioni     VARCHAR(5)     NULL,      -- TP01 a rate, TP02 completo, TP03 anticipo
    modalita       VARCHAR(5)     NULL,      -- MP05 bonifico, MP12 RIBA, MP19 SDD...
    dataScadenza   DATE           NULL,
    importo        DECIMAL(15,2)  NOT NULL,
    iban           VARCHAR(34)    NULL,
    istituto       NVARCHAR(200)  NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpFattFornPag_Fattura')
CREATE INDEX IX_BerpFattFornPag_Fattura ON berp.FattureFornitoriPagamenti (fatturaId);
GO
