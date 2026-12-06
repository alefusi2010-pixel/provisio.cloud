"""Solo per l'anteprima (simulazione): riduce il giornale Sysdat a un JSON compatto per web/src/demo.
Fatture di vendita e incassi/saldi fattura sono riepilogati per giorno e causale; le altre registrazioni restano una per una.
Clienti e fornitori confluiscono nei conti collettivi. I saldi per conto sono identici a quelli dello script SQL.

Uso: python demo_json.py modello.pkl ../../web/src/demo/sysdat<anno>.json [emesse.pkl]
Con emesse.pkl i ricavi delle fatture abbinate sono ripartiti sui sottoconti per categoria, come nello script 16.
"""
import json, pickle, sys, collections
from decimal import Decimal
sys.path.insert(0, __import__('os').path.dirname(__file__))
from modello import MASTRI, GRUPPI, CEE_AGGIUNTE, TIPO_CAUSALE, codice_berp, info_conto
from iva import analizza, pagamenti_fornitori, Z

RIEPILOGATE = {'1', '27'}


def basi(anno):
    """id di partenza per registrazioni, fatture ricevute e liquidazioni: diversi per ogni esercizio, l'anteprima li carica insieme"""
    if anno == 2025: return 500000, 700000, 900
    return 5000000 + (2025 - anno) * 1000000, 5700000 + (2025 - anno) * 1000000, 900 - (2025 - anno) * 20


def genera(m, rip=None):
    rip = rip or {}
    B_MOV, B_PAS, B_LIQ = basi(m['anno'])
    from ricavi_categorie import CONTO_SYSDAT, CONTI as CONTI_RIC
    conti = m['conti']
    tipo_cf = {v: t for (mm, t), v in m['collettivi'].items()}
    out_conti = []
    for mm in sorted({c.split('/')[0] for c in conti}):
        out_conti.append({'codice': codice_berp(mm), 'descrizione': MASTRI[mm][0], 'livello': 1, 'sezione': MASTRI[mm][1], 'tipo': 'G', 'cee': None, 'ceeOpposto': None})
    for gg in sorted({'/'.join(c.split('/')[:2]) for c in conti}):
        out_conti.append({'codice': codice_berp(gg), 'descrizione': GRUPPI[gg], 'livello': 2, 'sezione': 'O' if gg == '55/10' else MASTRI[gg[:2]][1], 'tipo': 'G', 'cee': None, 'ceeOpposto': None})
    for c3 in sorted(conti):
        i = info_conto(c3, conti[c3], tipo_cf.get(c3))
        out_conti.append({'codice': codice_berp(c3), 'descrizione': conti[c3], 'livello': 3, 'sezione': i['sezione'], 'tipo': i['tipo'], 'cee': i['cee'], 'ceeOpposto': i['opposto']})

    gruppi = collections.OrderedDict()
    for x in m['movimenti']:
        k = (x['data'], x['causale']) if x['causale'] in RIEPILOGATE else ('n', x['n'])
        gruppi.setdefault(k, []).append(x)
    movs = []
    for i, (k, xs) in enumerate(gruppi.items(), 1):
        somme = collections.OrderedDict()
        for x in xs:
            r_cat = rip.get(x['n'])
            for conto, ext, dare, avere, _ in x['righe']:
                if r_cat and conto == CONTO_SYSDAT: continue
                s = somme.setdefault(codice_berp(conto), [Decimal(0), Decimal(0)])
                s[0] += dare; s[1] += avere
            if r_cat:
                for c, v in r_cat[1].items():
                    s = somme.setdefault(c, [Decimal(0), Decimal(0)])
                    if v > 0: s[1] += v
                    else: s[0] -= v
        righe = []
        desc = lambda c: CONTI_RIC[c] if c.startswith('30.') else conti[c[1:].replace('.', '/')]
        for conto, (d, a) in somme.items():
            if d: righe.append({'conto': conto, 'dare': float(d), 'avere': 0, 'descrizione': desc(conto)})
            if a: righe.append({'conto': conto, 'dare': 0, 'avere': float(a), 'descrizione': desc(conto)})
        x0 = xs[0]
        riep = k[0] != 'n'
        descr = (f"{m['causali'][int(x0['causale'])]} – riepilogo del giorno ({len(xs)} registrazioni Sysdat)" if riep else x0['descrizione'])
        movs.append({'id': B_MOV + i, 'numeroRegistrazione': i, 'dataRegistrazione': x0['data'].isoformat(), 'causaleCodice': x0['causale'],
                     'descrizione': descr, 'numeroDocumento': None if riep else x0['numdoc'],
                     'totale': float(sum(Decimal(str(r['dare'])) for r in righe)), 'origine': 'SYSDAT', 'righe': righe, 'iva': []})
    # scritture di assestamento BERP (stesse dello script 12)
    import assestamenti as A
    nomi = {c: d for c, d, *_ in A.CONTI}
    for c, d, l, padre, sez, voce in A.CONTI:
        if not any(o['codice'] == c for o in out_conti):
            out_conti.append({'codice': c, 'descrizione': d, 'livello': l, 'sezione': sez, 'tipo': 'G', 'cee': voce, 'ceeOpposto': None})
    for sc in A.scritture(m):
        i = len(movs) + 1
        righe = [{'conto': c, 'dare': float(d), 'avere': float(a), 'descrizione': nomi.get(c, c)} for c, d, a in sc['righe']]
        movs.append({'id': B_MOV + i, 'numeroRegistrazione': i, 'dataRegistrazione': sc['data'], 'causaleCodice': sc['causale'],
                     'descrizione': sc['descrizione'], 'numeroDocumento': None, 'totale': float(sum(r[1] for r in sc['righe'])),
                     'origine': A.ORIGINE, 'righe': righe, 'iva': []})
    causali = [{'codice': str(c), 'descrizione': f'{d} (Sysdat)', 'tipo': TIPO_CAUSALE.get(c, 'GI')} for c, d in sorted(m['causali'].items())]
    cee = [{'codice': c, 'prospetto': p, 'ordine': o, 'livello': l, 'descrizione': d} for c, p, o, l, d, s in CEE_AGGIUNTE]
    # registri IVA: vendite riepilogate per giorno, registro e codice; acquisti documento per documento
    ris, _ = analizza(m)
    pagato, _ = pagamenti_fornitori(m, ris)
    mov = {x['n']: x for x in m['movimenti']}
    aliq = lambda c: 22 if c.startswith('22') else int(c) if c.isdigit() else 0
    vend = collections.OrderedDict()
    registro = []
    for n, r in sorted(ris.items()):
        x = mov[n]
        if r['tipo'] == 'V':
            for cod, t, imp, iv, ind in r['righe_iva']:
                k = (x['data'], r['registro'], cod)
                v = vend.setdefault(k, [Z, Z, 0, None]); v[0] += imp; v[1] += iv; v[2] += 1; v[3] = v[3] or r['protocollo']
        else:
            nome = m['anagrafiche'].get(r['anag'], {}).get('ragione', '')
            for cod, t, imp, iv, ind in r['righe_iva']:
                registro.append({'registro': r['registro'] if t == 'A' else 'SYV00', 'tipoRegistro': t, 'protocollo': r['protocollo'], 'dataRegistrazione': x['data'].isoformat(),
                                 'numeroDocumento': r['doc']['numero'], 'dataDocumento': r['doc']['data'].isoformat(), 'ragioneSociale': nome,
                                 'codiceIVA': cod, 'aliquota': aliq(cod), 'imponibile': float(imp), 'imposta': float(iv), 'impostaIndetraibile': float(ind)})
    for (dt, reg, cod), (imp, iv, nd, prot) in vend.items():
        registro.append({'registro': reg, 'tipoRegistro': 'V', 'protocollo': prot, 'dataRegistrazione': dt.isoformat(), 'numeroDocumento': f'{nd} fatture',
                         'dataDocumento': dt.isoformat(), 'ragioneSociale': f'Riepilogo del giorno ({nd} documenti)', 'codiceIVA': cod, 'aliquota': aliq(cod),
                         'imponibile': float(imp), 'imposta': float(iv), 'impostaIndetraibile': 0})
    registro.sort(key=lambda r: (r['tipoRegistro'] != 'V', r['registro'], r['dataRegistrazione'], r['protocollo'] or 0))
    # liquidazioni mensili calcolate come in BERP (split payment escluso dall'IVA esigibile)
    liq, credito = [], Decimal(0)
    for mese in range(1, 13):
        righe = [r for r in registro if int(r['dataRegistrazione'][5:7]) == mese and r['dataRegistrazione'][:4] == str(m['anno'])]
        if not righe: continue
        D = lambda v: Decimal(str(v))
        att = sum(D(r['imponibile']) for r in righe if r['tipoRegistro'] == 'V' and r['codiceIVA'] != '22RC')
        pas = sum(D(r['imponibile']) for r in righe if r['tipoRegistro'] == 'A')
        esig = sum(D(r['imposta']) for r in righe if r['tipoRegistro'] == 'V' and r['codiceIVA'] != '22SP')
        detr = sum(D(r['imposta']) - D(r['impostaIndetraibile']) for r in righe if r['tipoRegistro'] == 'A')
        dov = esig - detr
        netto = dov - credito
        liq.append({'id': B_LIQ + mese, 'anno': m['anno'], 'periodo': mese, 'periodicita': 'M', 'dataInizio': f"{m['anno']}-{mese:02d}-01",
                    'dataFine': f"{m['anno']}-{mese:02d}-{[31,28,31,30,31,30,31,31,30,31,30,31][mese-1]}", 'totOperazioniAttive': float(att), 'totOperazioniPassive': float(pas),
                    'ivaEsigibile': float(esig), 'ivaDetratta': float(detr), 'ivaDovuta': float(dov), 'debitoPrecedente': 0, 'creditoPrecedente': float(credito),
                    'creditoAnnoPrecedente': 0, 'creditiImposta': 0, 'interessi': 0, 'acconto': 0,
                    'importoDaVersare': float(netto) if netto >= Decimal('25.82') else 0, 'importoACredito': float(-netto) if netto < 0 else 0,
                    'definitiva': False, 'movimentoId': None, 'f24Id': None})
        credito = -netto if netto < 0 else Decimal(0)
    # fatture ricevute ricostruite
    passive = []
    for i, (n, r) in enumerate(sorted((k, v) for k, v in ris.items() if v['tipo'] == 'A'), 1):
        dd, x = r['doc'], mov[n]
        pag, dpag = pagato.get(n, (Z, None))
        res = dd['totale'] - pag if dd['totale'] > 0 else Z
        stato = 'nota di credito' if dd['totale'] <= 0 else 'pagata' if res <= 0 else 'pagata in parte' if pag > 0 else 'da pagare'
        passive.append({'id': B_PAS + i, 'nomeFile': f"Giornale Sysdat prot. {x['protocollo']}", 'fornitoreId': None, 'partitaIVAFornitore': None,
                        'denominazioneFornitore': m['anagrafiche'].get(r['anag'], {}).get('ragione', ''), 'tipoDocumento': dd['tipo_doc'], 'numero': dd['numero'],
                        'data': dd['data'].isoformat(), 'imponibile': float(dd['imponibile']), 'imposta': float(dd['imposta']), 'totale': float(dd['totale']),
                        'ritenutaImporto': 0, 'stato': 'R', 'categoria': f'Sysdat · {stato}' + (f' (residuo {res:.2f})' if pag > 0 and res > 0 else ''),
                        'riepiloghi': [{'id': 0, 'aliquota': float(al), 'natura': None, 'imponibile': float(imp), 'imposta': float(iv),
                                        'codice': '22RC' if dd['rc'] else (str(int(al)) if al else 'SYS0'), 'conto': codice_berp(dd['conto_costo']) if dd['conto_costo'] else None}
                                       for al, imp, iv in dd['riepilogo']], 'scadenzeDoc': []})
    registri = sorted({r['registro'] for r in registro})
    return {'anno': m['anno'], 'dal': m['dal'].isoformat(), 'al': m['al'].isoformat(), 'conti': out_conti, 'cee': cee, 'causali': causali, 'movimenti': movs,
            'registri': registri, 'registro': registro, 'liquidazioni': liq, 'passive': passive}


if __name__ == '__main__':
    m = pickle.load(open(sys.argv[1], 'rb'))
    rip = None
    if len(sys.argv) > 3:
        from ricavi_categorie import calcola
        rip, _, _ = calcola(m, pickle.load(open(sys.argv[3], 'rb'))['fatture'])
    d = genera(m, rip)
    json.dump(d, open(sys.argv[2], 'w', encoding='utf-8'), ensure_ascii=False, separators=(',', ':'))
    print(len(d['movimenti']), 'registrazioni,', sum(len(x['righe']) for x in d['movimenti']), 'righe,', len(d['conti']), 'conti')
