"""Legge la stampa del libro giornale Sysdat/TeamSystem in PDF ("GIORL - Stampa giornale contabile e brogliaccio su una riga")
e produce le stesse righe dell'export .xlsx (stessi nomi di campo), da passare a modello.py.

Uso: python giornale_pdf.py GIORNALE.pdf righe_2024.pkl righe_2025_q1.pkl [righe_2025_q2.pkl ...]

- Le colonne si riconoscono dalla posizione delle parole (pdftotext -bbox): la stampa ha un tracciato fisso.
- Una riga può andare a capo: la seconda riga (senza N.Pr.) completa causale / descrizione aggiuntiva e può portare gli importi.
- Il codice causale non è stampato, solo la descrizione: si ricava dalle causali degli export .xlsx già importati
  (righe .pkl del 2025, lette da modello.py) e, per le descrizioni che lì non ci sono, dalla tabella CAUSALI_EXTRA.
- Controllo: a fine pagina la stampa riporta i TOTALI PROGRESSIVI; la somma delle righe lette deve coincidere pagina per pagina.
"""
import collections
import datetime
import pickle
import re
import subprocess
import sys
from decimal import Decimal

PAGINE_PER_BLOCCO = 400
# limiti delle colonne (punti PDF, x di inizio parola)
COL = [('nprog', 0, 35), ('data', 35, 70), ('conto', 70, 109), ('desc', 109, 251), ('causale', 251, 306), ('agg', 306, 377),
       ('numdoc', 377, 406), ('datadoc', 406, 440), ('dare', 440, 490), ('avere', 490, 545), ('controp', 545, 600)]
# descrizione stampata -> codice, per causali che non compaiono negli export già importati
CAUSALI_EXTRA = {'ACQUISTO ESTER': 711, 'RICEV.CON RIT.': 13, 'PAGATA FATT.': 27, 'MOV. GENERALE': 39, '': 27}
RE_IMP = re.compile(r'^-?[\d.]+,\d\d-?$')
RE_PAROLA = re.compile(r'<word xMin="([\d.]+)" yMin="([\d.]+)" xMax="([\d.]+)" yMax="[\d.]+">([^<]*)</word>')
RE_PAGINA = re.compile(r'<page width')


def importo(s):
    s = s.strip()
    neg = s.endswith('-') or s.startswith('-')
    v = Decimal(s.strip('-').replace('.', '').replace(',', '.'))
    return -v if neg else v


def data(s):
    return datetime.datetime.strptime(s, '%d/%m/%y')


def unescape(t):
    return t.replace('&amp;', '&').replace('&lt;', '<').replace('&gt;', '>').replace('&quot;', '"').replace('&apos;', "'")


def pagine(pdf):
    n = int(re.search(r'Pages:\s+(\d+)', subprocess.run(['pdfinfo', pdf], capture_output=True, text=True).stdout).group(1))
    import os
    n = min(n, int(os.environ.get('MAXPAG', n)))
    for da in range(1, n + 1, PAGINE_PER_BLOCCO):
        a = min(n, da + PAGINE_PER_BLOCCO - 1)
        html = subprocess.run(['pdftotext', '-bbox', '-f', str(da), '-l', str(a), pdf, '-'], capture_output=True, text=True).stdout
        for i, p in enumerate(RE_PAGINA.split(html)[1:]):
            righe = collections.defaultdict(list)
            for x0, y0, x1, t in RE_PAROLA.findall(p):
                righe[round(float(y0) / 2)].append((float(x0), float(x1), unescape(t)))
            yield da + i, [sorted(v) for k, v in sorted(righe.items())]


def colonne(parole):
    c = collections.defaultdict(list)
    for x0, x1, t in parole:
        for nome, a, b in COL:
            if a <= x0 < b:
                c[nome].append(t); break
    return {k: ' '.join(v) for k, v in c.items()}


def leggi(pdf):
    righe, controlli, anomalie = [], [], []
    periodo = None
    cur = None          # una riga può proseguire in cima alla pagina successiva
    for npag, linee in pagine(pdf):
        for parole in linee:
            testo = ' '.join(t for _, _, t in parole)
            if all(t == '*' for _, _, t in parole):      # righe di asterischi che chiudono la stampa di un periodo
                continue
            if 'GIORNALE CONTABILE DAL' in testo:
                m = re.search(r'DAL (\d\d/\d\d/\d\d) AL (\d\d/\d\d/\d\d)', testo)
                periodo = (data(m.group(1)), data(m.group(2)))
                continue
            if 'TOTALI PROGRESSIVI' in testo:
                imp = [t for _, _, t in parole if RE_IMP.match(t)]
                controlli.append((npag, len(righe), importo(imp[0]), importo(imp[1])))
                continue
            c = colonne(parole)
            if c.get('nprog', '').isdigit() and re.match(r'\d\d/\d\d/\d\d$', c.get('data', '')):
                cur = {'Registro': 'GIORNALE PDF', 'CodiceDitta': None, 'PeriodoDal': periodo[0], 'PeriodoAl': periodo[1],
                       'NumProg': int(c['nprog']), 'DataReg': data(c['data']), 'CodConto': c.get('conto', ''), 'DescConto': c.get('desc', ''),
                       'Causale': None, '_causale': c.get('causale', ''), '_agg': c.get('agg', ''), '_agg2': '',
                       'NumDocumento': c.get('numdoc') or None,
                       'DataDocumento': data(c['datadoc']) if re.match(r'\d\d/\d\d/\d\d$', c.get('datadoc', '')) else None,
                       'Contropartita': c.get('controp') or None, 'ImportoDare': None, 'ImportoAvere': None,
                       'DescAggiuntiva1': None, 'DescAggiuntiva2': None, 'CodiceAnacf': None, '_pagina': npag}
                righe.append(cur)
            elif cur is not None and c and not ({'nprog', 'data', 'conto'} & set(c)) and set(c) <= {'causale', 'agg', 'numdoc', 'datadoc', 'dare', 'avere', 'controp', 'desc'}:
                cont = ' '.join(c.get(k, '') for k in ('desc', 'causale', 'agg')).strip()
                if cont: cur['_agg2'] = (cur['_agg2'] + ' ' + cont).strip()
                if c.get('controp') and not cur['Contropartita']: cur['Contropartita'] = c['controp']
                if c.get('numdoc') and not cur['NumDocumento']: cur['NumDocumento'] = c['numdoc']
            elif cur is not None or c.get('nprog'):
                if not re.search(r'ACTIVE NETWORK|Ditta|MILANO|N\.Pr\.|Codice fiscale|Partita IVA', testo):
                    anomalie.append((npag, testo[:150]))
                continue
            else:
                continue
            for k, campo in (('dare', 'ImportoDare'), ('avere', 'ImportoAvere')):
                if c.get(k):
                    if not RE_IMP.match(c[k]): anomalie.append((npag, f'importo {k} non valido: {c[k]}'))
                    else: cur[campo] = importo(c[k])
    return righe, controlli, anomalie


def causali_note(pkls):
    """descrizione stampata (16 caratteri) -> codice causale, dalle righe degli export .xlsx già importati"""
    cnt = collections.defaultdict(collections.Counter)
    for f in pkls:
        for r in pickle.load(open(f, 'rb')):
            cnt[re.sub(r'\s+', ' ', (r['DescCausale'] or '')[:16]).strip().upper()][r['Causale']] += 1
    return {k: v.most_common(1)[0][0] for k, v in cnt.items() if k}


def completa(righe, note, ditta):
    sconosciute = collections.Counter()
    for r in righe:
        r['CodiceDitta'] = ditta
        cs = re.sub(r'\s+', ' ', r.pop('_causale')).strip()
        agg, agg2 = r.pop('_agg'), r.pop('_agg2')
        cod = None
        # la descrizione stampata della causale (max 16 caratteri) può proseguire nella colonna successiva
        for k in sorted(set(note) | set(CAUSALI_EXTRA), key=len, reverse=True):
            if (cs + ' ' + agg).upper().startswith(k) and (k or not cs):
                cod = note.get(k, CAUSALI_EXTRA.get(k)); resto = (cs + ' ' + agg)[len(k):].strip()
                cs, agg = k, resto
                break
        if cod is None:
            sconosciute[cs] += 1
        r['Causale'] = cod
        r['DescCausale'] = cs.ljust(16) + agg if agg else cs
        r['DescAggiuntiva1'] = agg2 or None
        if r['NumDocumento']: r['NumDocumento'] = r['NumDocumento'].rjust(10)
        r['ImportoDare'] = float(r['ImportoDare']) if r['ImportoDare'] is not None else None
        r['ImportoAvere'] = float(r['ImportoAvere']) if r['ImportoAvere'] is not None else None
    return sconosciute


if __name__ == '__main__':
    righe, controlli, anomalie = leggi(sys.argv[1])
    print(len(righe), 'righe lette,', len(controlli), 'pagine con totali,', len(anomalie), 'anomalie')
    # controllo dei totali progressivi pagina per pagina. Una riga a cavallo di due pagine porta l'importo nella pagina
    # successiva: la stampa lo somma lì, quindi una differenza che si annulla alla pagina dopo non è un errore.
    dare = avere = Decimal(0); i = 0; diff_prec = None; errori = []
    for npag, nrighe, td, ta in controlli:
        while i < nrighe:
            dare += Decimal(str(righe[i]['ImportoDare'] or 0)); avere += Decimal(str(righe[i]['ImportoAvere'] or 0)); i += 1
        diff = (dare - td, avere - ta)
        if diff != (0, 0) and diff_prec is not None and diff_prec != (0, 0):
            errori.append((npag, diff))
        diff_prec = diff
    print('pagine con totali diversi dalla stampa (oltre i riporti di fine pagina):', len(errori), errori[:10])
    print('totali finali stampati', controlli[-1][2:], '· letti', dare, avere)
    for a in anomalie[:30]: print('  anomalia', a)
    note = causali_note(sys.argv[3:])
    sc = completa(righe, note, 122)
    if sc: print('causali non riconosciute:', sc.most_common(40))
    pickle.dump(righe, open(sys.argv[2], 'wb'))
