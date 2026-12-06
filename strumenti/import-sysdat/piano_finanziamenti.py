"""Piano delle rate dei finanziamenti 2026-2030 (prospetto delle banche) -> 15_piano_finanziamenti_2026.sql e JSON dell'anteprima.

Uso: python piano_finanziamenti.py modello.pkl <piano_rate.txt> <cartella sql/import> [<uscita json anteprima>]

Il prospetto ha una colonna per finanziamento ("Fin.1" ... "Fin.19") con l'importo totale della rata per mese, senza nomi.
- Abbinamento ai conti Sysdat (ABBINAMENTI): per importo e frequenza della rata, durata residua e debito 2025.
  I piani senza un conto abbinato restano "non collegati" e si collegano dalla pagina.
- Stock al 1/1/2026 per finanziamento (STIMA, segnata come tale): debito residuo a fine periodo importato (dal giornale:
  apertura - quote capitale + erogazioni), ammortizzato fino a dicembre con l'ultima rata e il suo tasso (interessi dell'ultima
  rata / debito prima della rata). Per i piani che finiscono entro il 2030 la stima coincide entro l'1-2% con il valore attuale
  delle rate del prospetto. I finanziamenti Sysdat assenti dal prospetto sono
  considerati estinti (stock 0, da verificare).
"""
import collections
import json
import os
import pickle
import sys
from decimal import Decimal

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import finanziamenti as F  # noqa: E402
from script_contab import q, blocchi  # noqa: E402

ANNO = 2026
MESI = {'gen': 1, 'feb': 2, 'mar': 3, 'apr': 4, 'mag': 5, 'giu': 6, 'lug': 7, 'ago': 8, 'set': 9, 'ott': 10, 'nov': 11, 'dic': 12}
# colonna del prospetto -> (conto Sysdat, grado di certezza dell'abbinamento)
ABBINAMENTI = {
    1: ('34/05/581', 'certo'), 2: ('34/05/558', 'certo'), 3: ('34/05/574', 'certo'), 4: ('34/05/573', 'certo'), 5: ('34/05/578', 'certo'),
    6: ('34/05/543', 'certo'), 7: ('34/05/530', 'certo'), 8: ('34/05/547', 'certo'), 9: ('34/05/569', 'certo'), 10: ('34/05/571', 'certo'),
    11: ('34/05/582', 'certo'), 12: ('34/05/585', 'certo'), 13: ('34/05/575', 'certo'), 14: ('34/05/554', 'certo'), 15: ('34/05/537', 'probabile'),
    17: ('34/05/532', 'certo'), 18: ('34/05/562', 'certo'), 19: ('34/05/570', 'certo'),
}
PERIODO_MESI = {'34/05/562': 3, '34/05/570': 3, '34/05/543': 6}   # rate trimestrali e semestrali (dal giornale 2025)
NOTA_STIMA = "Stima: debito residuo dal giornale 2025 ammortizzato fino a dicembre con l'ultima rata (coerente con il piano rate 2026); da sostituire con i valori delle banche"
NOTA_ESTINTO = 'Stima: non presente nel piano rate 2026, considerato estinto; da verificare'
NOTA_SALDO = 'Saldo contabile al 31/12/2025 del conto di debito (giornale Sysdat)'   # giornale dell'anno intero: non è più una stima


def leggi_piano(percorso):
    righe = [l.rstrip('\n').split('\t') for l in open(percorso, encoding='utf-8') if l.strip()]
    piano = collections.defaultdict(dict)
    for r in righe[1:]:
        m, a = r[0].split()
        mese = f'{a}-{MESI[m]:02d}-01'
        for j in range(19):
            s = r[2 + j].replace('€', '').strip() if 2 + j < len(r) else ''
            if s and s != '-':
                piano[j + 1][mese] = Decimal(s.replace('.', '').replace(',', '.'))
    return piano


def stima_stock(m):
    fin, var = F.estrai(m)
    by = collections.defaultdict(list)
    for v in var: by[v['conto']].append(v)
    mesi_restanti = 12 - m['al'].month
    stock = {}
    for f in fin:
        c = f['conto']; vs = sorted(by[c], key=lambda v: v['data'])
        d = f['stock'] + sum(v['capitale'] if v['tipo'] in ('EROGAZIONE', 'RETTIFICA') else -v['capitale'] for v in vs)   # residuo a fine periodo
        if vs and d > 0:
            u = [v for v in vs if v['tipo'] == 'RATA'][-1] if any(v['tipo'] == 'RATA' for v in vs) else vs[-1]
            rata = u['capitale'] + u['interessi']
            # tasso dall'ultima rata con gli interessi registrati a parte (alcune rate sono registrate tutte a capitale)
            debito, i = d, Decimal(0)
            for v in reversed(vs):
                debito += v['capitale'] if v['tipo'] == 'RATA' else -v['capitale']
                if v['tipo'] == 'RETTIFICA': continue
                if v['tipo'] == 'RATA' and v['interessi'] > 0: i = v['interessi'] / debito; break
            for _ in range(mesi_restanti // PERIODO_MESI.get(c, 1)): d = d * (1 + i) - rata
        stock[c] = max(d, Decimal(0)).quantize(Decimal('0.01'))   # senza rate nel periodo: debito invariato
    return fin, stock


def genera(m, piano, cartella):
    fin, stock = stima_stock(m)
    abbinati = {c for c, _ in ABBINAMENTI.values()}
    if m['al'].month == 12:      # anno intero: lo stock al 1/1 è il saldo contabile al 31/12, per tutti i finanziamenti
        stock26 = {f['conto']: (stock[f['conto']], NOTA_SALDO) for f in fin}
    else:
        stock26 = {f['conto']: (stock[f['conto']], NOTA_STIMA) if f['conto'] in abbinati else (Decimal(0), NOTA_ESTINTO) for f in fin}
    righe = [(j, mese, imp) for j in sorted(piano) for mese, imp in sorted(piano[j].items())]
    nome = os.path.join(cartella, f'15_piano_finanziamenti_{ANNO}.sql')
    tot_abb = sum(v for c, (v, n) in stock26.items())
    out = [f"""/* =====================================================================================================
   BERP - Piano delle rate dei finanziamenti {ANNO}-2030 (prospetto delle banche) e stock al 01/01/{ANNO}
   {len(piano)} piani, {len(righe)} rate, totale rate € {sum(r[2] for r in righe):,.2f} (di cui {ANNO} € {sum(r[2] for r in righe if r[1].startswith(str(ANNO))):,.2f}).

     sqlcmd -S <server> -d WooowEcomm -E -b -f 65001 -i 15_piano_finanziamenti_{ANNO}.sql

   Da eseguire dopo 04_finanziamenti.sql e 14_finanziamenti_2025.sql.
   - piani collegati ai finanziamenti Sysdat per importo, frequenza e durata delle rate ({sum(1 for _, g in ABBINAMENTI.values() if g == 'certo')} certi,
     {sum(1 for _, g in ABBINAMENTI.values() if g != 'certo')} probabili); {len(piano) - len(ABBINAMENTI)} piani restano da collegare dalla pagina (Tesoreria > Finanziamenti > Piano rate);
   - stock al 01/01/{ANNO} per finanziamento (€ {tot_abb:,.2f}): {'saldo contabile al 31/12 dei conti di debito (giornale Sysdat dell anno intero)' if m['al'].month == 12 else 'STIMATO; i finanziamenti assenti dal prospetto risultano estinti (stock 0, da verificare)'};
     sostituisce solo le stime e i saldi contabili caricati in precedenza, mai i valori inseriti a mano.
   Si può rieseguire.
   ===================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO
IF OBJECT_ID('tempdb..#piano') IS NOT NULL DROP TABLE #piano;
IF OBJECT_ID('tempdb..#abb') IS NOT NULL DROP TABLE #abb;
IF OBJECT_ID('tempdb..#stock') IS NOT NULL DROP TABLE #stock;
CREATE TABLE #piano (Riferimento VARCHAR(20) NOT NULL, Mese DATE NOT NULL, Importo DECIMAL(18,2) NOT NULL, PRIMARY KEY (Riferimento, Mese));
CREATE TABLE #abb (Riferimento VARCHAR(20) NOT NULL PRIMARY KEY, Codice VARCHAR(30) NOT NULL, Grado VARCHAR(12) NOT NULL);
CREATE TABLE #stock (Codice VARCHAR(30) NOT NULL PRIMARY KEY, Stock DECIMAL(18,2) NOT NULL, Nota NVARCHAR(300) NOT NULL);
GO
"""]
    blocchi(out, 'INSERT #piano (Riferimento, Mese, Importo) VALUES', [f"('Fin.{j}',{q(mese)},{q(imp)})" for j, mese, imp in righe])
    blocchi(out, 'INSERT #abb (Riferimento, Codice, Grado) VALUES', [f"('Fin.{j}',{q(F.berp(c))},{q(g)})" for j, (c, g) in sorted(ABBINAMENTI.items())])
    blocchi(out, 'INSERT #stock (Codice, Stock, Nota) VALUES', [f"({q(F.berp(c))},{q(v)},{q(n)})" for c, (v, n) in sorted(stock26.items())])
    out.append(f"""
BEGIN TRY
    BEGIN TRANSACTION;
    IF OBJECT_ID('contab.FinanziamentiPiano') IS NULL THROW 50301, 'Eseguite prima la versione aggiornata di 04_finanziamenti.sql.', 1;
    IF NOT EXISTS (SELECT 1 FROM contab.Finanziamenti WHERE ExtKey LIKE 'SYSDAT:FIN:%') THROW 50302, 'Eseguite prima 14_finanziamenti_2025.sql.', 1;
    DECLARE @n INT = (SELECT COUNT(*) FROM #piano);
    IF @n <> {len(righe)} THROW 50303, 'Dati di appoggio incompleti.', 1;

    -- piano: sostituito per intero; il collegamento già impostato a mano dalla pagina viene mantenuto
    DECLARE @collegati TABLE (Riferimento VARCHAR(20) PRIMARY KEY, FinanziamentoId INT NULL);
    INSERT @collegati SELECT Riferimento, MAX(FinanziamentoId) FROM contab.FinanziamentiPiano GROUP BY Riferimento;
    DELETE FROM contab.FinanziamentiPiano WHERE Riferimento IN (SELECT Riferimento FROM #piano);
    INSERT contab.FinanziamentiPiano (Riferimento, FinanziamentoId, Mese, ImportoRata, Fonte)
    SELECT p.Riferimento, COALESCE(c.FinanziamentoId, f.Id), p.Mese, p.Importo,
           N'Prospetto rate {ANNO}-2030' + CASE WHEN a.Grado = 'probabile' AND c.FinanziamentoId IS NULL THEN N' (abbinamento probabile)' ELSE N'' END
    FROM #piano p
    LEFT JOIN @collegati c ON c.Riferimento = p.Riferimento
    LEFT JOIN #abb a ON a.Riferimento = p.Riferimento
    LEFT JOIN contab.Finanziamenti f ON f.ExtKey = 'SYSDAT:FIN:' + a.Codice;
    IF @@ROWCOUNT <> {len(righe)} THROW 50304, 'Numero di rate inserite diverso da quello atteso.', 1;

    -- stock al 1° gennaio {ANNO}: sostituisce solo le stime (note "Stima:"), mai i valori inseriti a mano
    DELETE s FROM contab.FinanziamentiStock s JOIN contab.Finanziamenti f ON f.Id = s.FinanziamentoId
    WHERE s.Anno = {ANNO} AND f.ExtKey LIKE 'SYSDAT:FIN:%' AND (s.Note LIKE N'Stima:%' OR s.Note = {q(NOTA_SALDO)});
    INSERT contab.FinanziamentiStock (FinanziamentoId, Anno, DebitoIniziale, Note, Utente)
    SELECT f.Id, {ANNO}, x.Stock, x.Nota, 'stima' FROM #stock x JOIN contab.Finanziamenti f ON f.ExtKey = 'SYSDAT:FIN:' + x.Codice
    WHERE NOT EXISTS (SELECT 1 FROM contab.FinanziamentiStock s WHERE s.FinanziamentoId = f.Id AND s.Anno = {ANNO});

    COMMIT TRANSACTION;
    PRINT 'Piano rate e stock {ANNO} caricati.';
    SELECT Riferimento, COUNT(*) AS Rate, SUM(ImportoRata) AS Totale, MAX(FinanziamentoId) AS FinanziamentoId FROM contab.FinanziamentiPiano GROUP BY Riferimento ORDER BY LEN(Riferimento), Riferimento;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH
GO
""")
    open(nome, 'w', encoding='utf-8').write('\n'.join(out))
    return nome, stock26, righe


if __name__ == '__main__':
    m = pickle.load(open(sys.argv[1], 'rb'))
    piano = leggi_piano(sys.argv[2])
    nome, stock26, righe = genera(m, piano, sys.argv[3])
    print(nome, len(righe), 'rate; stock 2026', sum(v for v, _ in stock26.values()))
    if len(sys.argv) > 4:
        json.dump({'piano': [{'rif': f'Fin.{j}', 'mese': mese, 'importo': float(imp)} for j, mese, imp in righe],
                   'abbinamenti': {f'Fin.{j}': {'conto': F.berp(c), 'grado': g} for j, (c, g) in ABBINAMENTI.items()},
                   'stock2026': {F.berp(c): {'stock': float(v), 'nota': n} for c, (v, n) in stock26.items()}},
                  open(sys.argv[4], 'w', encoding='utf-8'), ensure_ascii=False, separators=(',', ':'))
