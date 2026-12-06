"""Ripartizione dei ricavi 2025 sui sottoconti per categoria del piano dei conti BERP (30.01 / 30.02 / 30.03).

Uso: python ricavi_categorie.py modello.pkl emesse.pkl <cartella sql/import>

Il giornale Sysdat registra quasi tutti i ricavi delle fatture di vendita su un solo conto (58/05/501 "Ricavi da abbonamenti
e connessioni"). Le righe delle fatture XML dicono invece cosa è stato venduto: ogni riga viene classificata dalla
descrizione in una categoria (REGOLE) e la quota 58/05/501 della registrazione Sysdat viene divisa fra i sottoconti di
categoria in proporzione agli importi delle righe. Le note di credito usano le categorie della fattura che stornano.
Restano su S58.05.501 solo le registrazioni senza XML (fatture PA in formato FPA12, storni interni) e le righe che non
sono ricavi da classificare (depositi cauzionali, riaddebiti di insoluti).

Produce 16_ricavi_per_categoria_2025.sql e ricavi_per_categoria_2025.csv (riepilogo per mese e conto).
"""
import collections
import csv
import os
import pickle
import re
import sys
from decimal import Decimal, ROUND_HALF_UP

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from script_contab import q, blocchi  # noqa: E402

ANNO = 2025
CONTO_SYSDAT = '58/05/501'
NON_CLASSIFICATO = 'S58.05.501'
MARCATORE = 'Ricavi per categoria (righe XML)'
Z = Decimal(0)
C2 = Decimal('0.01')

CONTI = {
    '30.01.001': 'Canoni connettività FTTH', '30.01.002': 'Canoni connettività FTTC/FWA', '30.01.003': 'Canoni telefonia fissa VoIP',
    '30.01.004': 'Canoni telefonia mobile (MVNO)', '30.01.005': 'Traffico telefonico', '30.01.006': 'Contributi di attivazione',
    '30.01.007': 'Vendita apparati', '30.01.008': 'Servizi data center e hosting', '30.01.009': 'Servizi business e progetti',
    '30.02.001': 'Rimborso spese bolli', '30.02.002': 'Rimborso spese incasso e spedizione', '30.02.003': 'Penali e indennità da clienti',
    '30.03.002': 'Interessi di mora da clienti', 'S64.05.005': 'Fitti attivi fabbricati strumentali (conto Sysdat)', NON_CLASSIFICATO: 'Non classificati (restano sul conto Sysdat)',
}
# (espressione sulla descrizione in maiuscolo, conto): vince la prima che corrisponde, quindi l'ordine conta
REGOLE = [
    (r'DEPOSITO CAUZIONALE|CAPARRA|INSOLUTO SDD|^INSOLUTO|RIADDEBITO INSOLUT', NON_CLASSIFICATO),     # non sono ricavi da classificare
    (r'SPESE DI INCASSO|SPESE INCASSO|RIDUZIONE COSTI PAGAMENTO|SPESE D.INCASSO|TELEGRAMM|SPESE (DI )?SPEDIZIONE|COMMISSIONI? (DI )?INCASSO|SPESE POSTALI', '30.02.002'),
    (r'BOLLO', '30.02.001'),
    (r'BENEFICI SUI CANONI|RESTITUZIONE (DEGLI )?SCONTI', '30.02.003'),
    (r'INTERESSI (PER|DI) (RITARDATO|MORA)|INTERESSI MORATORI|INTERESSI DI MORA', '30.03.002'),
    (r'PENAL[EI]|RECESSO|CHIUSURA CONTRATTUALE|DISMISSION|CAUSA CLIENTE|INDENNIT|RECESSO ANTICIPATO|MANCATA RESTITUZIONE|MANCATA RICONSEGNA|DISMISSIONE ENTRO|COSTI DI DISATTIVAZIONE|DISATTIVAZIONE ANTICIPATA', '30.02.003'),
    (r'TRAFFICO|TRAFFIC\b|CHIAMATE|SMS\b|ROAMING|TRUNK SIP|RICARICA|CONVERSAZIONI|MINUTES|MINUTI', '30.01.005'),
    (r'ATTIVAZION|INSTALLAZION|POSA |SETUP|CONTRIBUTO|UNA TANTUM|SOPRALLUOGO|INTERVENTO TECNICO|CABLAGGIO|PORTABILIT|SUBENTRO|TRASLOCO', '30.01.006'),
    (r'NOLEGGIO APPARAT|APPARAT|ROUTER|FRITZ|MODEM|ANTENNA|ONT\b|SWITCH|TELEFONO|CORDLESS|ACCESS POINT|FIREWALL|GATEWAY|CPE|DECT', '30.01.007'),
    (r'HOSTING|HOUSING|COLOCATION|CO-LOCATION|DATA ?CENTER|DOMINI|\bPEC\b|E-?MAIL|CASELL[AE] (DI )?POSTA|SERVER|CLOUD|BACKUP|\bVPS\b|RACK|SSL|KWH|POTENZA ELETTRICA|AFFITTO INFRASTRUTTURA', '30.01.008'),
    (r'AFFITTO|LOCAZIONE', 'S64.05.005'),
    (r'\bSIM\b|COSTO/GB|MOBILE|MVNO|GIGA|\bLTE\b|\b4G\b|\b5G\b', '30.01.004'),
    (r'FTTH|FIBEREVOLUTION|FIBER ?EVOLUTION|GPON|FIBRA OTTICA DEDICATA|FIBRA DEDICATA|\bFIBRA\b', '30.01.001'),
    (r'FTTC|FTTX|FTTE|VULA|\bFWA\b|WIRELESS|RADIO|ADSL|VDSL|\bXDSL\b|\bSHDSL\b|BITSTREAM|NAKED|HDSL|CONNETTIVIT|INTERNET|BANDA|\bMEGA\b|\bMB\b|\bMBIT', '30.01.002'),
    (r'VOIP|\bCLI\b|CANAL[IE]|LINE[AE] TELEFONIC|LINE[AE] FAX|\bFAX\b|NUMERAZION|\bDDI\b|\bDDR\b|CENTRALINO|\bPBX\b|FONIA|\bWLR\b|\bRTG\b|\bISDN\b|TELEFONIA|SELEZIONE PASSANTE|NUMERO VERDE|BRAINSTORM|ACTIVE BRAIN|BUSINESS DESKTOP|\bGO IOS|PREFISSO', '30.01.003'),
    (r'IP STATIC|INDIRIZZ[OI] IP|\bIP\b|SUBNET|FEE|PIATTAFORMA|ASSISTENZA|MANUTENZIONE|CONSULENZA|PROGETT|SERVIZI? GESTIT|SLA\b|GESTIONE|SICUREZZA|MONITORAGGIO|DDOS|PREVENTIVO|OPERE|INCENTIVAZIONE|CONTRIBUTI COMMERCIALI|\bPORTA\b|FTV|FOTOVOLTAIC', '30.01.009'),
    (r'ADEGUAMENTO PREZZI|ADEGUAMENTO ISTAT|CANONE|MENSILIT|BUNDLE|OFFERTA', None),   # canone senza tipo: categoria prevalente della fattura, poi VoIP
]
REGOLE = [(re.compile(e), c) for e, c in REGOLE]
RIF_FATTURA = re.compile(r'FATTURA N\.?\s*(S\s*)?(\d+)', re.I)


def categoria(descr):
    d = (descr or '').upper()
    for e, c in REGOLE:
        if e.search(d): return c or 'GENERICO'
    return None


def categorie_fattura(f):
    """{conto: importo} dalle righe della fattura; 'GENERICO' (canoni senza tipo) va sulla categoria di servizio prevalente."""
    per = collections.Counter(); ignote = Z
    for l in f['linee']:
        imp = l[5] or Z
        if not imp: continue
        c = categoria(l[1])
        if c is None: ignote += imp; c = NON_CLASSIFICATO
        per[c] += imp
    if per.get('GENERICO'):
        servizi = {k: v for k, v in per.items() if k.startswith('30.01') and k not in ('30.01.005', '30.01.006', '30.01.007')}
        dest = max(servizi, key=lambda k: abs(servizi[k])) if servizi else '30.01.003'
        per[dest] += per.pop('GENERICO')
    return per, ignote


def conti_righe(f):
    """Conto di ricavo per ogni riga della fattura (None = da non classificare / non riconosciuta)."""
    per, _ = categorie_fattura(f)
    servizi = {k: v for k, v in per.items() if k.startswith('30.01') and k not in ('30.01.005', '30.01.006', '30.01.007')}
    prev = max(servizi, key=lambda k: abs(servizi[k])) if servizi else '30.01.003'
    out = []
    for l in f['linee']:
        c = categoria(l[1])
        out.append(prev if c == 'GENERICO' else None if c in (None, NON_CLASSIFICATO) else c)
    return out


def riparti(totale, pesi):
    """Divide totale secondo i pesi (con segno), arrotondando al centesimo; il resto va al peso maggiore."""
    s = sum(pesi.values())
    if not pesi or s == 0: return {NON_CLASSIFICATO: totale}
    out = {k: (totale * v / s).quantize(C2, ROUND_HALF_UP) for k, v in pesi.items()}
    out = {k: v for k, v in out.items() if v}
    if not out: return {NON_CLASSIFICATO: totale}
    big = max(out, key=lambda k: abs(out[k]))
    out[big] += totale - sum(out.values())
    return {k: v for k, v in out.items() if v}


def calcola(m, fatture):
    from fatture_emesse import abbina
    abbina(m, fatture)                                  # f['sysdat'] = registrazione abbinata
    mov = {x['n']: x for x in m['movimenti']}
    per_num = {}
    for f in fatture:
        per_num.setdefault((f.get('sez') or '00', (f.get('num') or '').lstrip('0')), []).append(f)
    stats = collections.Counter()
    rip = {}                                            # n -> (totale 58/05/501, {conto: importo})
    ignote = collections.Counter()
    for f in fatture:
        if not f['sysdat']: continue
        x = mov[f['sysdat']['n']]
        tot = sum(r[3] - r[2] for r in x['righe'] if r[0] == CONTO_SYSDAT)
        if not tot: continue
        pesi, ign = categorie_fattura(f)
        for l in f['linee']:
            if l[5] and categoria(l[1]) is None: ignote[re.sub(r'\d+', '#', l[1] or '').upper()[:70]] += l[5]
        if sum(v for k, v in pesi.items() if k != NON_CLASSIFICATO) == 0:
            # nota di credito o fattura senza righe riconoscibili: categorie della fattura richiamata
            rif = f.get('rif_num') or ''
            mt = RIF_FATTURA.search(' '.join(l[1] or '' for l in f['linee'])) if not rif else None
            num = (rif or (mt.group(2) if mt else '')).replace('S', '').strip().lstrip('0')
            sez = '01' if (rif.startswith('S') or (mt and mt.group(1))) else '00'
            orig = [o for o in per_num.get((sez, num), []) if o is not f and o['tipo'] != 'TD04']
            if orig:
                pesi, _ = categorie_fattura(orig[0]); stats['note di credito con categorie della fattura richiamata'] += 1
        if ign and pesi: stats['fatture con righe non riconosciute (quota lasciata su S58.05.501)'] += 1
        r = riparti(tot, pesi) if pesi else {NON_CLASSIFICATO: tot}
        if not pesi: stats['registrazioni non classificate'] += 1
        prec = rip.get(x['n'])
        if prec:                                        # più XML sulla stessa registrazione (raro): somma
            somma = collections.Counter(prec[1]); somma.update(r); r = dict(somma)
        rip[x['n']] = (tot, r)
    # chiusura dei conti al 31/12 (causale 26): la riga che chiude 58/05/501 si divide negli stessi sottoconti, così dopo la
    # chiusura anche i sottoconti di categoria sono a zero e su S58.05.501 resta solo la parte non ripartita
    for x in m['movimenti']:
        if x['causale'] != '26': continue
        tot = sum(r[3] - r[2] for r in x['righe'] if r[0] == CONTO_SYSDAT)
        if not tot: continue
        per_cat = collections.Counter()
        for _, r in rip.values():
            for c, v in r.items():
                if c != NON_CLASSIFICATO: per_cat[c] -= v
        alloc = {c: v for c, v in per_cat.items() if v}
        alloc[NON_CLASSIFICATO] = tot - sum(alloc.values())
        rip[x['n']] = (tot, {c: v for c, v in alloc.items() if v})
        stats['chiusura al 31/12 ripartita'] += 1
    # coerenza: per ogni registrazione la somma dei conti = quota 58/05/501
    for n, (tot, r) in rip.items():
        assert sum(r.values()) == tot, (n, tot, r)
    return rip, stats, ignote


def sql(m, rip, cartella):
    righe = [(m['movimenti'][n - 1], c, v) for n, (tot, r) in sorted(rip.items()) for c, v in sorted(r.items())]
    assert all(x['n'] == n for n in rip for x in [m['movimenti'][n - 1]])
    tot_cat = collections.Counter()
    for x, c, v in righe:
        if x['causale'] != '26': tot_cat[c] += v                       # totali dell'anno: senza la chiusura al 31/12
    tot = sum(t for t, _ in rip.values())
    tot_ricavi = sum(t for n, (t, _) in rip.items() if m['movimenti'][n - 1]['causale'] != '26')
    nome = os.path.join(cartella, f'16_ricavi_per_categoria_{ANNO}.sql')
    out = [f"""/* =====================================================================================================
   BERP - Ricavi {ANNO} ripartiti sui sottoconti per categoria (30.01 / 30.02 / 30.03), dalle righe delle fatture XML
   {len(rip)} registrazioni Sysdat: le vendite abbinate a una fattura XML (ricavi € {tot_ricavi:,.2f}) e, se c'è, la chiusura dei conti
   al 31/12. La riga sul conto S58.05.501 viene sostituita da una riga per categoria, in proporzione agli importi delle righe
   della fattura; nella chiusura, la riga che chiude S58.05.501 si divide negli stessi sottoconti.

     sqlcmd -S <server> -d WooowEcomm -E -b -f 65001 -i 16_ricavi_per_categoria_{ANNO}.sql

   Da eseguire dopo 10_import_sysdat_{ANNO}.sql (e dopo ogni sua riesecuzione). Si può rieseguire: ripristina prima la riga
   originale S58.05.501 delle registrazioni già ripartite, poi rifà la ripartizione. Il totale di ogni registrazione non cambia.
""" + '\n'.join(f'     {c:<11} {CONTI[c]:<48} € {tot_cat[c]:>14,.2f}' for c in sorted(tot_cat)) + """
   ===================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO
IF OBJECT_ID('tempdb..#rip') IS NOT NULL DROP TABLE #rip;
IF OBJECT_ID('tempdb..#tot') IS NOT NULL DROP TABLE #tot;
CREATE TABLE #tot (MovExt NVARCHAR(100) NOT NULL PRIMARY KEY, Totale DECIMAL(18,2) NOT NULL);
CREATE TABLE #rip (MovExt NVARCHAR(100) NOT NULL, Conto VARCHAR(20) NOT NULL, Importo DECIMAL(18,2) NOT NULL, PRIMARY KEY (MovExt, Conto));
GO
"""]
    blocchi(out, 'INSERT #tot (MovExt, Totale) VALUES', [f"({q(m['movimenti'][n - 1]['ext'])},{q(t)})" for n, (t, r) in sorted(rip.items())])
    blocchi(out, 'INSERT #rip (MovExt, Conto, Importo) VALUES', [f"({q(x['ext'])},{q(c)},{q(v)})" for x, c, v in righe])
    out.append(f"""
DECLARE @nTot INT = (SELECT COUNT(*) FROM #tot), @nRip INT = (SELECT COUNT(*) FROM #rip), @somma DECIMAL(18,2) = (SELECT SUM(Totale) FROM #tot);
IF @nTot <> {len(rip)} OR @nRip <> {len(righe)} OR @somma <> {tot:.2f}
    THROW 50401, 'Dati di appoggio incompleti: lo script non è stato eseguito per intero.', 1;
GO
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (SELECT 1 FROM contab.Movimenti WHERE Anno = {ANNO} AND Origine = 'SYSDAT')
        THROW 50402, 'Manca l''import del giornale Sysdat {ANNO}: eseguite prima 10_import_sysdat_{ANNO}.sql.', 1;
    IF EXISTS (SELECT 1 FROM (SELECT DISTINCT Conto FROM #rip) c WHERE NOT EXISTS (SELECT 1 FROM contab.PianoConti p WHERE p.Codice = c.Conto AND p.Movimentabile = 1))
        THROW 50403, 'Mancano sottoconti di ricavo 30.01 / 30.02 / 30.03 del piano dei conti BERP (02_seed.sql).', 1;
    DECLARE @s58 INT = (SELECT Id FROM contab.PianoConti WHERE Codice = '{NON_CLASSIFICATO}');

    DECLARE @mov TABLE (MovimentoId BIGINT PRIMARY KEY, MovExt NVARCHAR(100) NOT NULL, Totale DECIMAL(18,2) NOT NULL);
    INSERT @mov SELECT m.Id, t.MovExt, t.Totale FROM #tot t JOIN contab.Movimenti m ON m.Origine = 'SYSDAT' AND m.ExtKey = t.MovExt;
    IF (SELECT COUNT(*) FROM @mov) <> {len(rip)} THROW 50404, 'Alcune registrazioni Sysdat non si trovano: rieseguite 10_import_sysdat_{ANNO}.sql.', 1;

    -- 1) ripartizione precedente (righe marcate): torna la riga unica S58.05.501
    DECLARE @gia TABLE (MovimentoId BIGINT PRIMARY KEY);
    INSERT @gia SELECT DISTINCT r.MovimentoId FROM contab.MovimentiRighe r JOIN @mov v ON v.MovimentoId = r.MovimentoId WHERE r.Descrizione = N'{MARCATORE}';
    DECLARE @orig TABLE (MovimentoId BIGINT PRIMARY KEY, Netto DECIMAL(18,2) NOT NULL);
    INSERT @orig SELECT r.MovimentoId, SUM(r.Avere - r.Dare) FROM contab.MovimentiRighe r JOIN @gia g ON g.MovimentoId = r.MovimentoId
    WHERE r.Descrizione = N'{MARCATORE}' GROUP BY r.MovimentoId;
    DELETE r FROM contab.MovimentiRighe r JOIN @gia g ON g.MovimentoId = r.MovimentoId WHERE r.Descrizione = N'{MARCATORE}';
    INSERT contab.MovimentiRighe (MovimentoId, Riga, ContoId, Dare, Avere)
    SELECT o.MovimentoId, (SELECT ISNULL(MAX(Riga), 0) + 1 FROM contab.MovimentiRighe x WHERE x.MovimentoId = o.MovimentoId), @s58,
           CASE WHEN o.Netto < 0 THEN -o.Netto ELSE 0 END, CASE WHEN o.Netto > 0 THEN o.Netto ELSE 0 END
    FROM @orig o WHERE o.Netto <> 0;

    -- 2) la riga S58.05.501 di ogni registrazione deve valere quanto previsto
    DECLARE @diverse INT = (SELECT COUNT(*) FROM @mov v
        WHERE v.Totale <> (SELECT ISNULL(SUM(r.Avere - r.Dare), 0) FROM contab.MovimentiRighe r WHERE r.MovimentoId = v.MovimentoId AND r.ContoId = @s58));
    IF @diverse > 0 THROW 50405, 'La quota S58.05.501 di alcune registrazioni è diversa da quella attesa: rieseguite prima 10_import_sysdat_{ANNO}.sql.', 1;

    -- 3) sostituzione con una riga per categoria (le quote non classificate restano su S58.05.501, marcate anche loro)
    DELETE r FROM contab.MovimentiRighe r JOIN @mov v ON v.MovimentoId = r.MovimentoId WHERE r.ContoId = @s58;
    ;WITH n AS (SELECT v.MovimentoId, p.Id AS ContoId, x.Importo,
                       ROW_NUMBER() OVER (PARTITION BY v.MovimentoId ORDER BY x.Conto) AS k
                FROM #rip x JOIN @mov v ON v.MovExt = x.MovExt JOIN contab.PianoConti p ON p.Codice = x.Conto)
    INSERT contab.MovimentiRighe (MovimentoId, Riga, ContoId, Dare, Avere, Descrizione)
    SELECT n.MovimentoId, (SELECT MAX(Riga) FROM contab.MovimentiRighe x WHERE x.MovimentoId = n.MovimentoId) + n.k, n.ContoId,
           CASE WHEN n.Importo < 0 THEN -n.Importo ELSE 0 END, CASE WHEN n.Importo > 0 THEN n.Importo ELSE 0 END, N'{MARCATORE}'
    FROM n;
    IF @@ROWCOUNT <> {len(righe)} THROW 50406, 'Numero di righe inserite diverso da quello atteso.', 1;

    -- controlli: registrazioni ancora in quadratura, totali per conto come previsto
    IF EXISTS (SELECT 1 FROM contab.MovimentiRighe r JOIN @mov v ON v.MovimentoId = r.MovimentoId GROUP BY r.MovimentoId HAVING SUM(r.Dare) <> SUM(r.Avere))
        THROW 50407, 'Una registrazione non è più in quadratura: annullato.', 1;
    IF EXISTS (SELECT 1 FROM (SELECT Conto, SUM(Importo) AS Atteso FROM #rip GROUP BY Conto) a
               JOIN contab.PianoConti p ON p.Codice = a.Conto
               WHERE a.Atteso <> (SELECT SUM(r.Avere - r.Dare) FROM contab.MovimentiRighe r JOIN @mov v ON v.MovimentoId = r.MovimentoId
                                  WHERE r.ContoId = p.Id AND r.Descrizione = N'{MARCATORE}'))
        THROW 50408, 'Totali per categoria diversi da quelli attesi: annullato.', 1;

    COMMIT TRANSACTION;
    PRINT 'Ricavi {ANNO} ripartiti per categoria: {len(rip)} registrazioni, {len(righe)} righe.';
    SELECT p.Codice, p.Descrizione, SUM(r.Avere - r.Dare) AS Ricavi
    FROM contab.MovimentiRighe r JOIN contab.Movimenti m ON m.Id = r.MovimentoId JOIN contab.PianoConti p ON p.Id = r.ContoId
    WHERE m.Anno = {ANNO} AND (p.Codice LIKE '30.0%' OR p.Codice = '{NON_CLASSIFICATO}') GROUP BY p.Codice, p.Descrizione ORDER BY p.Codice;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH
GO
""")
    open(nome, 'w', encoding='utf-8').write('\n'.join(out))
    return nome, tot_cat, len(righe)


def report(m, rip, cartella):
    per = collections.defaultdict(collections.Counter)
    for n, (t, r) in rip.items():
        if m['movimenti'][n - 1]['causale'] == '26': continue
        mese = m['movimenti'][n - 1]['data'].month
        for c, v in r.items(): per[c][mese] += v
    mesi = sorted({m['movimenti'][n - 1]['data'].month for n in rip if m['movimenti'][n - 1]['causale'] != '26'})
    with open(os.path.join(cartella, f'ricavi_per_categoria_{ANNO}.csv'), 'w', newline='', encoding='utf-8-sig') as f:
        w = csv.writer(f, delimiter=';')
        w.writerow(['Conto', 'Descrizione'] + [f'{ANNO}-{x:02d}' for x in mesi] + ['Totale'])
        it = lambda v: f'{v:.2f}'.replace('.', ',')
        for c in sorted(per):
            w.writerow([c, CONTI[c]] + [it(per[c][x]) for x in mesi] + [it(sum(per[c].values()))])


if __name__ == '__main__':
    m = pickle.load(open(sys.argv[1], 'rb'))
    fatture = pickle.load(open(sys.argv[2], 'rb'))['fatture']
    rip, stats, ignote = calcola(m, fatture)
    nome, tot_cat, nr = sql(m, rip, sys.argv[3])
    report(m, rip, sys.argv[3])
    print(nome, len(rip), 'registrazioni', nr, 'righe')
    for c in sorted(tot_cat): print(f'  {c:<11} {CONTI[c]:<48} {tot_cat[c]:>14,.2f}')
    print(dict(stats))
    print('righe non riconosciute (importo):', sum(ignote.values()))
    for d, v in ignote.most_common(25): print(f'   {v:>12,.2f}  {d}')
