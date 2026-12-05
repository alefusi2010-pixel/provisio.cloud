/* =====================================================================
   Base dell'anno prima del prospetto (2026) per le voci di cassa.
   Ogni voce del prospetto si collega a una macrocategoria del bilancio di partenza (prospetto.BilancioManuale o contabilità)
   con la sua aliquota IVA: base = macrocategoria × (1 + IVA) ripartita tra le voci collegate in proporzione al valore di origine.
   Le voci senza macrocategoria usano importo2026 (IVA inclusa) o, se manca, il valore di origine.
   Idempotente: crea solo ciò che manca. Nessun dato aziendale qui. Senza righe valgono i collegamenti proposti nel codice.
   ===================================================================== */

IF SCHEMA_ID(N'prospetto') IS NULL EXEC(N'CREATE SCHEMA prospetto AUTHORIZATION dbo');
GO

/* codice: prospetto.Voci.codice; macro: codice della macrocategoria (es. CE.B.7) o NULL; aliquotaIva in percentuale (22 = 22%);
   importo2026: base IVA inclusa per le voci senza macrocategoria, positiva (il segno lo dà la sezione). */
IF OBJECT_ID(N'prospetto.VociBase') IS NULL
CREATE TABLE prospetto.VociBase (
    codice         VARCHAR(30)    NOT NULL CONSTRAINT PK_VociBase PRIMARY KEY,
    macro          VARCHAR(20)    NULL,
    aliquotaIva    DECIMAL(9,4)   NULL,
    importo2026    DECIMAL(18,2)  NULL,
    aggiornatoIl   DATETIME2(0)   NOT NULL CONSTRAINT DF_VociBase_Agg DEFAULT (SYSUTCDATETIME()),
    aggiornatoDa   NVARCHAR(100)  NULL
);
GO
