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
