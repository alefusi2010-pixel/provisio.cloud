/* =====================================================================
   Carta intestata dei business plan: logo della società (PNG o JPEG).
   I dati della società (ragione sociale, sede, P.IVA, REA...) si leggono da berp.Parametri.
   Ogni nuovo logo è una riga in più: vale l'ultima, le precedenti restano. Idempotente. Nessun dato aziendale qui.
   ===================================================================== */

IF SCHEMA_ID(N'prospetto') IS NULL EXEC(N'CREATE SCHEMA prospetto AUTHORIZATION dbo');
GO

IF OBJECT_ID(N'prospetto.CartaIntestata') IS NULL
CREATE TABLE prospetto.CartaIntestata (
    id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CartaIntestata PRIMARY KEY,
    logo          VARBINARY(MAX)    NOT NULL,
    tipo          VARCHAR(10)       NOT NULL,
    nomeFile      NVARCHAR(200)     NULL,
    caricatoIl    DATETIME2(0)      NOT NULL CONSTRAINT DF_CartaIntestata_Il DEFAULT (SYSUTCDATETIME()),
    caricatoDa    NVARCHAR(100)     NULL
);
GO
