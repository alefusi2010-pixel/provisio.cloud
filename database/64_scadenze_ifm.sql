/* =====================================================================
   Scadenze con le date esatte in IFM (richiesta di paolo 19/12/2026): una riga per pagamento previsto,
   con la voce della griglia «Gestione pagamenti» a cui va, la data e l'importo.
   Si caricano dall'ADMIN con POST /admin/api/ifm/scadenze: ogni caricamento è un lotto nuovo, vale l'ultimo completo,
   i precedenti restano. Nulla si cancella. Nessun dato aziendale in questo script.
   ===================================================================== */

IF OBJECT_ID(N'ifm.ScadenzeCaricamenti') IS NULL
CREATE TABLE ifm.ScadenzeCaricamenti (
    id          INT IDENTITY(1,1) CONSTRAINT PK_ScadenzeCaricamenti PRIMARY KEY,
    fonte       NVARCHAR(300)  NULL,
    righe       INT            NULL,
    completo    BIT            NOT NULL CONSTRAINT DF_ScadenzeCaricamenti_Completo DEFAULT (0),
    caricatoIl  DATETIME2(0)   NOT NULL CONSTRAINT DF_ScadenzeCaricamenti_Il DEFAULT (SYSUTCDATETIME()),
    caricatoDa  NVARCHAR(100)  NULL
);
GO
IF OBJECT_ID(N'ifm.Scadenze') IS NULL
CREATE TABLE ifm.Scadenze (
    id             INT IDENTITY(1,1) CONSTRAINT PK_Scadenze PRIMARY KEY,
    caricamentoId  INT            NOT NULL CONSTRAINT FK_Scadenze_Caricamento REFERENCES ifm.ScadenzeCaricamenti (id),
    n              INT            NOT NULL,
    voce           NVARCHAR(60)   NOT NULL,
    data           DATE           NOT NULL,
    descrizione    NVARCHAR(300)  NULL,
    importo        DECIMAL(15,2)  NOT NULL,
    CONSTRAINT UQ_Scadenze_Riga UNIQUE (caricamentoId, n)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Scadenze_Data')
    CREATE INDEX IX_Scadenze_Data ON ifm.Scadenze (caricamentoId, data);
GO
