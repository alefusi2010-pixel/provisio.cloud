/* =====================================================================
   Pagina CFO (/cfo): bilancio 2025 da compilare a mano e simulazione del rating.
   «Esporta previsionale a CFO» nel prospetto scrive una riga con i valori di partenza (origine 'esportazione');
   ogni salvataggio dalla pagina CFO è una riga nuova (origine 'cfo'). La pagina legge l'ultima riga dell'anno. Nulla si cancella.
   Idempotente: crea solo ciò che manca. Nessun dato aziendale in questo script.
   ===================================================================== */

IF OBJECT_ID(N'prospetto.CfoBilanci') IS NULL
CREATE TABLE prospetto.CfoBilanci (
    id         INT IDENTITY(1,1) CONSTRAINT PK_CfoBilanci PRIMARY KEY,
    anno       SMALLINT       NOT NULL,
    origine    VARCHAR(20)    NOT NULL,
    valori     NVARCHAR(MAX)  NOT NULL,
    settore    VARCHAR(30)    NULL,
    creatoIl   DATETIME2(0)   NOT NULL CONSTRAINT DF_CfoBilanci_Creato DEFAULT (SYSUTCDATETIME()),
    creatoDa   NVARCHAR(100)  NULL
);
GO
