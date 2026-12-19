/* =====================================================================
   XML FatturaPA delle fatture attive (sezione «Fatturato per competenza» della pagina CFO).
   Le fatture importate dal CRM e quelle del 2025 sono in berp.FattureAttive solo con i totali, senza righe:
   le righe (descrizione, periodo DataInizioPeriodo/DataFinePeriodo) si leggono dagli XML caricati qui.
   Una fattura (cedente + tipo + numero + data) si carica una volta sola. Nulla si cancella.
   Idempotente: crea solo ciò che manca. Nessun dato aziendale in questo script.
   ===================================================================== */

IF OBJECT_ID(N'berp.FattureAttiveXml') IS NULL
CREATE TABLE berp.FattureAttiveXml (
    id                     INT IDENTITY(1,1) CONSTRAINT PK_BerpFattAttXml PRIMARY KEY,
    nomeFile               NVARCHAR(400)  NULL,
    hashFile               CHAR(64)       NULL,
    indiceNelFile          INT            NOT NULL CONSTRAINT DF_BerpFattAttXml_Ind DEFAULT (1),
    idFiscaleCedente       VARCHAR(40)    NOT NULL,
    idFiscaleCliente       VARCHAR(40)    NULL,
    denominazioneCliente   NVARCHAR(300)  NULL,
    tipoDocumento          VARCHAR(5)     NOT NULL,
    numero                 NVARCHAR(50)   NOT NULL,
    data                   DATE           NOT NULL,
    imponibile             DECIMAL(15,2)  NOT NULL CONSTRAINT DF_BerpFattAttXml_Imp DEFAULT (0),
    totale                 DECIMAL(15,2)  NOT NULL CONSTRAINT DF_BerpFattAttXml_Tot DEFAULT (0),
    nRighe                 INT            NOT NULL CONSTRAINT DF_BerpFattAttXml_NR DEFAULT (0),
    fatturaAttivaId        INT            NULL,          -- berp.FattureAttive, se trovata al caricamento
    caricataDa             NVARCHAR(100)  NULL,
    caricataIl             DATETIME2(0)   NOT NULL CONSTRAINT DF_BerpFattAttXml_Il DEFAULT (SYSUTCDATETIME()),
    xml                    NVARCHAR(MAX)  NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BerpFattAttXml_Doc')
CREATE UNIQUE INDEX UX_BerpFattAttXml_Doc ON berp.FattureAttiveXml (idFiscaleCedente, tipoDocumento, numero, data);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BerpFattAttXml_Data')
CREATE INDEX IX_BerpFattAttXml_Data ON berp.FattureAttiveXml (data, numero) INCLUDE (fatturaAttivaId);
GO

IF OBJECT_ID(N'berp.FattureAttiveXmlRighe') IS NULL
CREATE TABLE berp.FattureAttiveXmlRighe (
    fatturaXmlId              INT            NOT NULL CONSTRAINT FK_BerpFattAttXmlRighe REFERENCES berp.FattureAttiveXml(id),
    numeroLinea               INT            NOT NULL,
    tipoCessionePrestazione   VARCHAR(5)     NULL,
    descrizione               NVARCHAR(1000) NOT NULL,
    quantita                  DECIMAL(21,8)  NULL,
    dataInizioPeriodo         DATE           NULL,
    dataFinePeriodo           DATE           NULL,
    prezzoTotale              DECIMAL(21,8)  NOT NULL CONSTRAINT DF_BerpFAXR_PT DEFAULT (0),
    aliquotaIVA               DECIMAL(6,2)   NOT NULL CONSTRAINT DF_BerpFAXR_Al DEFAULT (0),
    CONSTRAINT PK_BerpFattAttXmlRighe PRIMARY KEY (fatturaXmlId, numeroLinea)
);
GO
