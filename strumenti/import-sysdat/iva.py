"""Ricostruzione dei dati IVA e delle fatture ricevute dalle registrazioni del giornale Sysdat.

Per ogni registrazione di vendita o acquisto ricava registro, protocollo, righe del registro IVA
(imponibile, imposta, indetraibile per codice IVA) e, per gli acquisti, la testata della fattura ricevuta.
Poi abbina ai documenti dei fornitori i pagamenti del periodo (FIFO per fornitore, dopo il saldo di apertura).
"""
from decimal import Decimal, ROUND_HALF_UP
import collections

VENDITE = {'1', '2', '9'}
ACQUISTI = {'11', '12', '19', '49', '101', '233', '336', '711'}
NOTE_CREDITO = {'2', '12', '336'}
IVA_ACQ = {'18/20/005', '18/20/010'}
IVA_VEN = {'48/05/045', '48/05/055'}
IVA_SPLIT = '48/05/060'
IVA_INDETR = '84/05/060'
ARROTONDAMENTI = {'64/05/100', '84/10/090'}
TUTTA_IVA = IVA_ACQ | IVA_VEN | {IVA_SPLIT, IVA_INDETR}
ALIQUOTE = [Decimal(22), Decimal(10), Decimal(5), Decimal(4)]
COD_ESENTE = 'SYS0'          # esente / non imponibile, natura da verificare (non c'è nel giornale)
Z = Decimal(0)
q2 = lambda v: v.quantize(Decimal('0.01'), ROUND_HALF_UP)


def scomponi(imponibile, imposta):
    """Imponibile e imposta -> [(aliquota, imponibile, imposta)]; una parte esente se l'aliquota non torna."""
    if imponibile == 0 and imposta == 0: return []
    if imposta == 0: return [(Z, imponibile, Z)]
    for a in ALIQUOTE:
        base = q2(imposta * 100 / a)
        if abs(base - imponibile) <= max(Decimal('0.05'), abs(imponibile) * Decimal('0.0005')):
            return [(a, imponibile, imposta)]
    a = Decimal(22)
    base = q2(imposta * 100 / a)
    if abs(base) < abs(imponibile):          # parte al 22% e resto esente (bolli, servizi esenti, ecc.)
        return [(a, base, imposta), (Z, imponibile - base, Z)]
    return [(a, imponibile, imposta)]        # IVA superiore al 22%: riportata così com'è, da controllare


def analizza(m):
    """Importi con segno: positivi per fatture, negativi per note di credito e storni (come nei registri IVA di BERP)."""
    ris, anomalie = {}, []
    for x in m['movimenti']:
        c = x['causale']
        if c not in VENDITE | ACQUISTI: continue
        righe = x['righe']
        prot = x['protocollo'] or ''
        num, sez = (prot.split('/') + ['00'])[:2] if '/' in prot else (prot, '00')
        protocollo = int(num) if num.strip().isdigit() else None
        cf = [r for r in righe if r[1]]
        anag = max(cf, key=lambda r: r[2] + r[3])[1] if cf else None
        d = lambda conti: sum(r[2] for r in righe if r[0] in conti)
        a = lambda conti: sum(r[3] for r in righe if r[0] in conti)
        altre = [r for r in righe if not r[1] and r[0] not in TUTTA_IVA and r[0] not in ARROTONDAMENTI]
        iva_righe = []
        if c in VENDITE:
            netto = sum(r[2] - r[3] for r in cf)                       # credito verso il cliente
            imp = sum(r[3] - r[2] for r in altre)                      # ricavi
            split = any(r[0] == IVA_SPLIT for r in righe)
            if split:   # IVA dello split payment: la prima riga sul conto IVA c/split (la seconda è lo storno a carico del cliente PA)
                r060 = next(r for r in righe if r[0] == IVA_SPLIT)
                iv = (r060[2] + r060[3]) * (-1 if imp < 0 else 1)
            else:
                iv = a(IVA_VEN) - d(IVA_VEN)
            if imp == 0 and iv == 0: continue
            sg = -1 if imp < 0 or (imp == 0 and iv < 0) else 1
            for al, i1, v1 in scomponi(abs(imp), abs(iv)):
                cod = ('22SP' if split and al == 22 else str(int(al))) if al else ('N2.1' if c == '9' else COD_ESENTE)
                iva_righe.append((cod, 'V', sg * i1, sg * v1, Z))
            ris[x['n']] = {'tipo': 'V', 'registro': f'SYV{sez}', 'sezionale': sez, 'protocollo': protocollo,
                           'righe_iva': iva_righe, 'anag': anag, 'totale': netto, 'split': split}
            atteso = imp if split else imp + iv
            if (iv != 0 and (iv < 0) != (imp < 0)) or abs(atteso - netto) > Decimal('2'):
                anomalie.append((x['n'], 'vendita', x['protocollo'], 'imponibile/IVA non coerenti con il totale del cliente', imp, iv, netto))
        else:
            netto = sum(r[3] - r[2] for r in cf)                       # debito verso il fornitore
            imp = sum(r[2] - r[3] for r in altre)                      # costi / immobilizzazioni
            detr, indetr = d(IVA_ACQ) - a(IVA_ACQ), d({IVA_INDETR}) - a({IVA_INDETR})
            integr = a(IVA_VEN) - d(IVA_VEN)                            # integrazione reverse charge / intra / estero
            iv = detr + indetr
            sg = -1 if imp < 0 or (imp == 0 and netto < 0) else 1
            rc = integr != 0
            if rc:
                iva_righe.append(('22RC', 'A', imp, iv, indetr))
                iva_righe.append(('22RC', 'V', imp, integr, Z))
                parti = [(Decimal(22), abs(imp), Z)]
            else:
                parti = scomponi(abs(imp), abs(iv))
                for al, i1, v1 in parti:
                    if not al: cod, ind = COD_ESENTE, Z
                    else:
                        quota = abs(indetr) if v1 == abs(iv) else (q2(abs(indetr) * v1 / abs(iv)) if iv else Z)
                        if quota and quota == v1: cod = '22ID' if al == 22 else str(int(al))
                        elif quota and al == 22 and abs(quota / v1 - Decimal('0.6')) < Decimal('0.01'): cod = '22D40'
                        else: cod = str(int(al))
                        ind = quota
                    iva_righe.append((cod, 'A', sg * i1, sg * v1, sg * ind))
            costo_princ = max(altre, key=lambda r: r[2] + r[3])[0] if altre else None
            doc = {'numero': x['numdoc'], 'data': x['datadoc'] or x['data'], 'tipo_doc': 'TD04' if sg < 0 or c in NOTE_CREDITO else 'TD01',
                   'imponibile': imp, 'imposta': Z if rc else iv, 'totale': netto,
                   'riepilogo': [(al, sg * i1, Z if rc else sg * v1) for al, i1, v1 in parti],
                   'conto_costo': costo_princ, 'rc': rc, 'integrazione': integr, 'indetraibile': indetr}
            ris[x['n']] = {'tipo': 'A', 'registro': f'SYA{sez}', 'sezionale': sez, 'protocollo': protocollo,
                           'righe_iva': iva_righe, 'anag': anag, 'totale': netto, 'doc': doc}
            if not rc and abs(imp + iv - netto) > Decimal('2'):
                anomalie.append((x['n'], 'acquisto', x['protocollo'], 'imponibile + IVA diverso dal totale del fornitore', imp, iv, netto))
    return ris, anomalie


def pagamenti_fornitori(m, ris):
    """Abbina i pagamenti ai documenti dei fornitori: prima il saldo di apertura, poi le fatture per data (FIFO).
    Restituisce {n registrazione: (pagato, data ultimo pagamento)} e i saldi di apertura residui per fornitore."""
    per_forn = collections.defaultdict(list)       # (data, ordine, tipo, n, importo) importo>0 debito, <0 pagamento/credito
    for x in m['movimenti']:
        for conto, ext, dare, avere, _ in x['righe']:
            if not ext or ':F:' not in ext: continue
            r = ris.get(x['n'])
            if x['causale'] == '26': continue          # chiusura conti al 31/12: non è un pagamento
            if x['causale'] == '25':
                per_forn[ext].append((x['data'], 0, 'apertura', x['n'], avere - dare))
            elif r and r['tipo'] == 'A' and r['anag'] == ext:
                continue                            # il documento si aggiunge sotto, una volta sola
            else:
                per_forn[ext].append((x['data'], 2, 'movimento', x['n'], avere - dare))
    for n, r in ris.items():
        if r['tipo'] == 'A' and r['anag']:
            x = m['movimenti'][n - 1]
            per_forn[r['anag']].append((x['data'], 1, 'documento', n, r['totale']))
    esito, apertura_residua = {}, {}
    for ext, mov in per_forn.items():
        mov.sort(key=lambda t: (t[0], t[1], t[3]))
        aperti = collections.deque()               # [n|'apertura', residuo]
        credito = Z                                # pagamenti/accrediti non ancora assorbiti
        ultimo = {}
        for data, _, tipo, n, imp in mov:
            if imp > 0:
                voce = ['apertura' if tipo == 'apertura' else n, imp]
                if credito > 0:
                    u = min(credito, imp); voce[1] -= u; credito -= u
                    if voce[0] != 'apertura': ultimo[voce[0]] = data
                aperti.append(voce)
            else:
                pag = -imp
                while pag > 0 and aperti:
                    v = aperti[0]; u = min(pag, v[1]); v[1] -= u; pag -= u
                    if v[0] != 'apertura': ultimo[v[0]] = data
                    if v[1] == 0: aperti.popleft()
                credito += pag
        residui = {v[0]: v[1] for v in aperti}
        for data, _, tipo, n, imp in mov:
            if tipo == 'documento':
                tot = ris[n]['totale']
                res = residui.get(n, Z) if tot > 0 else Z
                esito[n] = (tot - res if tot > 0 else tot, ultimo.get(n))
        apertura_residua[ext] = (residui.get('apertura', Z), credito)
    return esito, apertura_residua
