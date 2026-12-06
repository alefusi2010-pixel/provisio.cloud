"""Genera lo script SQL Server che completa l'import Sysdat con registri IVA e fatture ricevute.

Uso: python script_iva.py modello.pkl <cartella sql/import>
Produce 11_iva_documenti_sysdat_<anno>.sql e i report fatture_ricevute_<anno>.csv, anomalie_iva_<anno>.csv.
"""
import csv, pickle, sys
from decimal import Decimal
sys.path.insert(0, __import__('os').path.dirname(__file__))
from modello import ORIGINE, codice_berp
from iva import analizza, pagamenti_fornitori, COD_ESENTE, Z
from script_contab import q, blocchi

REGISTRI = {'SYV00': ('Vendite Sysdat sez. 00', 'V', '/00'), 'SYV01': ('Vendite Sysdat sez. 01', 'V', '/01'),
            'SYV04': ('Vendite Sysdat sez. 04 (split payment PA)', 'V', '/04'), 'SYA00': ('Acquisti Sysdat sez. 00', 'A', '')}


def genera(m, cartella):
    anno, ditta = m['anno'], m['ditta']
    ris, anomalie = analizza(m)
    pagato, apertura = pagamenti_fornitori(m, ris)
    mov = {x['n']: x for x in m['movimenti']}
    registri_usati = sorted({r['registro'] for r in ris.values()})
    for r in registri_usati:
        if r not in REGISTRI: REGISTRI[r] = (f"{'Vendite' if r[2] == 'V' else 'Acquisti'} Sysdat sez. {r[3:]}", r[2], '/' + r[3:])
    n_iva = sum(len(r['righe_iva']) for r in ris.values())
    imposta_v = sum(v for r in ris.values() for c, t, i, v, ind in r['righe_iva'] if t == 'V')
    imposta_a = sum(v for r in ris.values() for c, t, i, v, ind in r['righe_iva'] if t == 'A')
    docs = {n: r for n, r in ris.items() if r['tipo'] == 'A'}
    n_riep = sum(len(r['doc']['riepilogo']) for r in docs.values())
    n_mov_sysdat = len(m['movimenti'])

    out = [f"""/* =====================================================================================
   BERP - Registri IVA e fatture ricevute ricostruiti dal giornale Sysdat
   Ditta Sysdat {ditta} · esercizio {anno} · da eseguire DOPO 10_import_sysdat_{anno}.sql
   {len(ris)} documenti IVA ({len(ris) - len(docs)} vendite, {len(docs)} acquisti) · {n_iva} righe di registro IVA
   IVA vendite {imposta_v:,.2f} · IVA acquisti {imposta_a:,.2f}

     sqlcmd -S <server> -d WooowEcomm -E -b -f 65001 -i 11_iva_documenti_sysdat_{anno}.sql

   Cosa fa:
   - registri IVA {', '.join(registri_usati)} con protocollo e data di competenza sulle registrazioni importate;
   - righe IVA (contab.MovimentiIVA) per codice IVA: aliquota dedotta dal rapporto IVA/imponibile;
     le quote senza IVA vanno sul codice {COD_ESENTE} (natura da verificare: il giornale non la indica);
   - fatture ricevute (contab.DocumentiPassivi, stato registrato) con riepilogo IVA e conto di costo;
   - stato di pagamento al {m['al']:%d/%m/%Y} dei documenti dei fornitori (contab.ImportStatoPagamenti),
     abbinando i pagamenti del periodo prima al saldo di apertura e poi alle fatture per data.
   Unica transazione con controlli; si può rieseguire (sostituisce la ricostruzione precedente).
   ===================================================================================== */
SET NOCOUNT ON;
GO
IF OBJECT_ID('tempdb..#reg') IS NOT NULL DROP TABLE #reg;
IF OBJECT_ID('tempdb..#iva') IS NOT NULL DROP TABLE #iva;
IF OBJECT_ID('tempdb..#doc') IS NOT NULL DROP TABLE #doc;
IF OBJECT_ID('tempdb..#riep') IS NOT NULL DROP TABLE #riep;
CREATE TABLE #reg (Ext NVARCHAR(100) NOT NULL PRIMARY KEY, Registro VARCHAR(10) NOT NULL, Protocollo INT NULL);
CREATE TABLE #iva (Ext NVARCHAR(100) NOT NULL, Codice VARCHAR(10) NOT NULL, Tipo CHAR(1) NOT NULL,
    Imponibile DECIMAL(18,2) NOT NULL, Imposta DECIMAL(18,2) NOT NULL, Indetraibile DECIMAL(18,2) NOT NULL);
CREATE TABLE #doc (Ext NVARCHAR(100) NOT NULL PRIMARY KEY, Fornitore NVARCHAR(100) NULL, Numero NVARCHAR(30) NULL, Data DATE NULL, TipoDocumento VARCHAR(4) NOT NULL,
    Imponibile DECIMAL(18,2) NOT NULL, Imposta DECIMAL(18,2) NOT NULL, Totale DECIMAL(18,2) NOT NULL, Note NVARCHAR(1000) NULL,
    Pagato DECIMAL(18,2) NOT NULL, DataPagamento DATE NULL);
CREATE TABLE #riep (Ext NVARCHAR(100) NOT NULL, Aliquota DECIMAL(5,2) NOT NULL, Imponibile DECIMAL(18,2) NOT NULL, Imposta DECIMAL(18,2) NOT NULL,
    Codice VARCHAR(10) NOT NULL, Conto VARCHAR(20) NULL);
GO"""]
    r_reg, r_iva, r_doc, r_riep = [], [], [], []
    report = []
    for n, r in sorted(ris.items()):
        x = mov[n]
        r_reg.append(f"({q(x['ext'])},{q(r['registro'])},{q(r['protocollo'])})")
        for cod, t, imp, iv, ind in r['righe_iva']:
            r_iva.append(f"({q(x['ext'])},{q(cod)},{q(t)},{imp:.2f},{iv:.2f},{ind:.2f})")
        if r['tipo'] == 'A':
            dd = r['doc']
            pag, dpag = pagato.get(n, (Z, None))
            residuo = dd['totale'] - pag if dd['totale'] > 0 else Z
            stato = 'nota di credito' if dd['totale'] <= 0 else 'pagata' if residuo <= 0 else 'pagata in parte' if pag > 0 else 'da pagare'
            nota = (f"Ricostruita dal giornale Sysdat (ditta {ditta}, protocollo {x['protocollo']}). "
                    + (f"Integrazione reverse charge IVA {dd['integrazione']:.2f}. " if dd['rc'] else '')
                    + (f"IVA indetraibile {dd['indetraibile']:.2f}. " if dd['indetraibile'] else '')
                    + f"Al {m['al']:%d/%m/%Y}: {stato}" + (f", residuo {residuo:.2f}" if residuo > 0 and pag > 0 else '') + '.')
            r_doc.append(f"({q(x['ext'])},{q(r['anag'])},{q(dd['numero'])},{q(dd['data'])},{q(dd['tipo_doc'])},{dd['imponibile']:.2f},{dd['imposta']:.2f},{dd['totale']:.2f},{q(nota[:1000])},{pag:.2f},{q(dpag)})")
            for al, imp, iv in dd['riepilogo']:
                cod = '22RC' if dd['rc'] else (str(int(al)) if al else COD_ESENTE)
                r_riep.append(f"({q(x['ext'])},{al:.2f},{imp:.2f},{iv:.2f},{q(cod)},{q(codice_berp(dd['conto_costo']) if dd['conto_costo'] else None)})")
            a = m['anagrafiche'].get(r['anag'], {})
            report.append([x['protocollo'], dd['data'].strftime('%d/%m/%Y'), dd['numero'] or '', a.get('ragione', ''), dd['tipo_doc'],
                           dd['imponibile'], dd['imposta'], dd['totale'], ', '.join(c for c, t, *_ in r['righe_iva'] if t == 'A'),
                           stato, pag, residuo, dpag.strftime('%d/%m/%Y') if dpag else ''])
    blocchi(out, 'INSERT #reg (Ext, Registro, Protocollo) VALUES', r_reg)
    blocchi(out, 'INSERT #iva (Ext, Codice, Tipo, Imponibile, Imposta, Indetraibile) VALUES', r_iva)
    blocchi(out, 'INSERT #doc (Ext, Fornitore, Numero, Data, TipoDocumento, Imponibile, Imposta, Totale, Note, Pagato, DataPagamento) VALUES', r_doc)
    blocchi(out, 'INSERT #riep (Ext, Aliquota, Imponibile, Imposta, Codice, Conto) VALUES', r_riep)

    reg_vals = ',\n        '.join(f"({q(k)},{q(v[0])},{q(v[1])},{q(v[2])})" for k, v in REGISTRI.items() if k in registri_usati)
    out.append(f"""SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF (SELECT COUNT(*) FROM #reg) <> {len(ris)} OR (SELECT COUNT(*) FROM #iva) <> {n_iva} OR (SELECT COUNT(*) FROM #doc) <> {len(docs)} OR (SELECT COUNT(*) FROM #riep) <> {n_riep}
        THROW 50030, 'Preparazione incompleta: uno dei blocchi precedenti non è stato eseguito. Nessuna modifica fatta.', 1;
    IF (SELECT COUNT(*) FROM contab.Movimenti WHERE Anno = {anno} AND Origine = '{ORIGINE}') <> {n_mov_sysdat}
        THROW 50031, 'Il giornale Sysdat {anno} non risulta importato in questa versione: eseguire prima 10_import_sysdat_{anno}.sql. Nessuna modifica fatta.', 1;

    -- codice IVA per le quote senza imposta (natura non indicata nel giornale)
    IF NOT EXISTS (SELECT 1 FROM contab.CodiciIVA WHERE Codice = '{COD_ESENTE}')
        INSERT contab.CodiciIVA (Codice, Descrizione, Aliquota, Natura, PercDetraibile, Tipo, EsigibilitaIVA, RiferimentoNormativo, InLIPE, Bollo)
        VALUES ('{COD_ESENTE}', N'Esente/non imponibile da giornale Sysdat - natura da verificare', 0, NULL, 0, 'ES', 'I', NULL, 1, 0);

    -- registri IVA Sysdat
    INSERT contab.RegistriIVA (Codice, Descrizione, Tipo, Sezionale)
    SELECT v.Codice, v.Descrizione, v.Tipo, v.Sezionale FROM (VALUES
        {reg_vals}
    ) v(Codice, Descrizione, Tipo, Sezionale)
    WHERE NOT EXISTS (SELECT 1 FROM contab.RegistriIVA r WHERE r.Codice = v.Codice);

    -- tabella di appoggio per lo stato di pagamento dei documenti importati
    IF OBJECT_ID('contab.ImportStatoPagamenti') IS NULL
        CREATE TABLE contab.ImportStatoPagamenti (
            MovimentoId BIGINT NOT NULL PRIMARY KEY REFERENCES contab.Movimenti(Id) ON DELETE CASCADE,
            Totale DECIMAL(18,2) NOT NULL, Pagato DECIMAL(18,2) NOT NULL, DataUltimoPagamento DATE NULL,
            Residuo AS (CASE WHEN Totale > Pagato THEN Totale - Pagato ELSE 0 END) PERSISTED,
            DataSituazione DATE NOT NULL);

    -- ricostruzione precedente
    DELETE iv FROM contab.MovimentiIVA iv JOIN contab.Movimenti m ON m.Id = iv.MovimentoId WHERE m.Anno = {anno} AND m.Origine = '{ORIGINE}';
    DELETE FROM contab.DocumentiPassivi WHERE HashFile LIKE '{ORIGINE}:{ditta}:{anno}:%';
    DELETE s FROM contab.ImportStatoPagamenti s JOIN contab.Movimenti m ON m.Id = s.MovimentoId WHERE m.Anno = {anno} AND m.Origine = '{ORIGINE}';

    -- registro, protocollo e competenza IVA sulle registrazioni
    UPDATE m SET m.RegistroIVAId = r.Id, m.Protocollo = x.Protocollo, m.DataCompetenzaIVA = m.DataRegistrazione
    FROM contab.Movimenti m JOIN #reg x ON m.Origine = '{ORIGINE}' AND m.ExtKey = x.Ext JOIN contab.RegistriIVA r ON r.Codice = x.Registro;

    INSERT contab.MovimentiIVA (MovimentoId, CodiceIVAId, TipoRegistro, Imponibile, Imposta, ImpostaIndetraibile)
    SELECT m.Id, c.Id, x.Tipo, x.Imponibile, x.Imposta, x.Indetraibile
    FROM #iva x JOIN contab.Movimenti m ON m.Origine = '{ORIGINE}' AND m.ExtKey = x.Ext JOIN contab.CodiciIVA c ON c.Codice = x.Codice;

    -- fatture ricevute
    INSERT contab.DocumentiPassivi (NomeFile, HashFile, FornitoreId, DenominazioneFornitore, TipoDocumento, Numero, Data, Divisa,
                                    Imponibile, Imposta, Totale, Stato, MovimentoId, DataRicezione, Note)
    SELECT CONCAT(N'Giornale Sysdat - prot. ', m.Protocollo, N' del ', CONVERT(CHAR(10), m.DataRegistrazione, 103)), d.Ext, a.Id, a.RagioneSociale,
           d.TipoDocumento, d.Numero, d.Data, 'EUR', d.Imponibile, d.Imposta, d.Totale, 'R', m.Id, m.DataRegistrazione, d.Note
    FROM #doc d JOIN contab.Movimenti m ON m.Origine = '{ORIGINE}' AND m.ExtKey = d.Ext
    LEFT JOIN contab.Anagrafiche a ON a.ExtKey = d.Fornitore;

    INSERT contab.DocumentiPassiviRiepilogo (DocumentoId, Aliquota, Natura, Imponibile, Imposta, EsigibilitaIVA, CodiceIVAId, ContoCostoId)
    SELECT dp.Id, r.Aliquota, NULL, r.Imponibile, r.Imposta, 'I', c.Id, pc.Id
    FROM #riep r JOIN contab.DocumentiPassivi dp ON dp.HashFile = r.Ext
    JOIN contab.CodiciIVA c ON c.Codice = r.Codice LEFT JOIN contab.PianoConti pc ON pc.Codice = r.Conto;

    INSERT contab.ImportStatoPagamenti (MovimentoId, Totale, Pagato, DataUltimoPagamento, DataSituazione)
    SELECT m.Id, d.Totale, d.Pagato, d.DataPagamento, '{m['al']:%Y-%m-%d}'
    FROM #doc d JOIN contab.Movimenti m ON m.Origine = '{ORIGINE}' AND m.ExtKey = d.Ext;

    -- ultimo protocollo per registro
    MERGE contab.ProtocolliIVA AS t
    USING (SELECT r.Id AS RegistroId, MAX(x.Protocollo) AS Ultimo FROM #reg x JOIN contab.RegistriIVA r ON r.Codice = x.Registro GROUP BY r.Id) AS s
    ON t.RegistroId = s.RegistroId AND t.Anno = {anno}
    WHEN MATCHED THEN UPDATE SET Ultimo = CASE WHEN s.Ultimo > t.Ultimo THEN s.Ultimo ELSE t.Ultimo END
    WHEN NOT MATCHED THEN INSERT (RegistroId, Anno, Ultimo) VALUES (s.RegistroId, {anno}, ISNULL(s.Ultimo, 0));

    -- controlli
    DECLARE @n INT, @v DECIMAL(18,2), @a DECIMAL(18,2), @d INT;
    SELECT @n = COUNT(*), @v = SUM(CASE WHEN iv.TipoRegistro = 'V' THEN iv.Imposta ELSE 0 END), @a = SUM(CASE WHEN iv.TipoRegistro = 'A' THEN iv.Imposta ELSE 0 END)
    FROM contab.MovimentiIVA iv JOIN contab.Movimenti m ON m.Id = iv.MovimentoId WHERE m.Anno = {anno} AND m.Origine = '{ORIGINE}';
    SELECT @d = COUNT(*) FROM contab.DocumentiPassivi WHERE HashFile LIKE '{ORIGINE}:{ditta}:{anno}:%';
    IF @n <> {n_iva} OR @v <> {imposta_v:.2f} OR @a <> {imposta_a:.2f} OR @d <> {len(docs)}
        THROW 50032, 'Controllo finale non superato (righe IVA o documenti): nessuna modifica fatta.', 1;

    COMMIT TRANSACTION;
    PRINT 'Registri IVA e fatture ricevute: {n_iva} righe IVA, {len(docs)} documenti fornitori.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
DROP TABLE #riep; DROP TABLE #doc; DROP TABLE #iva; DROP TABLE #reg;
GO
""")
    open(f'{cartella}/11_iva_documenti_sysdat_{anno}.sql', 'w', encoding='utf-8-sig').write('\n'.join(out))

    it = lambda v: f'{v:.2f}'.replace('.', ',') if isinstance(v, Decimal) else v
    with open(f'{cartella}/fatture_ricevute_{anno}.csv', 'w', newline='', encoding='utf-8-sig') as f:
        w = csv.writer(f, delimiter=';')
        w.writerow(['Protocollo', 'Data documento', 'Numero fornitore', 'Fornitore', 'Tipo', 'Imponibile', 'IVA', 'Totale', 'Codici IVA',
                    f"Stato al {m['al']:%d/%m/%Y}", 'Pagato', 'Residuo', 'Ultimo pagamento'])
        for r in report: w.writerow([it(v) for v in r])
    with open(f'{cartella}/anomalie_iva_{anno}.csv', 'w', newline='', encoding='utf-8-sig') as f:
        w = csv.writer(f, delimiter=';')
        w.writerow(['Registrazione BERP', 'Data', 'Tipo', 'Protocollo', 'Problema', 'Imponibile', 'IVA', 'Totale cliente/fornitore'])
        for n, t, prot, prob, imp, iv, tot in anomalie:
            w.writerow([n, mov[n]['data'].strftime('%d/%m/%Y'), t, prot, prob, it(imp), it(iv), it(tot)])
    pag = [r for r in report if r[9] == 'pagata']
    return {'documenti_iva': len(ris), 'righe_iva': n_iva, 'acquisti': len(docs), 'iva_v': imposta_v, 'iva_a': imposta_a,
            'pagate': len(pag), 'parziali': sum(1 for r in report if r[9] == 'pagata in parte'), 'da_pagare': sum(1 for r in report if r[9] == 'da pagare'),
            'note_credito': sum(1 for r in report if r[9] == 'nota di credito'), 'residuo': sum(r[11] for r in report), 'anomalie': len(anomalie),
            'apertura_residua': sum(v[0] for v in apertura.values())}


if __name__ == '__main__':
    print(genera(pickle.load(open(sys.argv[1], 'rb')), sys.argv[2]))
