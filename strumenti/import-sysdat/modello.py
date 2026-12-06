"""Legge l'export del libro giornale Sysdat (brogliaccio .xlsx, oppure le righe lette dalla stampa PDF con giornale_pdf.py) e costruisce il modello dati
comune agli script SQL: conti con raccordo CEE, anagrafiche, causali e registrazioni in partita doppia.

Uso: python modello.py GIOR-001.xlsx ["GIOR-2 trim.xlsx" ...] modello.pkl

Più export dello stesso esercizio (un file per trimestre) si leggono insieme, in ordine: le registrazioni sono numerate
di seguito (n = 1, 2, ... sull'intero esercizio), quindi aggiungere un trimestre non cambia la numerazione né le chiavi
(ExtKey 'SYSDAT:<ditta>:<anno>:<n>') delle registrazioni dei trimestri precedenti. NumProg di Sysdat non è univoco
(raggruppa più documenti e riparte a ogni export), per questo non si usa come chiave.
"""
import pickle, re, sys, collections
from decimal import Decimal, ROUND_HALF_UP

PREFISSO = 'S'          # i conti Sysdat entrano in BERP come S03.10.005, senza toccare il piano dei conti esistente
ORIGINE = 'SYSDAT'

MASTRI = {
    '01': ('CREDITI VERSO SOCI', 'A'),
    '03': ('IMMOBILIZZAZIONI IMMATERIALI', 'A'), '04': ('FONDI AMMORTAMENTO IMMOB. IMMATERIALI', 'A'),
    '06': ('IMMOBILIZZAZIONI MATERIALI', 'A'), '07': ('FONDI AMMORTAMENTO IMMOB. MATERIALI', 'A'),
    '09': ('IMMOBILIZZAZIONI FINANZIARIE', 'A'), '14': ('CREDITI VERSO CLIENTI', 'A'), '15': ('ALTRI CREDITI COMMERCIALI', 'A'),
    '16': ('FONDI SVALUTAZIONE CREDITI', 'A'), '18': ('CREDITI TRIBUTARI E DIVERSI', 'A'), '20': ('ATTIVITA FINANZIARIE NON IMMOBILIZZATE', 'A'),
    '24': ('DISPONIBILITA LIQUIDE', 'A'), '28': ('PATRIMONIO NETTO', 'P'), '31': ('TRATTAMENTO DI FINE RAPPORTO', 'P'),
    '34': ('DEBITI VERSO BANCHE', 'P'), '36': ('DEBITI VERSO SOCI', 'P'), '38': ('ACCONTI DA CLIENTI', 'P'),
    '40': ('DEBITI VERSO FORNITORI', 'P'), '41': ('FATTURE DA RICEVERE', 'P'), '44': ('DEBITI VERSO IMPRESE DEL GRUPPO', 'P'),
    '48': ('DEBITI TRIBUTARI', 'P'), '50': ('DEBITI VERSO ISTITUTI PREVIDENZIALI', 'P'), '52': ('ALTRI DEBITI', 'P'),
    '55': ('CONTI DI APERTURA E D\'ORDINE', 'X'), '58': ('RICAVI DELLE VENDITE E PRESTAZIONI', 'R'), '64': ('ALTRI RICAVI E PROVENTI', 'R'),
    '66': ('ACQUISTI', 'C'), '68': ('COSTI PER SERVIZI', 'C'), '70': ('GODIMENTO BENI DI TERZI', 'C'), '72': ('COSTI DEL PERSONALE', 'C'),
    '84': ('ONERI DIVERSI DI GESTIONE', 'C'), '26': ('RATEI E RISCONTI ATTIVI', 'A'), '74': ('AMMORTAMENTI IMMOBILIZZAZIONI IMMATERIALI', 'C'),
    '75': ('AMMORTAMENTI IMMOBILIZZAZIONI MATERIALI', 'C'), '78': ('ACCANTONAMENTI E SVALUTAZIONI', 'C'), '91': ('RETTIFICHE DI VALORE DI ATTIVITA FINANZIARIE', 'C'),
    '96': ('IMPOSTE SUL REDDITO', 'C'), '99': ('CONTI DI RISULTATO', 'X'), '87': ('PROVENTI FINANZIARI', 'R'), '88': ('ONERI FINANZIARI', 'C'), '95': ('IMPOSTE', 'C'),
}
GRUPPI = {
    '03/10': 'Costi di ricerca, sviluppo e pubblicita', '03/15': 'Diritti di brevetto e utilizzo opere dell\'ingegno', '03/35': 'Altre immobilizzazioni immateriali',
    '04/10': 'F.di amm. costi di ricerca e sviluppo', '04/15': 'F.di amm. diritti di brevetto', '04/35': 'F.di amm. altre immob. immateriali',
    '06/05': 'Terreni e fabbricati', '06/10': 'Impianti e macchinario', '06/15': 'Attrezzature industriali e commerciali', '06/20': 'Mobili e macchine d\'ufficio',
    '06/25': 'Automezzi', '06/30': 'Altri beni materiali', '07/05': 'F.di amm. fabbricati', '07/10': 'F.di amm. impianti e macchinario',
    '07/15': 'F.di amm. attrezzature', '07/20': 'F.di amm. mobili e macchine d\'ufficio', '07/25': 'F.di amm. automezzi', '07/30': 'F.di amm. altri beni materiali',
    '09/05': 'Partecipazioni', '09/10': 'Crediti immobilizzati', '09/15': 'Titoli immobilizzati', '14/05': 'Clienti',
    '15/05': 'Altri crediti commerciali', '16/10': 'Fondi svalutazione crediti', '18/20': 'Crediti tributari', '18/25': 'Crediti verso istituti previdenziali',
    '18/35': 'Crediti verso dipendenti', '18/40': 'Crediti verso fornitori', '18/45': 'Altri crediti', '20/25': 'Azioni proprie', '20/30': 'Titoli non immobilizzati',
    '24/05': 'Banche e c/c postali', '24/15': 'Cassa e valori', '28/05': 'Capitale sociale', '28/10': 'Riserva da soprapprezzo', '28/20': 'Riserva legale',
    '28/30': 'Riserve statutarie', '28/35': 'Altre riserve', '28/45': 'Risultato d\'esercizio', '31/05': 'Trattamento di fine rapporto',
    '34/05': 'Debiti verso banche', '36/05': 'Debiti verso soci per finanziamenti', '38/05': 'Acconti da clienti', '40/05': 'Fornitori',
    '41/05': 'Fatture da ricevere', '44/05': 'Debiti verso imprese controllate', '48/05': 'Debiti tributari', '50/05': 'Debiti verso istituti previdenziali',
    '52/05': 'Altri debiti', '55/05': 'Bilancio di apertura', '55/10': 'Conti d\'ordine', '58/05': 'Ricavi delle vendite e prestazioni',
    '64/05': 'Altri ricavi e proventi', '64/10': 'Contributi', '66/20': 'Materie di consumo', '66/25': 'Acquisti connettivita', '66/30': 'Altri acquisti',
    '68/05': 'Costi per servizi', '70/05': 'Noleggi', '70/10': 'Canoni di leasing', '72/05': 'Salari e stipendi', '72/15': 'Oneri sociali',
    '84/05': 'Imposte e tasse indirette', '84/10': 'Oneri diversi di gestione', '87/20': 'Proventi finanziari', '88/20': 'Interessi passivi e oneri finanziari',
    '95/10': 'Imposte esercizi precedenti', '72/20': 'Trattamento di fine rapporto', '70/25': 'Licenze d\'uso software',
    '26/10': 'Risconti attivi', '28/15': 'Riserve di rivalutazione', '58/10': 'Ricavi per prestazioni di servizi', '74/35': 'Amm.to altre immobilizzazioni immateriali', '74/15': 'Amm.to diritti di brevetto', '01/05': 'Crediti verso soci per versamenti dovuti',
    '06/35': 'Immobilizzazioni in corso e acconti',
    '75/05': 'Amm.to fabbricati', '75/10': 'Amm.to impianti e macchinario', '75/15': 'Amm.to attrezzature', '75/20': 'Amm.to mobili e macchine d\'ufficio',
    '75/25': 'Amm.to automezzi', '75/30': 'Amm.to altri beni materiali', '78/10': 'Accantonamenti per rischi su crediti', '91/05': 'Svalutazioni di partecipazioni',
    '95/05': 'Sopravvenienze passive', '96/05': 'Imposte sul reddito dell\'esercizio', '99/05': 'Profitti e perdite',
}
# raccordo CEE per gruppo (MM/CC): (voce se saldo naturale, voce se saldo opposto)
CEE_GRUPPO = {
    '03/10': ('SPA.B.I.2', None), '03/15': ('SPA.B.I.3', None), '03/35': ('SPA.B.I.7', None),
    '04/10': ('SPA.B.I.2', None), '04/15': ('SPA.B.I.3', None), '04/35': ('SPA.B.I.7', None),
    '06/05': ('SPA.B.II.1', None), '06/10': ('SPA.B.II.2', None), '06/15': ('SPA.B.II.3', None), '06/20': ('SPA.B.II.4', None), '06/25': ('SPA.B.II.4', None), '06/30': ('SPA.B.II.4', None),
    '07/05': ('SPA.B.II.1', None), '07/10': ('SPA.B.II.2', None), '07/15': ('SPA.B.II.3', None), '07/20': ('SPA.B.II.4', None), '07/25': ('SPA.B.II.4', None), '07/30': ('SPA.B.II.4', None),
    '09/05': ('SPA.B.III.1', None), '09/10': ('SPA.B.III.2', None), '09/15': ('SPA.B.III.3', None),
    '14/05': ('SPA.C.II.1', 'SPP.D.6'), '15/05': ('SPA.C.II.1', 'SPP.D.14'), '16/10': ('SPA.C.II.1', None),
    '18/20': ('SPA.C.II.5bis', 'SPP.D.12'), '18/25': ('SPA.C.II.5quater', 'SPP.D.13'), '18/35': ('SPA.C.II.5quater', 'SPP.D.14'),
    '18/40': ('SPA.C.II.5quater', 'SPP.D.14'), '18/45': ('SPA.C.II.5quater', 'SPP.D.14'),
    '20/25': ('SPA.C.III.6', None), '20/30': ('SPA.C.III.6', None),
    '24/05': ('SPA.C.IV.1', 'SPP.D.4'), '24/15': ('SPA.C.IV.3', 'SPP.D.14'),
    '28/05': ('SPP.A.I', None), '28/10': ('SPP.A.II', None), '28/20': ('SPP.A.IV', None), '28/30': ('SPP.A.V', None), '28/35': ('SPP.A.VI', None), '28/45': ('SPP.A.VIII', None),
    '31/05': ('SPP.C', None), '34/05': ('SPP.D.4', 'SPA.C.II.5quater'), '36/05': ('SPP.D.3', 'SPA.C.II.5quater'), '38/05': ('SPP.D.6', 'SPA.C.II.1'),
    '40/05': ('SPP.D.7', 'SPA.C.II.5quater'), '41/05': ('SPP.D.7', 'SPA.C.II.5quater'), '44/05': ('SPP.D.9', 'SPA.C.II.5quater'),
    '48/05': ('SPP.D.12', 'SPA.C.II.5bis'), '50/05': ('SPP.D.13', 'SPA.C.II.5quater'), '52/05': ('SPP.D.14', 'SPA.C.II.5quater'),
    '55/05': (None, None), '55/10': (None, None),
    '58/05': ('CE.A.1', None), '64/05': ('CE.A.5', None), '64/10': ('CE.A.5', None),
    '66/20': ('CE.B.6', None), '66/25': ('CE.B.6', None), '66/30': ('CE.B.6', None), '68/05': ('CE.B.7', None),
    '70/05': ('CE.B.8', None), '70/10': ('CE.B.8', None), '72/05': ('CE.B.9.a', None), '72/15': ('CE.B.9.b', None), '72/20': ('CE.B.9.c', None), '70/25': ('CE.B.8', None),
    '26/10': ('SPA.D', None), '28/15': ('SPP.A.III', None), '58/10': ('CE.A.1', None), '74/35': ('CE.B.10.a', None), '74/15': ('CE.B.10.a', None), '01/05': ('SPA.A', None), '06/35': ('SPA.B.II.5', None),
    '75/05': ('CE.B.10.b', None), '75/10': ('CE.B.10.b', None), '75/15': ('CE.B.10.b', None), '75/20': ('CE.B.10.b', None), '75/25': ('CE.B.10.b', None), '75/30': ('CE.B.10.b', None),
    '78/10': ('CE.B.10.d', None), '91/05': ('CE.D.19', None), '95/05': ('CE.B.14', None), '96/05': ('CE.E.20', None), '99/05': (None, None),
    '84/05': ('CE.B.14', None), '84/10': ('CE.B.14', None), '87/20': ('CE.C.16', None), '88/20': ('CE.C.17', None), '95/10': ('CE.E.20', None),
}
# voci CEE che lo schema BERP di base non ha e che lo script aggiunge se mancano
CEE_AGGIUNTE = [
    ('SPA.C.III', 'SPA', 330, 2, 'III - Attività finanziarie che non costituiscono immobilizzazioni', 1),
    ('SPA.C.III.6', 'SPA', 336, 3, '6) altri titoli', 1),
    ('SPP.A.V', 'SPP', 150, 2, 'V - Riserve statutarie', 1),
    ('SPP.D.9', 'SPP', 409, 2, '9) debiti verso imprese controllate', 1),
    ('SPP.A.III', 'SPP', 130, 2, 'III - Riserve di rivalutazione', 1),
    ('CE.D', 'CE', 400, 1, 'D) Rettifiche di valore di attività e passività finanziarie', 1),
    ('CE.D.19', 'CE', 419, 2, '19) svalutazioni', -1),
]
# causali Sysdat -> tipo causale BERP
TIPO_CAUSALE = {1: 'FV', 2: 'NV', 9: 'FV', 11: 'FA', 12: 'NA', 19: 'FA', 49: 'FA', 101: 'FA', 336: 'NA', 711: 'FA', 25: 'AP', 27: 'GI', 31: 'IN', 32: 'PA',
                23: 'RT', 26: 'CH', 33: 'IN', 34: 'AM', 35: 'GI', 233: 'FA', 36: 'PA', 37: 'GI', 38: 'GI', 39: 'GI', 52: 'GI', 600: 'F2'}
ACQUISTI = {11, 12, 19, 49, 101, 233, 336, 711}
NON_SPEZZARE = {25, 26, 34, 1, 2, 9} | ACQUISTI   # apertura, chiusura e ammortamenti: una registrazione ciascuna
CONTO_ARR_ATTIVI, CONTO_ARR_PASSIVI = '64/05/100', '84/10/090'

D = lambda v: Decimal(str(v or 0)).quantize(Decimal('0.01'), ROUND_HALF_UP)
spazi = lambda s: re.sub(r'\s+', ' ', (s or '')).strip()


def codice_berp(sysdat: str) -> str:       # '24/05/501' -> 'S24.05.501'
    return PREFISSO + sysdat.replace('/', '.')


def leggi(xlsx):
    import openpyxl
    ws = openpyxl.load_workbook(xlsx, read_only=True, data_only=True).worksheets[0]
    it = ws.iter_rows(values_only=True)
    hdr = next(it)
    return [dict(zip(hdr, r)) for r in it if r and r[0] is not None]


def costruisci(rows):
    ditta = rows[0]['CodiceDitta']
    anno = rows[0]['DataReg'].year
    if {r['CodiceDitta'] for r in rows} != {ditta} or {r['DataReg'].year for r in rows} != {anno}:
        raise SystemExit('Gli export devono essere della stessa ditta e dello stesso esercizio.')
    date = [r['DataReg'] for r in rows]
    if any(b < a for a, b in zip(date, date[1:])):
        raise SystemExit('Le registrazioni non sono in ordine di data: passate i file in ordine di trimestre.')
    conti, anag, causali = {}, {}, {}
    for r in rows:
        cod = r['CodConto'].strip()
        mm, mid, tipo = cod.split('/')[0], cod.split('/')[1], cod[-1]
        if tipo == 'G':
            c3 = cod[:-2]
            conti.setdefault(c3, r['DescConto'].strip())
        else:
            ext = f'{ORIGINE}:{ditta}:{tipo}:{int(mid)}'
            a = anag.setdefault(ext, {'tipo': tipo, 'codice': int(mid), 'mastro': mm, 'ragione': spazi(r['DescConto']), 'anacf': None})
            if not a['ragione'] and r['DescConto']: a['ragione'] = spazi(r['DescConto'])
        causali.setdefault(r['Causale'], spazi((r['DescCausale'] or '')[:16]))
    if 27 in causali: causali[27] = 'S/DO - PAGATA FATTURA'
    # codici anagrafici Sysdat (CodiceAnacf) dalle righe G che hanno il cliente/fornitore come contropartita
    for r in rows:
        cp = (r['Contropartita'] or '').strip()
        if r['CodiceAnacf'] and cp[-1:] in ('C', 'F'):
            ext = f'{ORIGINE}:{ditta}:{cp[-1]}:{int(cp.split("/")[1])}'
            if ext in anag and not anag[ext]['anacf']: anag[ext]['anacf'] = r['CodiceAnacf']
    for k in (CONTO_ARR_ATTIVI, CONTO_ARR_PASSIVI): conti.setdefault(k, 'ABBUONI/ARROTONDAMENTI')
    # conti collettivi per clienti e fornitori
    mastri_cf = sorted({(a['mastro'], a['tipo']) for a in anag.values()})
    collettivi = {}
    for mm, t in mastri_cf:
        c3 = f'{mm}/05/001'
        conti[c3] = 'CLIENTI (partitario)' if t == 'C' else 'FORNITORI (partitario)'
        collettivi[(mm, t)] = c3

    # ------------------------------------------------ registrazioni
    def chiave(r): return (r['DataReg'], r['Causale'], (r['NumDocumento'] or '').strip(), r['DataDocumento'])
    gruppi, cur, sbil = [], [], Decimal(0)
    for r in rows:
        # una registrazione per documento: apertura e documenti IVA (fatture, note, split payment, reverse charge) non si spezzano
        if cur and (chiave(r) != chiave(cur[0]) or (sbil == 0 and r['Causale'] not in NON_SPEZZARE)):
            gruppi.append(cur); cur, sbil = [], Decimal(0)
        cur.append(r); sbil += D(r['ImportoDare']) - D(r['ImportoAvere'])
    gruppi.append(cur)

    movimenti, arrotondamenti = [], []
    for n, g in enumerate(gruppi, 1):
        r0 = g[0]
        righe = []
        for r in g:
            dare, avere = D(r['ImportoDare']), D(r['ImportoAvere'])
            if dare < 0: dare, avere = Decimal(0), avere - dare
            if avere < 0: dare, avere = dare - avere, Decimal(0)
            cod = r['CodConto'].strip(); t = cod[-1]
            if t == 'G': conto, ext = cod[:-2], None
            else: conto, ext = collettivi[(cod.split('/')[0], t)], f'{ORIGINE}:{ditta}:{t}:{int(cod.split("/")[1])}'
            righe.append([conto, ext, dare, avere, r['NumProg']])
        diff = sum(x[2] - x[3] for x in righe)
        if diff != 0:
            if diff > 0: righe.append([CONTO_ARR_ATTIVI, None, Decimal(0), diff, None])
            else: righe.append([CONTO_ARR_PASSIVI, None, -diff, Decimal(0), None])
            arrotondamenti.append((n, r0['DataReg'].date(), spazi(r0['DescCausale']), spazi(r0['NumDocumento']), diff))
        cf = next((x for x in righe if x[1]), None)
        desc = spazi(r0['DescCausale'])
        suffisso = spazi((r0['DescCausale'] or '')[16:])
        numdoc = suffisso if r0['Causale'] in ACQUISTI and suffisso else spazi(r0['NumDocumento'])
        tipo = TIPO_CAUSALE.get(r0['Causale'], 'GI')
        totale = (cf[2] or cf[3]) if cf and tipo in ('FV', 'NV', 'FA', 'NA') else None
        movimenti.append({
            'n': n, 'ext': f'{ORIGINE}:{ditta}:{anno}:{n}', 'numprog': r0['NumProg'], 'trimestre': (r0['DataReg'].month - 1) // 3 + 1, 'data': r0['DataReg'].date(), 'causale': str(r0['Causale']),
            'descrizione': desc[:300], 'numdoc': (numdoc or None) and numdoc[:30],
            'datadoc': r0['DataDocumento'].date() if r0['DataDocumento'] else None,
            'protocollo': spazi(r0['NumDocumento']) or None, 'anag': cf[1] if cf else None, 'totale': totale,
            'righe': righe,
        })
    return {
        'ditta': ditta, 'anno': anno, 'dal': min(r['PeriodoDal'] for r in rows).date(), 'al': max(r['PeriodoAl'] for r in rows).date(),
        'periodi': sorted({(r['PeriodoDal'].date(), r['PeriodoAl'].date()) for r in rows}),
        'conti': conti, 'collettivi': collettivi, 'anagrafiche': anag, 'causali': causali, 'movimenti': movimenti,
        'arrotondamenti': arrotondamenti, 'righe_lette': len(rows),
    }


def info_conto(c3, desc, tipo_cf=None):
    mm, cc, ss = c3.split('/')
    sez = MASTRI[mm][1]
    if mm == '55' and cc == '10': sez = 'O'
    cee, opp = CEE_GRUPPO[f'{mm}/{cc}']
    tipo = 'G'
    if tipo_cf: tipo = tipo_cf
    elif mm == '24' and cc == '05': tipo = 'B'
    elif c3 == '24/15/005': tipo = 'K'
    elif mm in ('18', '48') and 'IVA' in desc.upper() and 'INDETR' not in desc.upper(): tipo = 'I'
    elif mm in ('18', '48') and ('ERARIO' in desc.upper() or 'REGIONI' in desc.upper()): tipo = 'E'
    return {'sezione': sez, 'cee': cee, 'opposto': opp, 'tipo': tipo}


if __name__ == '__main__':
    rows = [r for f in sys.argv[1:-1] for r in (pickle.load(open(f, 'rb')) if f.endswith('.pkl') else leggi(f))]
    m = costruisci(rows)
    pickle.dump(m, open(sys.argv[-1], 'wb'))
    print(len(m['movimenti']), 'registrazioni,', sum(len(x['righe']) for x in m['movimenti']), 'righe,',
          len(m['conti']), 'conti,', len(m['anagrafiche']), 'anagrafiche,', len(m['causali']), 'causali,',
          len(m['arrotondamenti']), 'arrotondamenti')
