/* =====================================================================
   Archivio delle ipotesi di bilancio di partenza (es. 2026 inserito a mano) con la loro analisi di rating.
   Ogni salvataggio è una riga nuova: valori delle macrocategorie, collegamenti della «Base 2026» (importi inseriti a mano),
   settore e risultato dell'analisi di rating, tutto in JSON. Dall'archivio un'ipotesi si richiama: torna nel bilancio di partenza
   e nella Base 2026, e ogni richiamo resta in ArchivioRipristini. Nulla si cancella.
   Idempotente: crea solo ciò che manca. Nessun dato aziendale in questo script.
   ===================================================================== */

IF OBJECT_ID(N'prospetto.ArchivioBilanci') IS NULL
CREATE TABLE prospetto.ArchivioBilanci (
    id             INT IDENTITY(1,1) CONSTRAINT PK_ArchivioBilanci PRIMARY KEY,
    anno           SMALLINT       NOT NULL,
    nome           NVARCHAR(250)  NOT NULL,
    descrizione    NVARCHAR(200)  NULL,
    altmanZ        DECIMAL(9,2)   NULL,
    classeAltman   NVARCHAR(30)   NULL,
    classeGriglia  NVARCHAR(30)   NULL,
    esitoCrisi     NVARCHAR(200)  NULL,
    settore        VARCHAR(30)    NULL,
    valori         NVARCHAR(MAX)  NOT NULL,
    basi           NVARCHAR(MAX)  NULL,
    rating         NVARCHAR(MAX)  NOT NULL,
    automatico     BIT            NOT NULL CONSTRAINT DF_ArchivioBilanci_Auto DEFAULT (0),
    creatoIl       DATETIME2(0)   NOT NULL CONSTRAINT DF_ArchivioBilanci_Creato DEFAULT (SYSUTCDATETIME()),
    creatoDa       NVARCHAR(100)  NULL
);
GO

IF OBJECT_ID(N'prospetto.ArchivioRipristini') IS NULL
CREATE TABLE prospetto.ArchivioRipristini (
    id             INT IDENTITY(1,1) CONSTRAINT PK_ArchivioRipristini PRIMARY KEY,
    archivioId     INT            NOT NULL CONSTRAINT FK_ArchivioRipristini_Archivio REFERENCES prospetto.ArchivioBilanci(id),
    ripristinatoIl DATETIME2(0)   NOT NULL CONSTRAINT DF_ArchivioRipristini_Il DEFAULT (SYSUTCDATETIME()),
    ripristinatoDa NVARCHAR(100)  NULL
);
GO
