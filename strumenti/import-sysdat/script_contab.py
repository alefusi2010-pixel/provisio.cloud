"""Genera lo script SQL Server che carica il giornale Sysdat nelle tabelle di BERP (schema contab).

Uso: python script_contab.py modello.pkl 10_import_sysdat.sql
Lo script è idempotente: rieseguito, sostituisce l'import precedente dello stesso esercizio.
"""
import pickle, sys, datetime
from decimal import Decimal
sys.path.insert(0, __import__('os').path.dirname(__file__))
from modello import MASTRI, GRUPPI, CEE_AGGIUNTE, TIPO_CAUSALE, ORIGINE, codice_berp, info_conto

RIGHE_PER_INSERT = 1000
INSERT_PER_BATCH = 20


def q(v):
    """Letterale T-SQL."""
    if v is None: return 'NULL'
    if isinstance(v, bool): return '1' if v else '0'
    if isinstance(v, (int,)): return str(v)
    if isinstance(v, Decimal): return f'{v:.2f}'
    if isinstance(v, datetime.date): return f"'{v.isoformat()}'"
    s = str(v).replace("'", "''")
    return f"N'{s}'" if any(ord(ch) > 127 for ch in s) else f"'{s}'"


def blocchi(out, intestazione, righe):
    """INSERT a blocchi di 1000 righe, con GO ogni 20 istruzioni."""
    for i in range(0, len(righe), RIGHE_PER_INSERT):
        out.append(intestazione + '\n' + ',\n'.join(righe[i:i + RIGHE_PER_INSERT]) + ';')
        if (i // RIGHE_PER_INSERT + 1) % INSERT_PER_BATCH == 0: out.append('GO')
    out.append('GO')


def genera(m):
    anno, ditta = m['anno'], m['ditta']
    out = []
    mov, conti, anag = m['movimenti'], m['conti'], m['anagrafiche']
    n_righe = sum(len(x['righe']) for x in mov)
    tot_dare = sum(r[2] for x in mov for r in x['righe'])
    tot_avere = sum(r[3] for x in mov for r in x['righe'])
    assert tot_dare == tot_avere
    out.append(f"""/* =====================================================================================
   BERP - Import del libro giornale Sysdat nelle tabelle contab
   Ditta Sysdat {ditta} · periodo {m['dal']:%d/%m/%Y} - {m['al']:%d/%m/%Y} · esercizio {anno}
   {len(mov)} registrazioni · {n_righe} righe · {len(conti)} conti · {len(anag)} clienti e fornitori
   Totale dare = totale avere = {tot_dare:,.2f}

   Come eseguirlo (database WooowEcomm, dopo 01_schema.sql e 02_seed.sql):
     sqlcmd -S <server> -d WooowEcomm -E -b -f 65001 -i 10_import_sysdat_{anno}.sql
   oppure in SSMS: aprire il file ed eseguirlo tutto nella stessa finestra.

   Sicurezza: i dati vengono prima preparati in tabelle temporanee; il database viene modificato
   solo nell'ultimo blocco, in un'unica transazione che si annulla se un controllo non torna.
   - Se l'esercizio {anno} contiene registrazioni non importate da Sysdat, lo script si ferma.
   - Se l'esercizio contiene un import Sysdat precedente, viene sostituito.
   - I conti Sysdat entrano con prefisso {codice_berp('')} (es. 24/05/501 -> {codice_berp('24/05/501')}),
     senza modificare il piano dei conti già presente; clienti e fornitori diventano anagrafiche BERP
     sui conti collettivi {codice_berp('14/05/001')} e {codice_berp('40/05/001')}.
   ===================================================================================== */
SET NOCOUNT ON;
GO
IF OBJECT_ID('contab.Movimenti') IS NULL
    RAISERROR('Schema contab non trovato: eseguire prima 01_schema.sql e 02_seed.sql.', 16, 1);
GO
IF OBJECT_ID('tempdb..#conti') IS NOT NULL DROP TABLE #conti;
IF OBJECT_ID('tempdb..#anag') IS NOT NULL DROP TABLE #anag;
IF OBJECT_ID('tempdb..#caus') IS NOT NULL DROP TABLE #caus;
IF OBJECT_ID('tempdb..#mov') IS NOT NULL DROP TABLE #mov;
IF OBJECT_ID('tempdb..#righe') IS NOT NULL DROP TABLE #righe;
CREATE TABLE #conti (k INT NOT NULL PRIMARY KEY, Codice VARCHAR(20) NOT NULL, Descrizione NVARCHAR(150) NOT NULL, Livello TINYINT NOT NULL,
    Padre VARCHAR(20) NULL, Sezione CHAR(1) NOT NULL, Tipo CHAR(1) NOT NULL, CEE VARCHAR(30) NULL, CEEOpposto VARCHAR(30) NULL, Note NVARCHAR(500) NULL);
CREATE TABLE #anag (k INT NOT NULL PRIMARY KEY, ExtKey NVARCHAR(100) NOT NULL, Tipo CHAR(1) NOT NULL, RagioneSociale NVARCHAR(200) NOT NULL, Note NVARCHAR(1000) NULL);
CREATE TABLE #caus (Codice VARCHAR(10) NOT NULL PRIMARY KEY, Descrizione NVARCHAR(100) NOT NULL, Tipo VARCHAR(2) NOT NULL, RichiedeAnagrafica BIT NOT NULL);
CREATE TABLE #mov (n INT NOT NULL PRIMARY KEY, ExtKey NVARCHAR(100) NOT NULL, Data DATE NOT NULL, Causale VARCHAR(10) NOT NULL, Descrizione NVARCHAR(300) NULL,
    NumeroDocumento NVARCHAR(30) NULL, DataDocumento DATE NULL, Anag INT NULL, Totale DECIMAL(18,2) NULL);
CREATE TABLE #righe (n INT NOT NULL, Riga SMALLINT NOT NULL, Conto INT NOT NULL, Anag INT NULL, Dare DECIMAL(18,2) NOT NULL, Avere DECIMAL(18,2) NOT NULL,
    PRIMARY KEY (n, Riga));
GO""")

    # ---------------------------------------------------------------- conti (3 livelli)
    righe_conti, kconto = [], {}
    livelli = []
    for mm in sorted({c.split('/')[0] for c in conti}):
        livelli.append((mm, MASTRI[mm][0], 1, None, mm))
    for gg in sorted({'/'.join(c.split('/')[:2]) for c in conti}):
        livelli.append((gg, GRUPPI[gg], 2, gg.split('/')[0], gg))
    for c3 in sorted(conti):
        livelli.append((c3, conti[c3], 3, '/'.join(c3.split('/')[:2]), c3))
    tipo_cf = {v: t for (mm, t), v in m['collettivi'].items()}
    for k, (cod, desc, liv, padre, orig) in enumerate(livelli, 1):
        kconto[cod] = k
        mm = cod.split('/')[0]
        base = info_conto(cod if liv == 3 else f'{cod}/000' if liv == 2 else f'{cod}/05/000', desc, tipo_cf.get(cod)) if liv == 3 else None
        sez = base['sezione'] if base else ('O' if cod == '55/10' else MASTRI[mm][1])
        tipo = base['tipo'] if base else 'G'
        cee = base['cee'] if base else None
        opp = base['opposto'] if base else None
        nota = f'Importato da Sysdat (ditta {ditta}): conto {orig}'
        righe_conti.append(f"({k},{q(codice_berp(cod))},{q(desc[:150])},{liv},{q(codice_berp(padre) if padre else None)},{q(sez)},{q(tipo)},{q(cee)},{q(opp)},{q(nota)})")
    blocchi(out, 'INSERT #conti (k, Codice, Descrizione, Livello, Padre, Sezione, Tipo, CEE, CEEOpposto, Note) VALUES', righe_conti)

    # ---------------------------------------------------------------- anagrafiche
    kanag, righe_anag = {}, []
    for k, (ext, a) in enumerate(sorted(anag.items()), 1):
        kanag[ext] = k
        nota = f"Sysdat ditta {ditta}: conto {a['mastro']}/{a['codice']:05d}/{a['tipo']}" + (f", anagrafica {a['anacf']}" if a['anacf'] else '')
        righe_anag.append(f"({k},{q(ext)},{q(a['tipo'])},{q(a['ragione'][:200] or f"(senza nome {a['mastro']}/{a['codice']:05d})")},{q(nota)})")
    blocchi(out, 'INSERT #anag (k, ExtKey, Tipo, RagioneSociale, Note) VALUES', righe_anag)

    # ---------------------------------------------------------------- causali
    righe_caus = []
    for cod, desc in sorted(m['causali'].items()):
        tipo = TIPO_CAUSALE.get(cod, 'GI')
        righe_caus.append(f"({q(str(cod))},{q((desc + ' (Sysdat)')[:100])},{q(tipo)},{1 if tipo in ('FV','NV','FA','NA') else 0})")
    blocchi(out, 'INSERT #caus (Codice, Descrizione, Tipo, RichiedeAnagrafica) VALUES', righe_caus)

    # ---------------------------------------------------------------- registrazioni e righe
    righe_mov, righe_r = [], []
    for x in mov:
        righe_mov.append(f"({x['n']},{q(x['ext'])},{q(x['data'])},{q(x['causale'])},{q(x['descrizione'])},{q(x['numdoc'])},{q(x['datadoc'])},{q(kanag.get(x['anag']))},{q(x['totale'])})")
        for i, (conto, ext, dare, avere, _) in enumerate(x['righe'], 1):
            righe_r.append(f"({x['n']},{i},{kconto[conto]},{q(kanag.get(ext))},{dare:.2f},{avere:.2f})")
    blocchi(out, 'INSERT #mov (n, ExtKey, Data, Causale, Descrizione, NumeroDocumento, DataDocumento, Anag, Totale) VALUES', righe_mov)
    blocchi(out, 'INSERT #righe (n, Riga, Conto, Anag, Dare, Avere) VALUES', righe_r)

    cee_vals = ',\n        '.join(f"({q(c)},{q(p)},{o},{l},{q(d)},{s})" for c, p, o, l, d, s in CEE_AGGIUNTE)
    out.append(f"""/* ---------------------------------------------------------------------------------
   Scrittura nel database: unica transazione con controlli
   --------------------------------------------------------------------------------- */
-- clienti unificati con quelli del CRM (17_unifica_clienti): le registrazioni vanno sul cliente che resta
IF OBJECT_ID('contab.AnagraficheUnificate') IS NULL
CREATE TABLE contab.AnagraficheUnificate (
    AnagraficaId    INT NOT NULL PRIMARY KEY REFERENCES contab.Anagrafiche(Id),   -- doppione (resta, disattivato)
    UnificataIn     INT NOT NULL REFERENCES contab.Anagrafiche(Id),               -- cliente che resta
    Criterio        VARCHAR(10) NOT NULL,                                         -- PIVA / CF
    ExtKey          NVARCHAR(100) NULL,
    DataIns         DATETIME2 NOT NULL DEFAULT SYSDATETIME(),
    CONSTRAINT CK_AnagraficheUnificate_Diverse CHECK (AnagraficaId <> UnificataIn));
GO
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    -- dati preparati completi?
    IF (SELECT COUNT(*) FROM #conti) <> {len(livelli)} OR (SELECT COUNT(*) FROM #anag) <> {len(anag)}
       OR (SELECT COUNT(*) FROM #mov) <> {len(mov)} OR (SELECT COUNT(*) FROM #righe) <> {n_righe}
       OR (SELECT SUM(Dare) FROM #righe) <> {tot_dare:.2f} OR (SELECT SUM(Avere) FROM #righe) <> {tot_avere:.2f}
        THROW 50010, 'Preparazione incompleta: uno dei blocchi precedenti non è stato eseguito. Nessuna modifica fatta.', 1;

    IF EXISTS (SELECT 1 FROM contab.Movimenti WHERE Anno = {anno} AND Origine NOT IN ('{ORIGINE}', 'ASSEST'))
        THROW 50011, 'L''esercizio {anno} contiene registrazioni non importate da Sysdat: import annullato, nessuna modifica fatta.', 1;
    -- scritture di assestamento già presenti: numeri provvisori, rinumerate dopo l'import
    UPDATE contab.Movimenti SET NumeroRegistrazione = -NumeroRegistrazione WHERE Anno = {anno} AND Origine = 'ASSEST' AND NumeroRegistrazione > 0;

    -- voci CEE mancanti nello schema di base
    INSERT contab.SchemaCEE (Codice, Prospetto, Ordine, Livello, Descrizione, Segno)
    SELECT v.* FROM (VALUES
        {cee_vals}
    ) v(Codice, Prospetto, Ordine, Livello, Descrizione, Segno)
    WHERE NOT EXISTS (SELECT 1 FROM contab.SchemaCEE s WHERE s.Codice = v.Codice);

    -- esercizio
    IF NOT EXISTS (SELECT 1 FROM contab.Esercizi WHERE Anno = {anno})
        INSERT contab.Esercizi (Anno, DataInizio, DataFine, Stato) VALUES ({anno}, '{anno}-01-01', '{anno}-12-31', 'A');

    -- import precedente dello stesso esercizio: fatture ricevute ricostruite, poi registrazioni (righe e IVA si cancellano a cascata)
    DELETE FROM contab.DocumentiPassivi WHERE HashFile LIKE '{ORIGINE}:{ditta}:{anno}:%';
    -- fatture emesse (script 13) collegate alle registrazioni: scollegate qui, ricollegate dopo l'import
    UPDATE contab.FattureAttive SET MovimentoId = NULL
    WHERE MovimentoId IN (SELECT Id FROM contab.Movimenti WHERE Anno = {anno} AND Origine = '{ORIGINE}');
    -- rate dei finanziamenti (script 14) collegate alle registrazioni: scollegate qui (altrimenti verrebbero cancellate), ricollegate dopo
    IF OBJECT_ID('contab.FinanziamentiVariazioni') IS NOT NULL
        EXEC sp_executesql N'UPDATE contab.FinanziamentiVariazioni SET MovimentoId = NULL
            WHERE MovimentoId IN (SELECT Id FROM contab.Movimenti WHERE Anno = @anno AND Origine = ''{ORIGINE}'')', N'@anno INT', @anno = {anno};
    DELETE FROM contab.Movimenti WHERE Anno = {anno} AND Origine = '{ORIGINE}';

    -- piano dei conti: mastri, conti e sottoconti Sysdat (prefisso {codice_berp('')})
    INSERT contab.PianoConti (Codice, Descrizione, Livello, PadreId, Sezione, Tipo, CEE, CEEOpposto, Movimentabile, Attivo, Note)
    SELECT c.Codice, c.Descrizione, c.Livello, NULL, c.Sezione, c.Tipo, c.CEE, c.CEEOpposto, 0, 1, c.Note
    FROM #conti c WHERE c.Livello = 1 AND NOT EXISTS (SELECT 1 FROM contab.PianoConti p WHERE p.Codice = c.Codice);
    INSERT contab.PianoConti (Codice, Descrizione, Livello, PadreId, Sezione, Tipo, CEE, CEEOpposto, Movimentabile, Attivo, Note)
    SELECT c.Codice, c.Descrizione, c.Livello, p.Id, c.Sezione, c.Tipo, c.CEE, c.CEEOpposto, 0, 1, c.Note
    FROM #conti c JOIN contab.PianoConti p ON p.Codice = c.Padre
    WHERE c.Livello = 2 AND NOT EXISTS (SELECT 1 FROM contab.PianoConti x WHERE x.Codice = c.Codice);
    INSERT contab.PianoConti (Codice, Descrizione, Livello, PadreId, Sezione, Tipo, CEE, CEEOpposto, Movimentabile, Attivo, Note)
    SELECT c.Codice, c.Descrizione, c.Livello, p.Id, c.Sezione, c.Tipo, c.CEE, c.CEEOpposto, 1, 1, c.Note
    FROM #conti c JOIN contab.PianoConti p ON p.Codice = c.Padre
    WHERE c.Livello = 3 AND NOT EXISTS (SELECT 1 FROM contab.PianoConti x WHERE x.Codice = c.Codice);
    -- raccordo CEE aggiornato anche sui conti già importati in precedenza
    UPDATE p SET p.CEE = c.CEE, p.CEEOpposto = c.CEEOpposto, p.Sezione = c.Sezione, p.Tipo = c.Tipo
    FROM contab.PianoConti p JOIN #conti c ON c.Codice = p.Codice;

    -- clienti e fornitori
    INSERT contab.Anagrafiche (Tipo, RagioneSociale, ExtKey, Note)
    SELECT a.Tipo, a.RagioneSociale, a.ExtKey, a.Note
    FROM #anag a WHERE NOT EXISTS (SELECT 1 FROM contab.Anagrafiche x WHERE x.ExtKey = a.ExtKey);

    -- causali Sysdat (codici numerici, non si sovrappongono a quelle di BERP)
    INSERT contab.Causali (Codice, Descrizione, Tipo, RegistroIVAId, RichiedeAnagrafica, GeneraScadenze)
    SELECT c.Codice, c.Descrizione, c.Tipo, NULL, c.RichiedeAnagrafica, 0
    FROM #caus c WHERE NOT EXISTS (SELECT 1 FROM contab.Causali x WHERE x.Codice = c.Codice);

    -- registrazioni
    INSERT contab.Movimenti (Anno, NumeroRegistrazione, DataRegistrazione, CausaleId, Descrizione, AnagraficaId, NumeroDocumento,
                             DataDocumento, TotaleDocumento, Origine, ExtKey, UtenteIns)
    SELECT {anno}, m.n, m.Data, ca.Id, m.Descrizione, COALESCE(un.UnificataIn, an.Id), m.NumeroDocumento, m.DataDocumento, m.Totale, '{ORIGINE}', m.ExtKey, 'import Sysdat'
    FROM #mov m
    JOIN contab.Causali ca ON ca.Codice = m.Causale
    LEFT JOIN #anag ta ON ta.k = m.Anag
    LEFT JOIN contab.Anagrafiche an ON an.ExtKey = ta.ExtKey
    LEFT JOIN contab.AnagraficheUnificate un ON un.AnagraficaId = an.Id;

    INSERT contab.MovimentiRighe (MovimentoId, Riga, ContoId, AnagraficaId, Dare, Avere)
    SELECT mv.Id, r.Riga, pc.Id, COALESCE(un.UnificataIn, an.Id), r.Dare, r.Avere
    FROM #righe r
    JOIN #mov m ON m.n = r.n
    JOIN contab.Movimenti mv ON mv.Origine = '{ORIGINE}' AND mv.ExtKey = m.ExtKey
    JOIN #conti c ON c.k = r.Conto
    JOIN contab.PianoConti pc ON pc.Codice = c.Codice
    LEFT JOIN #anag ta ON ta.k = r.Anag
    LEFT JOIN contab.Anagrafiche an ON an.ExtKey = ta.ExtKey
    LEFT JOIN contab.AnagraficheUnificate un ON un.AnagraficaId = an.Id;

    IF OBJECT_ID('contab.FinanziamentiVariazioni') IS NOT NULL
        EXEC sp_executesql N'UPDATE v SET MovimentoId = m.Id
            FROM contab.FinanziamentiVariazioni v JOIN contab.Movimenti m ON m.Origine = ''{ORIGINE}'' AND m.ExtKey = v.MovimentoExtKey
            WHERE v.MovimentoId IS NULL AND v.Origine = ''{ORIGINE}''';
    IF OBJECT_ID('contab.ImportFattureEmesse') IS NOT NULL
        EXEC sp_executesql N'UPDATE f SET MovimentoId = m.Id
            FROM contab.FattureAttive f JOIN contab.ImportFattureEmesse i ON i.FatturaAttivaId = f.Id
            JOIN contab.Movimenti m ON m.Origine = ''{ORIGINE}'' AND m.ExtKey = i.MovimentoExtKey
            WHERE f.MovimentoId IS NULL';

{"    -- il giornale contiene gli ammortamenti dell'esercizio (causale 34): la stima BERP (12_assestamenti) non serve più" + chr(10) + f"    DELETE FROM contab.Movimenti WHERE Anno = {anno} AND Origine = 'ASSEST' AND ExtKey LIKE 'ASSEST:AMM:{anno}:%';" + chr(10) if any(x['causale'] == '34' for x in mov) else ''}
    -- assestamenti dopo le registrazioni importate, poi numerazione
    ;WITH a AS (SELECT NumeroRegistrazione, ROW_NUMBER() OVER (ORDER BY DataRegistrazione, Id) AS r FROM contab.Movimenti WHERE Anno = {anno} AND Origine = 'ASSEST')
    UPDATE a SET NumeroRegistrazione = {len(mov)} + r;
    DECLARE @ultimo INT = (SELECT MAX(NumeroRegistrazione) FROM contab.Movimenti WHERE Anno = {anno});
    IF EXISTS (SELECT 1 FROM contab.ProgressiviRegistrazione WHERE Anno = {anno})
        UPDATE contab.ProgressiviRegistrazione SET Ultimo = @ultimo WHERE Anno = {anno};
    ELSE
        INSERT contab.ProgressiviRegistrazione (Anno, Ultimo) VALUES ({anno}, @ultimo);

    -- controlli finali
    DECLARE @nMov INT, @nRighe INT, @dare DECIMAL(18,2), @avere DECIMAL(18,2), @squadrate INT;
    SELECT @nMov = COUNT(*) FROM contab.Movimenti WHERE Anno = {anno} AND Origine = '{ORIGINE}';
    SELECT @nRighe = COUNT(*), @dare = SUM(r.Dare), @avere = SUM(r.Avere)
    FROM contab.MovimentiRighe r JOIN contab.Movimenti m ON m.Id = r.MovimentoId WHERE m.Anno = {anno} AND m.Origine = '{ORIGINE}';
    SELECT @squadrate = COUNT(*) FROM (
        SELECT r.MovimentoId FROM contab.MovimentiRighe r JOIN contab.Movimenti m ON m.Id = r.MovimentoId
        WHERE m.Anno = {anno} AND m.Origine = '{ORIGINE}' GROUP BY r.MovimentoId HAVING SUM(r.Dare) <> SUM(r.Avere)) x;
    IF @nMov <> {len(mov)} OR @nRighe <> {n_righe} OR @dare <> {tot_dare:.2f} OR @avere <> {tot_avere:.2f} OR @squadrate > 0
        THROW 50012, 'Controllo finale non superato (conteggi, totali o registrazioni squadrate): import annullato.', 1;

    COMMIT TRANSACTION;
    PRINT 'Import completato: {len(mov)} registrazioni, {n_righe} righe, totale dare = avere = {tot_dare:,.2f}';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
DROP TABLE #righe; DROP TABLE #mov; DROP TABLE #caus; DROP TABLE #anag; DROP TABLE #conti;
GO
""")
    return '\n'.join(out), {'mov': len(mov), 'righe': n_righe, 'dare': tot_dare, 'conti': len(livelli)}


if __name__ == '__main__':
    m = pickle.load(open(sys.argv[1], 'rb'))
    testo, info = genera(m)
    open(sys.argv[2], 'w', encoding='utf-8-sig').write(testo)
    print(info, f'{len(testo.encode()) / 1e6:.1f} MB')
