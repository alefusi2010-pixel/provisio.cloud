/* =====================================================================
   Scaricamenti dei castelletti anticipi (richiesta di paolo 19/12/2026), da gennaio 2027 in poi.
   Una riga per scaricamento: data di scaricamento, data dell'anticipo, banca, importo, tipo (come nell'elenco della banca).
   Si caricano dalla pagina «Gestione pagamenti» (/cfo/pagamenti/, «Importa scaricamenti»): una riga già caricata
   (stessi campi e stessa occorrenza nel lotto) si salta. Nulla si cancella. Nessun dato aziendale in questo script.
   ===================================================================== */

IF OBJECT_ID(N'prospetto.CfoScaricamenti') IS NULL
CREATE TABLE prospetto.CfoScaricamenti (
    id            INT IDENTITY(1,1) CONSTRAINT PK_CfoScaricamenti PRIMARY KEY,
    dataScarico   DATE           NOT NULL,
    dataAnticipo  DATE           NULL,
    banca         NVARCHAR(60)   NOT NULL,
    importo       DECIMAL(15,2)  NOT NULL,
    tipo          NVARCHAR(60)   NULL,
    occorrenza    INT            NOT NULL CONSTRAINT DF_CfoScaricamenti_Occ DEFAULT (1),
    caricatoIl    DATETIME2(0)   NOT NULL CONSTRAINT DF_CfoScaricamenti_Il DEFAULT (SYSUTCDATETIME()),
    caricatoDa    NVARCHAR(100)  NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CfoScaricamenti_Data')
    CREATE INDEX IX_CfoScaricamenti_Data ON prospetto.CfoScaricamenti (dataScarico);
GO
