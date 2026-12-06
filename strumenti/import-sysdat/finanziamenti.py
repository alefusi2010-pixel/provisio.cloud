"""Finanziamenti dal giornale Sysdat 2025 -> 14_finanziamenti_2025.sql (dati reali) e JSON dell'anteprima.

Uso: python finanziamenti.py modello.pkl <cartella sql/import> [<uscita json anteprima>]

- un finanziamento per ogni conto di debito verso banche del mastro 34/05 (esclusi gli anticipi su fatture,
  che sono un fido autoliquidante) e per il finanziamento soci 36/05/506;
- stock al 1/1/2025 = saldo di apertura del conto (debito positivo);
- variazioni = registrazioni Sysdat del periodo importato sul conto (rate: capitale in dare, interessi e oneri sulle altre
  righe, banca in avere). Restano collegate alla registrazione Sysdat (origine SYSDAT): non generano scritture nuove.
"""
import re
import collections
import json
import os
import pickle
import sys
from decimal import Decimal

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import modello as M  # noqa: E402
from script_contab import q, blocchi  # noqa: E402

ESCLUSI = {'34/05/115'}             # anticipi su fatture: fido autoliquidante, non uno stock di finanziamento
EXTRA: set = set()                 # finanziamento soci 36/05/506 escluso per ora (indicazione dell'amministrazione)
ANNO = 2025
Z = Decimal(0)
# Stock dell'anno dopo indicato dall'amministrazione come totale: variabile d'ambiente SYSDAT_STOCK_TOTALE (per il 2026 era "circa 4.300.000",
# il dato aziendale non sta nel codice). Si ripartisce sui finanziamenti in proporzione al debito residuo stimato a fine anno (stock iniziale
# meno i rimborsi del periodo importato portati a 12 mesi). È una STIMA, segnata come tale; lo script 15 (piano delle rate) la sostituisce.
# Senza la variabile la stima è il residuo stimato per finanziamento.
STOCK_2026_TOTALE = Decimal(os.environ['SYSDAT_STOCK_TOTALE']) if os.environ.get('SYSDAT_STOCK_TOTALE') else None
NOTA_STIMA = ("Stima: totale indicato dall'amministrazione, ripartito in proporzione al residuo stimato a fine anno; da sostituire con i valori delle banche"
              if STOCK_2026_TOTALE else "Stima: residuo stimato a fine anno dai rimborsi del periodo importato; da sostituire con i valori delle banche")


RE_EROGAZIONE = re.compile(r'\bEROG|\bER\. ?MUTUO', re.I)


def stima_2026(finanz, variazioni, mesi):
    rimb = collections.Counter()
    for v in variazioni: rimb[v['conto']] += v['capitale'] if v['tipo'] == 'RATA' else -v['capitale']   # erogazioni e rettifiche (+) aumentano il debito
    proiez = {f['conto']: max(f['stock'] - Decimal(rimb[f['conto']]) * 12 / mesi, Z) for f in finanz}
    if STOCK_2026_TOTALE is None:
        return {c: p.quantize(Decimal('0.01')) for c, p in proiez.items()}
    tot = sum(proiez.values())
    st = {c: (p * STOCK_2026_TOTALE / tot).quantize(Decimal('0.01')) for c, p in proiez.items()}
    mag = max(st, key=st.get); st[mag] += STOCK_2026_TOTALE - sum(st.values())      # arrotondamento sul maggiore
    return st


def berp(c):
    return 'S' + c.replace('/', '.')


def tipo(c, d):
    if c.startswith('36/'): return 'SOCI'
    return 'MUTUO' if 'MUTUO' in d.upper() else 'FINANZIAMENTO'


def estrai(m):
    info = {c: M.info_conto(c, d) for c, d in m['conti'].items()}
    cassa = {c for c, i in info.items() if (i['cee'] or '').startswith('SPA.C.IV') or i['tipo'] in ('B', 'K')}
    fin = sorted(c for c in m['conti'] if (c.startswith('34/05/') and c not in ESCLUSI) or c in EXTRA)
    apertura = collections.Counter()
    variazioni = []
    uso_banca = collections.defaultdict(collections.Counter)
    uso_int = collections.Counter(); uso_spese = collections.Counter()
    for x in m['movimenti']:
        righe_fin = [r for r in x['righe'] if r[0] in fin]
        if not righe_fin:
            continue
        if M.TIPO_CAUSALE.get(int(x['causale'])) == 'CH':
            continue                                                   # chiusura conti al 31/12: non è una rata
        if M.TIPO_CAUSALE.get(int(x['causale'])) == 'AP':
            for r in righe_fin: apertura[r[0]] += r[3] - r[2]          # debito = avere - dare
            continue
        altre = [r for r in x['righe'] if r[0] not in fin]
        banca = [r for r in altre if r[0] in cassa]
        interessi = [r for r in altre if r[0].startswith('88/')]
        spese = [r for r in altre if r[0] not in cassa and not r[0].startswith('88/')]
        # giroconto di rettifica, salvo le erogazioni registrate come movimento generale ("erogazione", "erog. mutuo", "er. mutuo")
        giroconto = M.TIPO_CAUSALE.get(int(x['causale'])) == 'GI' and not RE_EROGAZIONE.search(x['descrizione'] or '')
        for i, r in enumerate(righe_fin):
            cap = r[2] - r[3]                                          # dare = rimborso
            if giroconto:                                              # scritture di rettifica/allineamento: variazione del debito, senza interessi né spese
                variazioni.append({'conto': r[0], 'data': x['data'].isoformat(), 'tipo': 'RETTIFICA', 'capitale': -cap, 'interessi': Z, 'spese': Z,
                                   'banca': None, 'descrizione': (x['descrizione'] or '').strip()[:200], 'n': x['n'],
                                   'ext': f"{M.ORIGINE}:{m['ditta']}:{m['anno']}:{x['n']}"})
                continue
            t = 'RATA' if cap >= 0 else 'EROGAZIONE'
            cb = banca[0][0] if banca else None
            if cb: uso_banca[r[0]][cb] += 1
            vi = sum(z[2] - z[3] for z in interessi) if i == 0 else Z
            vs = sum(z[2] - z[3] for z in spese) if i == 0 else Z
            for z in interessi: uso_int[z[0]] += 1
            for z in spese: uso_spese[z[0]] += 1
            variazioni.append({'conto': r[0], 'data': x['data'].isoformat(), 'tipo': t, 'capitale': abs(cap), 'interessi': vi, 'spese': vs,
                               'banca': cb, 'descrizione': (x['descrizione'] or '').strip()[:200], 'n': x['n'],
                               'ext': f"{M.ORIGINE}:{m['ditta']}:{m['anno']}:{x['n']}"})
    cint = uso_int.most_common(1)[0][0] if uso_int else None
    csp = uso_spese.most_common(1)[0][0] if uso_spese else None
    finanz = []
    for c in fin:  # noqa
        d = m['conti'][c]
        finanz.append({'conto': c, 'codice': berp(c), 'descrizione': d.strip(), 'tipo': tipo(c, d), 'stock': apertura[c],
                       'banca': uso_banca[c].most_common(1)[0][0] if uso_banca[c] else None, 'interessi': cint, 'spese': csp})
    return finanz, variazioni


def sql(finanz, variazioni, cartella, m):
    mesi = m['al'].month - m['dal'].month + 1
    nome = os.path.join(cartella, f'14_finanziamenti_{ANNO}.sql')
    rid = sum(v['capitale'] for v in variazioni if v['tipo'] == 'RATA')
    out = [f"""/* =====================================================================================================
   BERP - Finanziamenti dal giornale Sysdat {ANNO}: {len(finanz)} finanziamenti, stock al 01/01/{ANNO} € {sum(f['stock'] for f in finanz):,.2f},
   {len(variazioni)} variazioni dal {m['dal']:%d/%m/%Y} al {m['al']:%d/%m/%Y} (rimborsi di capitale € {rid:,.2f}).

     sqlcmd -S <server> -d WooowEcomm -E -b -f 65001 -i 14_finanziamenti_{ANNO}.sql

   Da eseguire dopo 04_finanziamenti.sql e 10_import_sysdat_{ANNO}.sql (servono le tabelle e i conti Sysdat).
   - un finanziamento per ogni conto di debito Sysdat 34/05 (esclusi gli anticipi su fatture) e per il finanziamento soci 36/05/506;
   - stock al 01/01/{ANNO} = saldo di apertura del conto;
   - le rate del periodo sono collegate alle registrazioni Sysdat già importate: nessuna scrittura nuova.
   - stock al 01/01/{ANNO + 1}: STIMA dal totale indicato (€ {STOCK_2026_TOTALE or 0:,.2f}), ripartita in proporzione al residuo stimato
     a fine {ANNO}; inserita solo dove lo stock {ANNO + 1} non è già stato indicato, con nota "Stima": sostituitela dalla pagina.
   Si può rieseguire: aggiorna i finanziamenti importati e sostituisce stock {ANNO} e variazioni di origine SYSDAT.
   ===================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO
IF OBJECT_ID('tempdb..#fin') IS NOT NULL DROP TABLE #fin;
IF OBJECT_ID('tempdb..#var') IS NOT NULL DROP TABLE #var;
CREATE TABLE #fin (Codice VARCHAR(30) NOT NULL PRIMARY KEY, Descrizione NVARCHAR(150) NOT NULL, Tipo VARCHAR(13) NOT NULL, ContoDebito VARCHAR(20) NOT NULL,
    ContoBanca VARCHAR(20) NULL, ContoInteressi VARCHAR(20) NULL, ContoSpese VARCHAR(20) NULL, Stock DECIMAL(18,2) NOT NULL, Stima2026 DECIMAL(18,2) NOT NULL);
CREATE TABLE #var (Codice VARCHAR(30) NOT NULL, Data DATE NOT NULL, Tipo VARCHAR(12) NOT NULL, Capitale DECIMAL(18,2) NOT NULL, Interessi DECIMAL(18,2) NOT NULL,
    Spese DECIMAL(18,2) NOT NULL, ContoBanca VARCHAR(20) NULL, Descrizione NVARCHAR(200) NULL, MovExt NVARCHAR(100) NOT NULL);
GO
"""]
    stima = stima_2026(finanz, variazioni, mesi)
    blocchi(out, 'INSERT #fin (Codice, Descrizione, Tipo, ContoDebito, ContoBanca, ContoInteressi, ContoSpese, Stock, Stima2026) VALUES',
            [f"({q(f['codice'])},{q(f['descrizione'])},{q(f['tipo'])},{q(berp(f['conto']))},{q(berp(f['banca']) if f['banca'] else None)},"
             f"{q(berp(f['interessi']) if f['interessi'] else None)},{q(berp(f['spese']) if f['spese'] else None)},{q(f['stock'])},{q(stima[f['conto']])})" for f in finanz])
    blocchi(out, 'INSERT #var (Codice, Data, Tipo, Capitale, Interessi, Spese, ContoBanca, Descrizione, MovExt) VALUES',
            [f"({q(berp(v['conto']))},{q(v['data'])},{q(v['tipo'])},{q(v['capitale'])},{q(max(v['interessi'], Z))},{q(max(v['spese'], Z))},"
             f"{q(berp(v['banca']) if v['banca'] else None)},{q(v['descrizione'] or None)},{q(v['ext'])})" for v in variazioni])
    out.append(f"""
BEGIN TRY
    BEGIN TRANSACTION;
    IF OBJECT_ID('contab.Finanziamenti') IS NULL THROW 50201, 'Eseguite prima 04_finanziamenti.sql.', 1;
    IF EXISTS (SELECT 1 FROM #fin f WHERE NOT EXISTS (SELECT 1 FROM contab.PianoConti p WHERE p.Codice = f.ContoDebito))
        THROW 50202, 'Mancano i conti Sysdat: eseguite prima 10_import_sysdat_{ANNO}.sql.', 1;
    IF (SELECT COUNT(*) FROM #fin) <> {len(finanz)} OR (SELECT COUNT(*) FROM #var) <> {len(variazioni)}
        THROW 50203, 'Dati di appoggio incompleti.', 1;

    -- finanziamenti (aggiorna quelli già importati, chiave ExtKey)
    MERGE contab.Finanziamenti AS t
    USING (SELECT f.*, 'SYSDAT:FIN:' + f.Codice AS ExtKey, d.Id AS ContoDebitoId, b.Id AS ContoBancaId, i.Id AS ContoInteressiId, s.Id AS ContoSpeseId
           FROM #fin f JOIN contab.PianoConti d ON d.Codice = f.ContoDebito
           LEFT JOIN contab.PianoConti b ON b.Codice = f.ContoBanca LEFT JOIN contab.PianoConti i ON i.Codice = f.ContoInteressi
           LEFT JOIN contab.PianoConti s ON s.Codice = f.ContoSpese) AS x
    ON t.ExtKey = x.ExtKey OR t.ContoDebitoId = x.ContoDebitoId
    WHEN MATCHED THEN UPDATE SET Descrizione = x.Descrizione, ContoBancaId = ISNULL(t.ContoBancaId, x.ContoBancaId),
         ContoInteressiId = ISNULL(t.ContoInteressiId, x.ContoInteressiId), ContoSpeseId = ISNULL(t.ContoSpeseId, x.ContoSpeseId), ExtKey = x.ExtKey
    WHEN NOT MATCHED THEN INSERT (Codice, Descrizione, Tipo, ContoDebitoId, ContoBancaId, ContoInteressiId, ContoSpeseId, ExtKey, Note)
         VALUES (x.Codice, x.Descrizione, x.Tipo, x.ContoDebitoId, x.ContoBancaId, x.ContoInteressiId, x.ContoSpeseId, x.ExtKey, N'Importato dal giornale Sysdat {ANNO}');

    -- stock al 1° gennaio {ANNO}
    DELETE s FROM contab.FinanziamentiStock s JOIN contab.Finanziamenti f ON f.Id = s.FinanziamentoId WHERE s.Anno = {ANNO} AND f.ExtKey LIKE 'SYSDAT:FIN:%';
    INSERT contab.FinanziamentiStock (FinanziamentoId, Anno, DebitoIniziale, Note, Utente)
    SELECT f.Id, {ANNO}, x.Stock, N'Saldo di apertura del giornale Sysdat', 'import Sysdat' FROM #fin x JOIN contab.Finanziamenti f ON f.ExtKey = 'SYSDAT:FIN:' + x.Codice;

    -- stock al 1° gennaio {ANNO + 1}: stima, solo dove non è ancora stato indicato (o è ancora questa stima; la stima per finanziamento di 15_piano non viene toccata)
    DELETE s FROM contab.FinanziamentiStock s JOIN contab.Finanziamenti f ON f.Id = s.FinanziamentoId
    WHERE s.Anno = {ANNO + 1} AND f.ExtKey LIKE 'SYSDAT:FIN:%' AND s.Note LIKE N'Stima: totale indicato%';
    INSERT contab.FinanziamentiStock (FinanziamentoId, Anno, DebitoIniziale, Note, Utente)
    SELECT f.Id, {ANNO + 1}, x.Stima2026, {q(NOTA_STIMA)}, 'stima' FROM #fin x JOIN contab.Finanziamenti f ON f.ExtKey = 'SYSDAT:FIN:' + x.Codice
    WHERE NOT EXISTS (SELECT 1 FROM contab.FinanziamentiStock s WHERE s.FinanziamentoId = f.Id AND s.Anno = {ANNO + 1});

    -- variazioni del periodo collegate alle registrazioni Sysdat
    DELETE v FROM contab.FinanziamentiVariazioni v JOIN contab.Finanziamenti f ON f.Id = v.FinanziamentoId
    WHERE v.Origine = 'SYSDAT' AND YEAR(v.Data) = {ANNO} AND f.ExtKey LIKE 'SYSDAT:FIN:%';
    INSERT contab.FinanziamentiVariazioni (FinanziamentoId, Data, Tipo, QuotaCapitale, QuotaInteressi, Spese, ContoBancaId, Descrizione, MovimentoId, MovimentoExtKey, Origine, Utente)
    SELECT f.Id, x.Data, x.Tipo, x.Capitale, x.Interessi, x.Spese, b.Id, x.Descrizione, m.Id, x.MovExt, 'SYSDAT', 'import Sysdat'
    FROM #var x JOIN contab.Finanziamenti f ON f.ExtKey = 'SYSDAT:FIN:' + x.Codice
    LEFT JOIN contab.PianoConti b ON b.Codice = x.ContoBanca
    LEFT JOIN contab.Movimenti m ON m.Origine = 'SYSDAT' AND m.ExtKey = x.MovExt;
    IF @@ROWCOUNT <> {len(variazioni)} THROW 50204, 'Numero di variazioni inserite diverso da quello atteso.', 1;
    IF EXISTS (SELECT 1 FROM contab.FinanziamentiVariazioni WHERE Origine = 'SYSDAT' AND YEAR(Data) = {ANNO} AND MovimentoId IS NULL)
        THROW 50205, 'Alcune rate non trovano la registrazione Sysdat: eseguite prima 10_import_sysdat_{ANNO}.sql.', 1;

    COMMIT TRANSACTION;
    PRINT 'Finanziamenti {ANNO} importati: {len(finanz)} finanziamenti, {len(variazioni)} variazioni.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH
GO
""")
    open(nome, 'w', encoding='utf-8').write('\n'.join(out))
    return nome


def demo(finanz, variazioni, uscita, m):
    from fatture_emesse import gruppi_demo
    stima = stima_2026(finanz, variazioni, m['al'].month - m['dal'].month + 1)
    idmov = gruppi_demo(m)                                   # stessa numerazione delle registrazioni dell'anteprima
    for v in variazioni: v['mov'] = idmov.get(v['n'])
    d = {'finanziamenti': [{'codice': f['codice'], 'descrizione': f['descrizione'], 'tipo': f['tipo'], 'conto': berp(f['conto']),
                            'banca': berp(f['banca']) if f['banca'] else None, 'interessi': berp(f['interessi']) if f['interessi'] else None,
                            'spese': berp(f['spese']) if f['spese'] else None, 'stock2025': float(f['stock']), 'stima2026': float(stima[f['conto']])} for f in finanz], 'notaStima': NOTA_STIMA,
         'variazioni': [{'conto': berp(v['conto']), 'data': v['data'], 'tipo': v['tipo'], 'capitale': float(v['capitale']), 'interessi': float(max(v['interessi'], Z)),
                         'spese': float(max(v['spese'], Z)), 'banca': berp(v['banca']) if v['banca'] else None, 'descrizione': v['descrizione'], 'n': v['n'], 'mov': v['mov']} for v in variazioni]}
    json.dump(d, open(uscita, 'w', encoding='utf-8'), ensure_ascii=False, separators=(',', ':'))


if __name__ == '__main__':
    m = pickle.load(open(sys.argv[1], 'rb'))
    finanz, variazioni = estrai(m)
    print(sql(finanz, variazioni, sys.argv[2], m))
    if len(sys.argv) > 3: demo(finanz, variazioni, sys.argv[3], m)
    print(len(finanz), 'finanziamenti, stock', sum(f['stock'] for f in finanz), '|', len(variazioni), 'variazioni',
          collections.Counter(v['tipo'] for v in variazioni), 'capitale', sum(v['capitale'] for v in variazioni),
          'interessi', sum(v['interessi'] for v in variazioni), 'spese', sum(v['spese'] for v in variazioni),
          'neg', [(v['conto'], v['interessi'], v['spese']) for v in variazioni if v['interessi'] < 0 or v['spese'] < 0][:5])
    for f in finanz: print(' ', f['codice'], f['tipo'], f['stock'], f['banca'], f['descrizione'])
