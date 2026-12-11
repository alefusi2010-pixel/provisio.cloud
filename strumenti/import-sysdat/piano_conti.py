"""Nuovo piano dei conti per Previsio (pagina «Piano dei conti nuovo», /piano-conti).

Legge il file Excel del piano dei conti Sysdat (foglio «Piano conti nuovo», codici 0.MM.CC.SSSSS, e foglio
«Raccordo piano fusi») e scrive il file previsio-piano-conti.json.gz (formato previsio-piano-conti-1):

- conti: il piano nuovo con i codici di Previsio, T + MM.CC.SSSSS (0.29.05.00001 -> T29.05.00001; mastro T29, conto T29.05),
  sezione (A/P/C/R/O), voce CEE nello schema di Previsio, movimentabile per i sottoconti;
- raccordo: per ogni conto attuale di Previsio il conto nuovo. Fonti, in quest'ordine: colonna «Conto piano fusi di
  riferimento» del piano, foglio «Raccordo piano fusi» (se il codice indicato esiste nel piano, altrimenti per descrizione),
  colonna «Conto TS di riferimento» per i conti Sysdat (S + codice TS), SCELTE qui sotto per i conti TS che nel piano nuovo
  si dividono in più sottoconti. Un conto usato nell'anno di partenza che non trova posto diventa un sottoconto nuovo
  nello stesso conto dei conti vicini (stesso gruppo TS).

Uso:
  python piano_conti.py PIANO.xlsx conti_previsio.json usati.json DAL uscita.json.gz [raccordo.xlsx]

conti_previsio.json = elenco dei conti di Previsio (GET /api/conti), usati.json = codici con registrazioni dall'anno DAL
(lista di stringhe). raccordo.xlsx (facoltativo) = il raccordo da controllare, una riga per conto attuale.
Il file contiene i nomi di banche e contratti: non va nel repository.
"""
import collections
import difflib
import gzip
import json
import re
import sys

import openpyxl

# conti TS che nel piano nuovo hanno più sottoconti: quello generico scelto per il raccordo (si corregge ricaricando il file)
SCELTE = {
    '34/05/006': '0.29.01.00001',   # mutui e finanziamenti bancari oltre 12 mesi
    '52/05/290': '0.33.03.00005',   # altri debiti
    '66/25/005': '0.50.03.00008',   # merci c/acquisti -> acquisto hardware per rivendita
    '68/05/170': '0.62.02.00003',   # compensi co.co.co.
    '68/05/261': '0.62.01.00008',   # compensi professionali attinenti -> consulenze diverse
}

# voci dello schema CEE di Previsio (berp.SchemaCee): la voce del piano si riporta alla più vicina che esiste
CEE = set('''CE.A CE.A.1 CE.A.2 CE.A.3 CE.A.4 CE.A.5 CE.B CE.B.6 CE.B.7 CE.B.8 CE.B.9 CE.B.9.a CE.B.9.b CE.B.9.c CE.B.9.d CE.B.9.e
CE.B.10 CE.B.10.a CE.B.10.b CE.B.10.c CE.B.10.d CE.B.11 CE.B.12 CE.B.13 CE.B.14 CE.C CE.C.15 CE.C.16 CE.C.17 CE.D CE.D.18 CE.D.19 CE.E CE.E.20
SPA.A SPA.B SPA.B.I SPA.B.I.1 SPA.B.I.2 SPA.B.I.3 SPA.B.I.4 SPA.B.I.5 SPA.B.I.6 SPA.B.I.7 SPA.B.II SPA.B.II.1 SPA.B.II.2 SPA.B.II.3
SPA.B.II.4 SPA.B.II.5 SPA.B.III SPA.B.III.1 SPA.B.III.2 SPA.B.III.3 SPA.C SPA.C.I SPA.C.I.1 SPA.C.I.2 SPA.C.I.3 SPA.C.I.4 SPA.C.I.5
SPA.C.II SPA.C.II.1 SPA.C.II.5bis SPA.C.II.5ter SPA.C.II.5quater SPA.C.III SPA.C.III.6 SPA.C.IV SPA.C.IV.1 SPA.C.IV.3 SPA.D
SPP.A SPP.A.I SPP.A.II SPP.A.III SPP.A.IV SPP.A.V SPP.A.VI SPP.A.VIII SPP.A.IX SPP.B SPP.C SPP.D SPP.D.3 SPP.D.4 SPP.D.5 SPP.D.6
SPP.D.7 SPP.D.9 SPP.D.12 SPP.D.13 SPP.D.14 SPP.E'''.split())

SEZIONE = {"Attivita'": 'A', "Passivita'": 'P', 'Costi': 'C', 'Ricavi': 'R'}


def codice(sysdat):
    """0.29.05.00001 -> T29.05.00001, 0.29.05.00000 -> T29.05, 0.29.00.00000 -> T29."""
    _, m, c, s = sysdat.split('.')
    return 'T' + m + ('' if c == '00' else '.' + c) + ('' if s == '00000' else '.' + s)


def cee(voce, sezione):
    """Voce del piano (SP B.I.4, CE B.10.a, CE 20...) -> voce dello schema di Previsio, o None."""
    if not voce or not (voce.startswith('SP') or voce.startswith('CE')):
        return None
    v = voce[2:].strip().replace('-bis', 'bis')
    if voce.startswith('CE'):
        c = 'CE.E.20' if v == '20' else 'CE.' + v
    else:
        attivo = re.match(r'^(B\.(I|II|III)\b|C\.(I|II|III|IV)\b)', v) or (v in ('A', 'B', 'C', 'D') and sezione == 'A')
        c = ('SPA.' if attivo else 'SPP.') + v
    while c not in CEE and '.' in c:
        c = c.rsplit('.', 1)[0]
    return c if c in CEE else None


def leggi(xlsx):
    wb = openpyxl.load_workbook(xlsx, read_only=True, data_only=True)
    righe = [r for r in wb['Piano conti nuovo'].iter_rows(min_row=2, values_only=True) if r and r[0]]
    racc = [r for r in wb['Raccordo piano fusi'].iter_rows(min_row=2, values_only=True) if r and r[0]]
    return righe, racc


def main(xlsx, f_conti, f_usati, dal, uscita, f_xlsx=None):
    righe, racc = leggi(xlsx)
    piano = {r[0]: r for r in righe}
    sotto = [r for r in righe if r[14] == 'Sottoconto']

    # conti del piano: sezione dei sottoconti dal tipo conto, dei mastri e conti dalla maggioranza dei sottoconti
    sez = {r[0]: ('O' if r[18] == 'Nota integrativa' else SEZIONE.get(r[2])) for r in sotto}
    per_padre = collections.defaultdict(collections.Counter)
    for r in sotto:
        _, m, c, _ = r[0].split('.')
        if sez[r[0]]:
            per_padre[f'0.{m}.00.00000'][sez[r[0]]] += 1
            per_padre[f'0.{m}.{c}.00000'][sez[r[0]]] += 1
    conti = []
    for r in righe:
        liv = {'Mastro': 1, 'Conto': 2, 'Sottoconto': 3}[r[14]]
        s = sez.get(r[0]) or (per_padre[r[0]].most_common(1)[0][0] if per_padre[r[0]] else None)
        conti.append({'codice': codice(r[0]), 'descrizione': r[1].strip('* ').strip(), 'livello': liv, 'sezione': s,
                      'cee': cee(r[18], s) if liv == 3 else None, 'movimentabile': liv == 3, 'sysdat': r[0]})

    # raccordo dal piano fusi: colonna U del piano, poi foglio di raccordo
    per_desc = {r[1].strip().upper(): r[0] for r in sotto}
    fusi = {}
    for r in sotto:
        for f in re.split(r'[;,]\s*', str(r[20] or '')):
            if f.strip():
                fusi.setdefault(f.strip(), []).append(r[0])
    raccordo, criterio = {}, {}
    nuovi = []

    def crea(sysdat, descrizione, sezione, voce, k):
        """Sottoconto nuovo nel conto 0.MM.CC di sysdat: il numero indicato se è libero, altrimenti il primo libero."""
        conto = sysdat[:7]
        if sysdat in piano:
            sysdat = f'{conto}.{max(int(x[8:]) for x in piano if x.startswith(conto + ".") and x[8:] != "00000") + 1:05d}'
        conti.append({'codice': codice(sysdat), 'descrizione': descrizione[:60], 'livello': 3, 'sezione': sezione, 'cee': voce,
                      'movimentabile': True, 'sysdat': sysdat, 'origine': 'Dal piano precedente'})
        piano[sysdat] = (sysdat, descrizione)
        nuovi.append((k, sysdat))
        return sysdat

    for r in racc:
        vecchio, dest = r[0].strip(), r[5]
        if vecchio in fusi:
            scelto = dest if dest in fusi[vecchio] else fusi[vecchio][0]
            raccordo[vecchio], criterio[vecchio] = scelto, 'piano fusi'
        elif dest in piano:
            raccordo[vecchio], criterio[vecchio] = dest, 'raccordo'
        elif r[4] != 'Aggiunto' and (r[6] or '').strip().upper() in per_desc:   # già presente con un altro numero
            raccordo[vecchio], criterio[vecchio] = per_desc[r[6].strip().upper()], 'raccordo (per descrizione)'
        elif dest and re.match(r'^0\.\d\d\.\d\d\.\d{5}$', dest) and dest[:7] + '.00000' in piano:   # sottoconto aggiunto dal raccordo
            raccordo[vecchio] = crea(dest, r[6] or r[1], SEZIONE.get((r[2] or '').replace('à', "a'")), r[3], vecchio)
            criterio[vecchio] = 'raccordo (sottoconto aggiunto)'
    for f, dd in fusi.items():
        if f not in raccordo:
            raccordo[f], criterio[f] = dd[0], 'piano fusi'

    # conti di Previsio che il piano fusi non conosce: codice TS, scelte, conti vicini
    attuali = {c['codice']: c for c in json.load(open(f_conti, encoding='utf-8')) if c.get('livello', 3) == 3 or c.get('movimentabile')}
    usati = set(json.load(open(f_usati, encoding='utf-8')))
    per_ts = collections.defaultdict(list)
    for r in sotto:
        for t in re.split(r'[;,]\s*', str(r[16] or '')):
            if t.strip():
                per_ts[t.strip()].append(r[0])
    gruppo = collections.defaultdict(collections.Counter)      # gruppo TS 'xx/yy' -> conti nuovi (0.MM.CC) dei vicini
    for t, dd in per_ts.items():
        if re.match(r'^\d\d/\d\d/\d\d\d$', t):
            for d in dd:
                gruppo[t[:5]][d[:7]] += 1
    per_sez = collections.defaultdict(dict)       # sezione -> descrizione -> sottoconto, per i conti senza codice TS nel piano
    for r in sotto:
        per_sez[sez[r[0]]][r[1].strip().upper()] = r[0]
    for k in sorted(attuali):
        if k in raccordo or k.startswith('T'):
            continue
        ts = k[1:].replace('.', '/') if re.match(r'^S\d\d\.\d\d\.\d\d\d$', k) else None
        cand = per_ts.get(ts, []) if ts else []
        if ts in SCELTE:
            raccordo[k], criterio[k] = SCELTE[ts], 'scelta (conto generico)'
        elif len(cand) == 1:
            raccordo[k], criterio[k] = cand[0], 'codice TS'
        elif cand:
            d = attuali[k]['descrizione'].upper()
            raccordo[k] = max(cand, key=lambda x: difflib.SequenceMatcher(None, d, piano[x][1].upper()).ratio())
            criterio[k] = 'codice TS (più conti: il più simile)'
        elif k in usati and ts:
            d = attuali[k]['descrizione'].upper()
            s = attuali[k].get('sezione') or ('R' if '58' <= ts[:2] <= '64' else 'C' if ts[:2] >= '66' else None)   # mastri TS di conto economico
            vicini = per_sez.get(s) or {r[1].strip().upper(): r[0] for r in sotto}
            simili = difflib.get_close_matches(d, vicini, 1, 0.0)
            simile = vicini[simili[0]] if simili else None
            rapporto = difflib.SequenceMatcher(None, d, simili[0]).ratio() if simili else 0
            if ts[:5] in ('24/05', '34/05', '36/05') and gruppo[ts[:5]]:      # banche e finanziamenti: un sottoconto per rapporto
                conto = gruppo[ts[:5]].most_common(1)[0][0]
            elif simile and rapporto >= 0.8:
                raccordo[k], criterio[k] = simile, 'per descrizione'
                continue
            elif simile:
                conto = simile[:7]
            elif gruppo[ts[:5]]:
                conto = gruppo[ts[:5]].most_common(1)[0][0]
            else:
                continue
            raccordo[k] = crea(conto + '.00000', attuali[k]['descrizione'], s, attuali[k].get('cee'), k)
            criterio[k] = 'nuovo sottoconto'

    esistenti = set(attuali)
    out = [{'vecchio': k, 'nuovo': codice(v), 'criterio': criterio[k]} for k, v in sorted(raccordo.items()) if k in esistenti or not attuali]
    senza = sorted(k for k in usati if k in attuali and k not in raccordo and not k.startswith('T'))
    doc = {'formato': 'previsio-piano-conti-1', 'nome': 'Piano dei conti integrato Sysdat - operatore TLC', 'dal': int(dal),
           'fonte': xlsx.rsplit('/', 1)[-1], 'conti': [{k: v for k, v in c.items() if k != 'sysdat'} for c in conti], 'raccordo': out}
    with gzip.open(uscita, 'wt', encoding='utf-8') as f:
        json.dump(doc, f, ensure_ascii=False)
    print(f'{uscita}: {len(conti)} conti ({len(nuovi)} sottoconti nuovi dal piano precedente), raccordo {len(out)} conti; '
          f'per criterio {dict(collections.Counter(x["criterio"] for x in out))}')
    if senza:
        print(f'ATTENZIONE: {len(senza)} conti usati dal {dal} senza raccordo: {", ".join(senza)}')

    if f_xlsx:
        wb = openpyxl.Workbook()
        ws = wb.active
        ws.title = 'Raccordo'
        ws.append(['Conto attuale', 'Descrizione attuale', f'Usato dal {dal}', 'Conto nuovo Previsio', 'Codice Sysdat',
                   'Descrizione nuova', 'Criterio'])
        for x in out:
            sys_ = next(c['sysdat'] for c in conti if c['codice'] == x['nuovo'])
            ws.append([x['vecchio'], attuali.get(x['vecchio'], {}).get('descrizione'), 'sì' if x['vecchio'] in usati else '',
                       x['nuovo'], sys_, piano[sys_][1], x['criterio']])
        for k in senza:
            ws.append([k, attuali[k]['descrizione'], 'sì', None, None, None, 'SENZA RACCORDO'])
        for col, w in zip('ABCDEFG', (14, 38, 10, 16, 16, 38, 34)):
            ws.column_dimensions[col].width = w
        ws.freeze_panes = 'A2'
        ws.auto_filter.ref = ws.dimensions
        wb.save(f_xlsx)
        print(f'{f_xlsx}: raccordo da controllare')


if __name__ == '__main__':
    if len(sys.argv) not in (6, 7):
        sys.exit(__doc__)
    main(*sys.argv[1:])
