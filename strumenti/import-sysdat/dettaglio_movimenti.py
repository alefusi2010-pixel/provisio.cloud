"""Tesoreria > Dettaglio movimenti: pagamenti ricevuti ed effettuati 2025 per l'anteprima: righe del giornale Sysdat sui conti banca e cassa (voce CEE C.IV).
Escluse le registrazioni di apertura e chiusura dei conti. Ogni riga ha un tipo:

- 0 pagamento verso terzi;
- 1 giroconto interno: denaro che passa fra conti propri. Lo è se nella stessa registrazione c'è un altro conto banca/cassa di segno
  opposto (es. versamento da "Incassi clienti" in banca), oppure se il passaggio avviene in DUE registrazioni attraverso un conto
  ponte: cassa A -> conto ponte e conto ponte -> cassa B, stesso importo, entro 92 giorni (es. "Incassi clienti" -> "Banca c/anticipi
  su fatture" -> banca). Conto ponte = conto patrimoniale generico, non cliente/fornitore, non banca/cassa, non finanziamento;
- 3 versamento incassi: giroconto interno (stesse regole del tipo 1) in cui uno dei due conti è un conto di passaggio degli
  incassi (conto di liquidità con descrizione che inizia per "INCASSI", es. 24/15/501 Incassi clienti): gli incassi dei clienti
  vengono registrati lì e poi versati in banca (o richiamati dalla banca, es. SDD insoluti). Sono gli stessi soldi già contati
  negli incassi, quindi non sono giroconti fra banche;
- 2 rettifica contabile: scritture di sistemazione su conti banca/cassa che non sono pagamenti (causale di giroconto con descrizione
  "rettifica", "sistemazione", "assestamento", "riclassifica", "riapertura", "errata/errato", oppure riclassifica su 3 o più conti
  patrimoniali senza clienti, fornitori, costi o ricavi).

Più un flag "storno": uscita verso clienti (storno di un incasso, rimborso) o entrata da fornitori (storno di un pagamento).
Gli storni riducono i ricevuti (o gli effettuati) invece di sommarsi all'altro lato.

Uso: python dettaglio_movimenti.py modello.pkl <uscita json>
Nel database reale la stessa estrazione la fa l'API (/api/tesoreria/dettaglio-movimenti), dalle tabelle contab, con le stesse regole.
"""
import collections
import json
import pickle
import re
import sys
import os

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import modello as M  # noqa: E402

GIORNI_PONTE = 92
def e_transito(descrizione):
    return (descrizione or '').strip().upper().startswith('INCASSI')


PAROLE_RETTIFICA = re.compile(r'RETTIF|SISTEMAZ|ASSEST|RICLASS|RIAPERTUR|ERRAT', re.I)


def estrai(m):
    tipo_cf = {v: t for (mm, t), v in m['collettivi'].items()}
    info = {c: M.info_conto(c, d, tipo_cf.get(c)) for c, d in m['conti'].items()}
    cassa = {c for c, i in info.items() if (i['cee'] or '').startswith('SPA.C.IV') or i['tipo'] in ('B', 'K')}
    transiti = {c for c in cassa if e_transito(m['conti'][c])}
    caus = {str(c['codice']): c['descrizione'] for c in m['causali']} if isinstance(m['causali'], list) else {str(k): v for k, v in m['causali'].items()}
    # categoria "Finanziamenti": registrazioni sui conti di debito dei finanziamenti (stessa regola dell'API e di finanziamenti.py)
    from finanziamenti import ESCLUSI, EXTRA
    fin = {c for c in m['conti'] if (c.startswith('34/05/') and c not in ESCLUSI) or c in EXTRA}
    caus['FIN'] = 'Finanziamenti'

    def ponte_ok(c):
        i = info[c]
        return c not in cassa and c not in fin and i['tipo'] == 'G' and i['sezione'] in ('A', 'P')

    movs = [x for x in m['movimenti'] if M.TIPO_CAUSALE.get(int(x['causale'])) not in ('AP', 'CH')]   # aperture/chiusure: saldi, non pagamenti

    # giroconti in due registrazioni attraverso un conto ponte
    cand = collections.defaultdict(list)
    for x in movs:
        rs = [r for r in x['righe'] if r[2] or r[3]]
        c = [r for r in rs if r[0] in cassa]; o = [r for r in rs if r[0] not in cassa]
        if len(c) == 1 and len(o) == 1 and ponte_ok(o[0][0]):
            v = c[0][2] - c[0][3]
            cand[(o[0][0], abs(v))].append((x['n'], x['data'], v, c[0][0]))
    via_ponte = {}   # registrazione -> True se uno dei due conti di liquidità è un conto di passaggio degli incassi
    for lst in cand.values():
        for n, d, v, cc in lst:
            pari = [cc2 for n2, d2, v2, cc2 in lst if n2 != n and v2 == -v and cc2 != cc and abs((d2 - d).days) <= GIORNI_PONTE]
            if pari:
                via_ponte[n] = cc in transiti or pari[0] in transiti

    conti = sorted(cassa)
    pos = {c: i for i, c in enumerate(conti)}
    righe = []
    for x in movs:
        rb = [r for r in x['righe'] if r[0] in cassa and (r[2] or r[3])]
        if not rb:
            continue
        anag = m['anagrafiche'].get(x['anag'], {}).get('ragione') if x.get('anag') else None
        cat = 'FIN' if any(o[0] in fin for o in x['righe']) else str(x['causale'])
        giro = M.TIPO_CAUSALE.get(int(x['causale'])) == 'GI'
        for r in rb:
            imp = r[2] - r[3]
            opp = [o for o in x['righe'] if o is not r and (o[2] - o[3]) * imp < 0]
            if x['n'] in via_ponte:
                tipo = 3 if via_ponte[x['n']] else 1
            elif any(o[0] in cassa for o in opp):
                tipo = 3 if r[0] in transiti or any(o[0] in transiti for o in opp) else 1
            elif giro and (PAROLE_RETTIFICA.search(x['descrizione'] or '') or
                           (len({o[0] for o in opp}) >= 3 and all(info[o[0]]['tipo'] not in ('C', 'F') and info[o[0]]['sezione'] in ('A', 'P') for o in opp))):
                tipo = 2
            else:
                tipo = 0
            lato = 'C' if imp < 0 else 'F'          # uscita verso clienti / entrata da fornitori
            quota = sum(abs(o[2] - o[3]) for o in opp if info[o[0]]['tipo'] == lato)
            storno = 1 if tipo == 0 and quota * 2 >= abs(imp) else 0
            righe.append([x['n'], x['data'].isoformat(), pos[r[0]], float(imp), anag or '', (x['descrizione'] or '')[:120], cat, tipo, storno])
    return {'conti': [f"S{c.replace('/', '.')} {m['conti'][c]}" for c in conti], 'causali': caus, 'righe': righe}


def riepilogo(d):
    t = collections.Counter()
    for r in d['righe']:
        verso = 'ricevuto' if (r[3] > 0) != bool(r[8]) else 'effettuato'
        k = ({0: 'terzi', 1: 'interno', 2: 'rettifica', 3: 'versamento incassi'}[r[7]], verso, 'storno' if r[8] else '')
        t[k + ('n',)] += 1; t[k + ('eur',)] += r[3]
    return t


if __name__ == '__main__':
    m = pickle.load(open(sys.argv[1], 'rb'))
    d = estrai(m)
    json.dump(d, open(sys.argv[2], 'w', encoding='utf-8'), ensure_ascii=False, separators=(',', ':'))
    print(len(d['righe']), 'righe', os.path.getsize(sys.argv[2]), 'byte')
    for k, v in sorted(riepilogo(d).items()): print(k, round(v, 2))
