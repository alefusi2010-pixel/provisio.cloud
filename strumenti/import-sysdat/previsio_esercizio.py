"""File di un esercizio storico per Previsio (pagina /importa-esercizio): giornale Sysdat già ridotto per l'anteprima
(demo_json.py), prima nota di tesoreria (dettaglio_movimenti.py) e finanziamenti dell'anno (finanziamenti.py).

Uso: python previsio_esercizio.py modello<anno>.pkl sysdat<anno>.json movimenti<anno>.json <uscita>.json.gz

Il file contiene solo dati dell'esercizio indicato. Previsio lo carica in un'unica transazione e lo rifiuta se l'esercizio
ha già registrazioni: non cancella e non modifica niente di esistente.
"""
import gzip
import json
import os
import pickle
import sys
from decimal import Decimal

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import finanziamenti as F  # noqa: E402
from fatture_emesse import gruppi_demo  # noqa: E402

REG_SYS = {'SYV00': 'Vendite Sysdat sez. 00', 'SYV01': 'Vendite Sysdat sez. 01', 'SYV04': 'Vendite Sysdat sez. 04 (split payment PA)', 'SYA00': 'Acquisti Sysdat sez. 00'}
r2 = lambda v: float(Decimal(str(v)).quantize(Decimal('0.01')))


def genera(m, sys_json, mov_json):
    anno = m['anno']
    d = sys_json
    movimenti = []
    dare = avere = Decimal(0); nrighe = 0
    for x in d['movimenti']:
        righe = [{'conto': r['conto'], 'dare': r2(r['dare']), 'avere': r2(r['avere']), 'descrizione': (r.get('descrizione') or '')[:500]} for r in x['righe']]
        dare += sum(Decimal(str(r['dare'])) for r in righe); avere += sum(Decimal(str(r['avere'])) for r in righe); nrighe += len(righe)
        movimenti.append({'id': x['id'], 'numeroRegistrazione': x['numeroRegistrazione'], 'dataRegistrazione': x['dataRegistrazione'], 'causaleCodice': x['causaleCodice'],
                          'descrizione': (x['descrizione'] or '')[:500], 'numeroDocumento': x.get('numeroDocumento'), 'totale': r2(x['totale']), 'origine': x['origine'], 'righe': righe})
    registri = [{'codice': c, 'descrizione': REG_SYS.get(c, c), 'tipo': c[2], 'sezionale': '/' + c[3:] if c[2] == 'V' else ''} for c in d['registri']]
    liq = [{k: v for k, v in l.items() if k not in ('id', 'anno', 'movimentoId', 'f24Id')} for l in d['liquidazioni']]
    passive = [{'id': p['id'], 'nomeFile': p['nomeFile'], 'partitaIVAFornitore': p.get('partitaIVAFornitore'), 'denominazioneFornitore': p['denominazioneFornitore'],
                'tipoDocumento': p['tipoDocumento'] or 'TD01', 'numero': p['numero'], 'data': p['data'], 'imponibile': p['imponibile'], 'imposta': p['imposta'],
                'totale': p['totale'], 'ritenutaImporto': p.get('ritenutaImporto') or 0, 'stato': p.get('stato') or 'R', 'categoria': p.get('categoria'),
                'riepiloghi': [{'aliquota': r['aliquota'], 'natura': r.get('natura'), 'imponibile': r['imponibile'], 'imposta': r['imposta'], 'codice': r.get('codice'), 'conto': r.get('conto')}
                               for r in p['riepiloghi']]} for p in d['passive']]
    pn = [{'registrazione': r[0], 'data': r[1], 'conto': mov_json['conti'][r[2]], 'importo': r[3], 'controparte': r[4] or None, 'descrizione': r[5],
           'categoria': mov_json['causali'].get(r[6], f'Causale {r[6]}'), 'interno': r[7] in (1, 3), 'versamento': r[7] == 3, 'rettifica': r[7] == 2, 'storno': r[8] == 1}
          for r in mov_json['righe']]
    # finanziamenti: stock al 1° gennaio = apertura dell'anno, variazioni collegate alle registrazioni (stessi id dell'anteprima)
    fin, var = F.estrai(m)
    idmov = gruppi_demo(m)
    finanz = {'stock': [{'codice': f['codice'], 'stock': r2(f['stock']), 'nota': f"Saldo di apertura al 01/01/{anno} del giornale Sysdat"} for f in fin],
              'variazioni': [{'codice': F.berp(v['conto']), 'data': v['data'], 'tipo': v['tipo'], 'quotaCapitale': r2(v['capitale']),
                              'quotaInteressi': r2(max(v['interessi'], Decimal(0))), 'spese': r2(max(v['spese'], Decimal(0))),
                              'contoBanca': F.berp(v['banca']) if v['banca'] else None, 'descrizione': v['descrizione'], 'movimentoId': idmov.get(v['n'])} for v in var]}
    # anagrafica di tutti i finanziamenti movimentati nell'anno, anche quelli estinti: Previsio crea quelli che mancano (attivo = debito a fine anno)
    mov = {}
    for v in var:
        segno = -1 if v['tipo'] == 'RATA' else 1                     # rata riduce il debito; erogazione e rettifica lo aumentano
        mov[v['conto']] = mov.get(v['conto'], Decimal(0)) + segno * v['capitale']
    finanz['anagrafica'] = [{'codice': f['codice'], 'descrizione': f['descrizione'], 'tipo': f['tipo'], 'contoDebito': F.berp(f['conto']),
                             'contoBanca': F.berp(f['banca']) if f['banca'] else None,
                             'contoInteressi': F.berp(f['interessi']) if f['interessi'] else None, 'contoSpese': F.berp(f['spese']) if f['spese'] else None,
                             'debitoFine': r2(f['stock'] + mov.get(f['conto'], Decimal(0))),
                             'attivo': abs(f['stock'] + mov.get(f['conto'], Decimal(0))) >= 1} for f in fin]
    return {
        'formato': 'previsio-esercizio-1', 'anno': anno, 'origine': 'SYSDAT', 'statoEsercizio': 'C',
        'fonte': f"Libro giornale Sysdat {anno}, ditta {m['ditta']}, dal {m['dal']:%d/%m/%Y} al {m['al']:%d/%m/%Y}",
        'controlli': {'movimenti': len(movimenti), 'righe': nrighe, 'dare': float(dare), 'avere': float(avere)},
        'conti': [{'codice': c['codice'], 'descrizione': c['descrizione'], 'livello': c['livello'], 'sezione': c['sezione'], 'tipo': c['tipo'],
                   'cee': c['cee'], 'ceeOpposto': c['ceeOpposto'], 'movimentabile': c['livello'] == 3} for c in d['conti']],
        'schemaCee': d['cee'], 'causali': d['causali'], 'registriIva': registri, 'movimenti': movimenti,
        'registroIva': d['registro'], 'primaNota': pn, 'liquidazioni': liq, 'fatturePassive': passive, 'finanziamenti': finanz,
    }


if __name__ == '__main__':
    m = pickle.load(open(sys.argv[1], 'rb'))
    out = genera(m, json.load(open(sys.argv[2], encoding='utf-8')), json.load(open(sys.argv[3], encoding='utf-8')))
    testo = json.dumps(out, ensure_ascii=False, separators=(',', ':')).encode('utf-8')
    with gzip.open(sys.argv[4], 'wb', compresslevel=9) as f: f.write(testo)
    c = out['controlli']
    print(f"esercizio {out['anno']}: {c['movimenti']} registrazioni, {c['righe']} righe, dare {c['dare']:,.2f} avere {c['avere']:,.2f}; "
          f"registro IVA {len(out['registroIva'])}, prima nota {len(out['primaNota'])}, liquidazioni {len(out['liquidazioni'])}, "
          f"fatture ricevute {len(out['fatturePassive'])}, finanziamenti {len(out['finanziamenti']['stock'])} ({sum(not x['attivo'] for x in out['finanziamenti']['anagrafica'])} estinti nell'anno) / {len(out['finanziamenti']['variazioni'])} variazioni; "
          f"{len(testo):,} byte, compresso {os.path.getsize(sys.argv[4]):,}")
