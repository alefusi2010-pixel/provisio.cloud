"""Scritture di assestamento aggiunte da BERP al giornale Sysdat (non presenti nell'export).
Usate sia dallo script SQL 12_assestamenti_<anno>.sql sia dal JSON dell'anteprima.

Uso: python assestamenti.py <cartella sql/import> [modello.pkl]

Gli ammortamenti stimati servono finché il giornale Sysdat non contiene quelli veri: se il modello contiene la
registrazione degli ammortamenti di Sysdat (causale 34, tipo AM), lo script toglie la stima e non registra nulla.
"""
import sys
from decimal import Decimal

ORIGINE = 'ASSEST'
ANNO = 2025
AMMORTAMENTI_ANNUI = Decimal('430000')
QUOTA_IMMATERIALI = Decimal('0.40')
MESI = 3                                  # 1° trimestre

quota = (AMMORTAMENTI_ANNUI * MESI / 12).quantize(Decimal('0.01'))
imm = (quota * QUOTA_IMMATERIALI).quantize(Decimal('0.01'))
mat = quota - imm

# (codice BERP, descrizione, livello, padre, sezione, voce CEE)
CONTI = [
    ('S76', 'AMMORTAMENTI', 1, None, 'C', None),
    ('S76.05', 'Ammortamenti delle immobilizzazioni', 2, 'S76', 'C', None),
    ('S76.05.005', 'AMMORTAMENTO IMMOBILIZZAZIONI IMMATERIALI', 3, 'S76.05', 'C', 'CE.B.10.a'),
    ('S76.05.010', 'AMMORTAMENTO IMMOBILIZZAZIONI MATERIALI', 3, 'S76.05', 'C', 'CE.B.10.b'),
    ('S04.90', 'F.di amm. immateriali - quote da ripartire', 2, 'S04', 'A', None),
    ('S04.90.001', f'F.DO AMM. IMMATERIALI - QUOTE {ANNO} DA RIPARTIRE', 3, 'S04.90', 'A', 'SPA.B.I.7'),
    ('S07.90', 'F.di amm. materiali - quote da ripartire', 2, 'S07', 'A', None),
    ('S07.90.001', f'F.DO AMM. MATERIALI - QUOTE {ANNO} DA RIPARTIRE', 3, 'S07.90', 'A', 'SPA.B.II.4'),
]
NOTA_CONTO = f'Assestamento BERP {ANNO}: conto creato per gli ammortamenti stimati'

SCRITTURE = [{
    'ext': f'{ORIGINE}:AMM:{ANNO}:T1', 'data': f'{ANNO}-03-31', 'causale': 'AM',
    'descrizione': f"Ammortamenti 1° trimestre {ANNO} - stima € {f'{AMMORTAMENTI_ANNUI:,.0f}'.replace(',', '.')} annui ({QUOTA_IMMATERIALI:.0%} immateriali, {1 - QUOTA_IMMATERIALI:.0%} materiali)",
    'righe': [('S76.05.005', imm, Decimal(0)), ('S76.05.010', mat, Decimal(0)), ('S04.90.001', Decimal(0), imm), ('S07.90.001', Decimal(0), mat)],
}]


def ammortamenti_sysdat(m):
    """Totale degli ammortamenti registrati da Sysdat (causale 34), o None se il giornale non li contiene."""
    if not m: return None
    tot = sum(r[2] for x in m['movimenti'] if x['causale'] == '34' for r in x['righe'] if r[0][:2] in ('74', '75'))
    return tot or None


def scritture(m=None):
    return [] if ammortamenti_sysdat(m) else SCRITTURE


def sql_senza_stima(amm):
    return f"""/* =====================================================================================
   BERP - Scritture di assestamento {ANNO}
   Il giornale Sysdat {ANNO} contiene gli ammortamenti dell'esercizio (causale 34, € {amm:,.2f}): la stima registrata
   dalle versioni precedenti di questo script (ammortamenti del 1° trimestre, € {quota:,.2f}) viene TOLTA, per non
   contare gli ammortamenti due volte. Nessuna nuova scrittura.

     sqlcmd -S <server> -d WooowEcomm -E -b -f 65001 -i 12_assestamenti_{ANNO}.sql

   Si può rieseguire. I conti S76 / S04.90 / S07.90 creati per la stima restano nel piano dei conti, senza movimenti.
   ===================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    DELETE FROM contab.Movimenti WHERE Origine = '{ORIGINE}' AND ExtKey LIKE '{ORIGINE}:AMM:{ANNO}:%';
    PRINT CONCAT('Stima degli ammortamenti {ANNO} tolta: ', @@ROWCOUNT, ' registrazioni.');
    IF EXISTS (SELECT 1 FROM contab.ProgressiviRegistrazione WHERE Anno = {ANNO})
        UPDATE contab.ProgressiviRegistrazione SET Ultimo = ISNULL((SELECT MAX(NumeroRegistrazione) FROM contab.Movimenti WHERE Anno = {ANNO}), 0) WHERE Anno = {ANNO};
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
"""


def sql():
    conti = ',\n        '.join(
        f"('{c}',N'{d}',{l},{('NULL' if p is None else repr(p))},'{s}',{('NULL' if v is None else repr(v))})" for c, d, l, p, s, v in CONTI)
    blocchi = []
    for sc in SCRITTURE:
        righe = ',\n            '.join(f"({i},'{c}',{d:.2f},{a:.2f})" for i, (c, d, a) in enumerate(sc['righe'], 1))
        tot = sum(r[1] for r in sc['righe'])
        blocchi.append(f"""
    -- {sc['descrizione']}
    DELETE FROM contab.Movimenti WHERE Origine = '{ORIGINE}' AND ExtKey = '{sc['ext']}';
    SELECT @num = ISNULL(MAX(NumeroRegistrazione), 0) + 1 FROM contab.Movimenti WHERE Anno = {ANNO};
    INSERT contab.Movimenti (Anno, NumeroRegistrazione, DataRegistrazione, CausaleId, Descrizione, Origine, ExtKey, UtenteIns, TotaleDocumento)
    SELECT {ANNO}, @num, '{sc['data']}', c.Id, N'{sc['descrizione']}', '{ORIGINE}', '{sc['ext']}', 'assestamento', {tot:.2f}
    FROM contab.Causali c WHERE c.Codice = '{sc['causale']}';
    IF @@ROWCOUNT = 0 THROW 50041, 'Causale {sc['causale']} non trovata.', 1;
    SET @mov = SCOPE_IDENTITY();
    INSERT contab.MovimentiRighe (MovimentoId, Riga, ContoId, Dare, Avere)
    SELECT @mov, r.Riga, p.Id, r.Dare, r.Avere
    FROM (VALUES
            {righe}
         ) r(Riga, Codice, Dare, Avere) JOIN contab.PianoConti p ON p.Codice = r.Codice;
    IF (SELECT COUNT(*) FROM contab.MovimentiRighe WHERE MovimentoId = @mov) <> {len(sc['righe'])}
       OR (SELECT SUM(Dare) - SUM(Avere) FROM contab.MovimentiRighe WHERE MovimentoId = @mov) <> 0
        THROW 50042, 'Scrittura di assestamento incompleta o squadrata.', 1;""")
    return f"""/* =====================================================================================
   BERP - Scritture di assestamento {ANNO}
   Ammortamenti del 1° trimestre {ANNO}: stima annua € {AMMORTAMENTI_ANNUI:,.2f} → quota del trimestre € {quota:,.2f}
   ripartita 40% immobilizzazioni immateriali (€ {imm:,.2f}) e 60% materiali (€ {mat:,.2f}).
   I fondi sono accantonati su conti "quote da ripartire": la ripartizione per cespite si farà
   quando il registro dei cespiti sarà caricato in BERP (Bilancio → Cespiti).

     sqlcmd -S <server> -d WooowEcomm -E -b -f 65001 -i 12_assestamenti_{ANNO}.sql

   Da eseguire dopo 10_import_sysdat_{ANNO}.sql. Si può rieseguire: sostituisce la scrittura precedente.
   Se si riesegue 10_import, la scrittura resta e viene rinumerata dopo le registrazioni importate.
   ===================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (SELECT 1 FROM contab.Movimenti WHERE Anno = {ANNO} AND Origine = 'SYSDAT')
        THROW 50040, 'Giornale Sysdat {ANNO} non importato: eseguire prima 10_import_sysdat_{ANNO}.sql.', 1;

    DECLARE @num INT, @mov BIGINT;

    -- conti di costo e fondi (padri prima dei figli)
    DECLARE @conti TABLE (Ordine INT IDENTITY(1,1), Codice VARCHAR(20), Descrizione NVARCHAR(150), Livello TINYINT, Padre VARCHAR(20), Sezione CHAR(1), CEE VARCHAR(30));
    INSERT @conti (Codice, Descrizione, Livello, Padre, Sezione, CEE) VALUES
        {conti};
    DECLARE @i INT = 1, @n INT = (SELECT COUNT(*) FROM @conti);
    WHILE @i <= @n
    BEGIN
        INSERT contab.PianoConti (Codice, Descrizione, Livello, PadreId, Sezione, Tipo, CEE, CEEOpposto, Movimentabile, Attivo, Note)
        SELECT c.Codice, c.Descrizione, c.Livello, p.Id, c.Sezione, 'G', c.CEE, NULL, CASE WHEN c.Livello = 3 THEN 1 ELSE 0 END, 1, N'{NOTA_CONTO}'
        FROM @conti c LEFT JOIN contab.PianoConti p ON p.Codice = c.Padre
        WHERE c.Ordine = @i AND NOT EXISTS (SELECT 1 FROM contab.PianoConti x WHERE x.Codice = c.Codice);
        SET @i += 1;
    END;
{''.join(blocchi)}

    UPDATE contab.ProgressiviRegistrazione SET Ultimo = (SELECT MAX(NumeroRegistrazione) FROM contab.Movimenti WHERE Anno = {ANNO}) WHERE Anno = {ANNO};

    COMMIT TRANSACTION;
    PRINT 'Assestamenti {ANNO} registrati: ammortamenti del trimestre {quota:.2f}';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
"""


if __name__ == '__main__':
    import pickle
    m = pickle.load(open(sys.argv[2], 'rb')) if len(sys.argv) > 2 else None
    amm = ammortamenti_sysdat(m)
    open(f'{sys.argv[1]}/12_assestamenti_{ANNO}.sql', 'w', encoding='utf-8-sig').write(sql_senza_stima(amm) if amm else sql())
    print(f'ammortamenti Sysdat {amm}: stima tolta' if amm else f'quota {quota} immateriali {imm} materiali {mat}')
