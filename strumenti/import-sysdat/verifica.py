"""Bilancio di verifica atteso ed elenco degli arrotondamenti, per controllare l'import dopo l'esecuzione.

Uso: python verifica.py modello.pkl <cartella di uscita>
"""
import csv, collections, pickle, sys
from decimal import Decimal
sys.path.insert(0, __import__('os').path.dirname(__file__))
from modello import codice_berp, info_conto

m = pickle.load(open(sys.argv[1], 'rb'))
out = sys.argv[2]
anno = m['anno']
tot = collections.defaultdict(lambda: [Decimal(0), Decimal(0)])
for x in m['movimenti']:
    if x['causale'] == '26': continue          # chiusura conti al 31/12: esclusa, come nel bilancio di verifica di BERP
    for r in x['righe']:
        tot[r[0]][0] += r[2]; tot[r[0]][1] += r[3]
it = lambda v: f'{v:.2f}'.replace('.', ',')
with open(f'{out}/verifica_attesa_{anno}.csv', 'w', newline='', encoding='utf-8-sig') as f:
    w = csv.writer(f, delimiter=';')
    w.writerow(['Conto BERP', 'Conto Sysdat', 'Descrizione', 'Voce CEE', 'Dare', 'Avere', 'Saldo'])
    for c in sorted(tot):
        d, a = tot[c]
        w.writerow([codice_berp(c), c, m['conti'][c], info_conto(c, m['conti'][c])['cee'] or '', it(d), it(a), it(d - a)])
with open(f'{out}/arrotondamenti_{anno}.csv', 'w', newline='', encoding='utf-8-sig') as f:
    w = csv.writer(f, delimiter=';')
    w.writerow(['Registrazione BERP', 'Data', 'Causale', 'Documento', 'Differenza (dare - avere)', 'Conto usato'])
    for n, dt, c, doc, diff in m['arrotondamenti']:
        w.writerow([n, dt.strftime('%d/%m/%Y'), c, doc, it(diff), codice_berp('64/05/100') if diff > 0 else codice_berp('84/10/090')])
print(len(tot), 'conti,', len(m['arrotondamenti']), 'arrotondamenti')
