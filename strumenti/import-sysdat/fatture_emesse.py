"""Fatture emesse 2025 (XML FatturaPA) -> script SQL Server per BERP, report CSV e JSON dell'anteprima.

Uso: python fatture_emesse.py modello.pkl emesse.pkl <cartella sql/import> <uscita json anteprima>

- abbina ogni fattura alla registrazione Sysdat del giornale (sezionale, numero, data): "S n" = sezionale 01;
- produce 13_fatture_emesse_2025_T1..T4.sql (uno per trimestre di invio, ciascuno rieseguibile da solo):
  tabella contab.ImportFattureEmesse (una riga per XML), contab.FattureAttive e contab.FattureAttiveRighe,
  anagrafiche clienti (riusa quelle Sysdat abbinate, poi partita IVA / codice fiscale, altrimenti nuove);
- report fatture_emesse_2025.csv, sysdat_vendite_senza_xml_2025.csv, anomalie_fatture_emesse_2025.csv.
"""
import collections
import csv
import json
import os
import pickle
import re
import sys
from decimal import Decimal

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from modello import ORIGINE as ORIG_SYSDAT  # noqa: E402
from iva import analizza  # noqa: E402
from script_contab import q, blocchi  # noqa: E402
from ricavi_categorie import conti_righe  # noqa: E402

ORIGINE = 'FEXML'
ANNO = 2025
REGISTRI = {'00': ('SYV00', 'Vendite Sysdat sez. 00'), '01': ('SYV01', 'Vendite Sysdat sez. 01')}
TRIMESTRI = {1: ('01', '02', '03'), 2: ('04', '05', '06'), 3: ('07', '08', '09'), 4: ('10', '11', '12')}
NATURE = {'N1': 'Escluse ex art. 15', 'N3.5': 'Non imponibili - a seguito di dichiarazioni d\'intento', 'N4': 'Esenti',
          'N6.2': 'Inversione contabile - cessione di oro e argento'}
Z = Decimal(0)
STATI = ('REGISTRATA', 'DA CONTABILIZZARE', 'IMPORTO ZERO', 'ESERCIZIO 2024')


def num(v):
    """Decimale senza arrotondare (quantità, prezzi unitari)."""
    return 'NULL' if v is None else format(v.normalize(), 'f')


def cf_valido(cf):
    if not cf: return None
    c = cf.replace(' ', '').upper()
    return c if len(c) in (11, 16) else None


def chiave_cliente(c):
    if c['piva']: return f"FE:{c['paese'] or 'IT'}:{c['piva']}"
    return f"FE:CF:{(c['cf'] or '').replace(' ', '').upper()}"


def codice_iva(aliq, natura, esig):
    if aliq:
        return ('22SP' if esig == 'S' else '22') if aliq == 22 else str(int(aliq))
    return natura or 'N1'


def abbina(m, fatture):
    ris, _ = analizza(m)
    mov = {x['n']: x for x in m['movimenti']}
    sysd = collections.defaultdict(list)
    for n, r in ris.items():
        if r['tipo'] != 'V': continue
        x = mov[n]
        if not x['numdoc'] or x['numdoc'].count('/') != 1: continue     # vendita senza numero/sezionale: non abbinabile
        numero, sez = x['numdoc'].split('/')
        sysd[(sez, numero, x['datadoc'].isoformat())].append((n, r, x))
    usati = set()
    for f in fatture:
        f['sez'] = '01' if f['numero'].startswith('S ') else '00'
        f['num'] = f['numero'][2:].strip() if f['sez'] == '01' else f['numero']
        cand = [c for c in sysd.get((f['sez'], f['num'], f['data']), []) if c[0] not in usati]
        cand.sort(key=lambda c: abs(c[1]['totale'] - f['totale']))
        f['sysdat'] = None
        if cand:
            n, r, x = cand[0]
            usati.add(n)
            f['sysdat'] = {'n': n, 'ext': f"{ORIG_SYSDAT}:{m['ditta']}:{m['anno']}:{n}", 'anag': x['anag'], 'totale': r['totale'],
                           'causale': x['causale'], 'registro': r['registro']}
        if f['sysdat']: f['stato'] = 'REGISTRATA'
        elif f['data'] < f'{ANNO}-01-01': f['stato'] = 'ESERCIZIO 2024'
        elif abs(f['totale']) <= Decimal('0.02'): f['stato'] = 'IMPORTO ZERO'   # documenti di arrotondamento
        else: f['stato'] = 'DA CONTABILIZZARE'
    senza = [(n, r, mov[n]) for n, r in sorted(ris.items()) if r['tipo'] == 'V' and n not in usati]
    return senza, mov


def clienti(fatture):
    cli = collections.OrderedDict()
    voti = collections.defaultdict(collections.Counter)
    for f in sorted(fatture, key=lambda f: (f['data'], f['file'])):
        k = chiave_cliente(f['cliente'])
        f['cli'] = k
        cli[k] = f['cliente']                      # dati dell'ultima fattura
        if f['sysdat']: voti[k][f['sysdat']['anag']] += 1
    return cli, {k: v.most_common(1)[0][0] for k, v in voti.items()}


def sql_trimestre(t, fatture, cli, sysext, n_tot):
    mesi = TRIMESTRI[t]
    fs = [f for f in fatture if f['cartella'] in mesi]
    fs.sort(key=lambda f: (f['cartella'], f['file']))
    chiavi = sorted({f['cli'] for f in fs})
    n_righe = sum(len(f['linee']) for f in fs)
    tot = sum(f['totale'] for f in fs)
    st = collections.Counter(f['stato'] for f in fs)
    nome = f'13_fatture_emesse_{ANNO}_T{t}.sql'
    prefissi = ' OR '.join(f"ExtKey LIKE '{ORIGINE}:{ANNO}/{mm}/%'" for mm in mesi)
    out = [f"""/* =====================================================================================
   BERP - Fatture emesse {ANNO} dagli XML FatturaPA · {t}° trimestre (cartelle {mesi[0]}-{mesi[-1]}/{ANNO})
   {len(fs)} fatture ({sum(1 for f in fs if f['tipo'] == 'TD04')} note di credito) · {n_righe} righe · totale documenti {tot:,.2f}
   Stato contabile: {', '.join(f'{k} {v}' for k, v in st.most_common())}

     sqlcmd -S <server> -d WooowEcomm -E -b -f 65001 -i {nome}

   Da eseguire dopo 10_import e 11_iva_documenti (servono le registrazioni e i registri Sysdat).
   Cosa fa, in un'unica transazione con controlli (si può rieseguire: sostituisce il proprio trimestre):
   - crea, se manca, la tabella contab.ImportFattureEmesse (una riga per XML, con stato contabile);
   - clienti: riusa l'anagrafica Sysdat abbinata, poi cerca per partita IVA e codice fiscale, altrimenti la crea;
     completa solo i campi vuoti (partita IVA, codice fiscale, indirizzo), non sovrascrive nulla;
   - fatture in contab.FattureAttive (registri SYV00 / SYV01, stato INVIATA, origine {ORIGINE}) con le righe;
     quelle già registrate nel giornale Sysdat sono collegate alla registrazione (MovimentoId);
     le note di credito (TD04) negli XML hanno importi negativi: in FattureAttive vanno in positivo come
     prevede BERP (il segno lo dà il tipo documento); contab.ImportFattureEmesse conserva gli importi dell'XML.
   Non crea registrazioni contabili né scadenze.
   ===================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO
IF OBJECT_ID('contab.ImportFattureEmesse') IS NULL
CREATE TABLE contab.ImportFattureEmesse (
    Id                  INT IDENTITY(1,1) PRIMARY KEY,
    ExtKey              NVARCHAR(100) NOT NULL UNIQUE,
    Cartella            CHAR(7) NOT NULL,
    NomeFile            VARCHAR(60) NOT NULL,
    ProgressivoInvio    VARCHAR(10) NULL,
    TipoDocumento       VARCHAR(4) NOT NULL,
    Sezionale           CHAR(2) NOT NULL,
    Numero              NVARCHAR(20) NOT NULL,
    Data                DATE NOT NULL,
    ClienteChiave       NVARCHAR(40) NOT NULL,
    ClienteDenominazione NVARCHAR(200) NOT NULL,
    ClientePaese        CHAR(2) NULL,
    ClientePartitaIVA   VARCHAR(28) NULL,
    ClienteCodiceFiscale VARCHAR(30) NULL,
    ClienteIndirizzo    NVARCHAR(150) NULL,
    ClienteCAP          VARCHAR(10) NULL,
    ClienteComune       NVARCHAR(80) NULL,
    ClienteProvincia    CHAR(2) NULL,
    CodiceDestinatario  VARCHAR(7) NULL,
    Imponibile          DECIMAL(18,2) NOT NULL,
    Imposta             DECIMAL(18,2) NOT NULL,
    Totale              DECIMAL(18,2) NOT NULL,
    ImponibileEsente    DECIMAL(18,2) NOT NULL,
    NatureEsenzione     VARCHAR(30) NULL,
    SplitPayment        BIT NOT NULL,
    ModalitaPagamento   CHAR(4) NULL,
    DataScadenza        DATE NULL,
    ImportoPagamento    DECIMAL(18,2) NULL,
    IBAN                VARCHAR(34) NULL,
    RifOrdine           NVARCHAR(30) NULL,
    NumeroLinee         INT NOT NULL,
    StatoContabile      VARCHAR(20) NOT NULL CHECK (StatoContabile IN ({', '.join(q(s) for s in STATI)})),
    MovimentoExtKey     NVARCHAR(100) NULL,
    TotaleSysdat        DECIMAL(18,2) NULL,
    AnagraficaId        INT NULL,
    FatturaAttivaId     INT NULL,
    DataImport          DATETIME2 NOT NULL DEFAULT SYSDATETIME()
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ImportFattureEmesse_Data' AND object_id = OBJECT_ID('contab.ImportFattureEmesse'))
    CREATE INDEX IX_ImportFattureEmesse_Data ON contab.ImportFattureEmesse (Data, StatoContabile) INCLUDE (Totale, ClienteChiave);
GO
IF OBJECT_ID('contab.AnagraficheUnificate') IS NULL
CREATE TABLE contab.AnagraficheUnificate (
    AnagraficaId    INT NOT NULL PRIMARY KEY REFERENCES contab.Anagrafiche(Id),   -- doppione (resta, disattivato)
    UnificataIn     INT NOT NULL REFERENCES contab.Anagrafiche(Id),               -- cliente che resta
    Criterio        VARCHAR(10) NOT NULL,                                         -- PIVA / CF
    ExtKey          NVARCHAR(100) NULL,
    DataIns         DATETIME2 NOT NULL DEFAULT SYSDATETIME(),
    CONSTRAINT CK_AnagraficheUnificate_Diverse CHECK (AnagraficaId <> UnificataIn));
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_FattureAttive_AnnoData' AND object_id = OBJECT_ID('contab.FattureAttive'))
    CREATE INDEX IX_FattureAttive_AnnoData ON contab.FattureAttive (Anno, Data) INCLUDE (AnagraficaId, Totale, Stato, Origine);
GO
IF OBJECT_ID('tempdb..#cli') IS NOT NULL DROP TABLE #cli;
IF OBJECT_ID('tempdb..#fat') IS NOT NULL DROP TABLE #fat;
IF OBJECT_ID('tempdb..#righe') IS NOT NULL DROP TABLE #righe;
CREATE TABLE #cli (Chiave NVARCHAR(40) NOT NULL PRIMARY KEY, SysdatExt NVARCHAR(100) NULL, RagioneSociale NVARCHAR(200) NOT NULL, PersonaFisica BIT NOT NULL,
    IdPaese CHAR(2) NOT NULL, PartitaIVA VARCHAR(28) NULL, CodiceFiscale VARCHAR(16) NULL, Indirizzo NVARCHAR(150) NULL, CAP VARCHAR(10) NULL,
    Comune NVARCHAR(80) NULL, Provincia CHAR(2) NULL, CodiceDestinatario VARCHAR(7) NULL, AnagraficaId INT NULL);
CREATE TABLE #fat (K INT NOT NULL PRIMARY KEY, Ext NVARCHAR(100) NOT NULL UNIQUE, Cartella CHAR(7) NOT NULL, NomeFile VARCHAR(60) NOT NULL, Progressivo VARCHAR(10) NULL,
    TipoDocumento VARCHAR(4) NOT NULL, Sezionale CHAR(2) NOT NULL, Numero NVARCHAR(20) NOT NULL, NumeroInt INT NULL, Data DATE NOT NULL, Cliente NVARCHAR(40) NOT NULL,
    CfOriginale VARCHAR(30) NULL, Imponibile DECIMAL(18,2) NOT NULL, Imposta DECIMAL(18,2) NOT NULL, Totale DECIMAL(18,2) NOT NULL, Esente DECIMAL(18,2) NOT NULL,
    Nature VARCHAR(30) NULL, Split BIT NOT NULL, MP CHAR(4) NULL, Scadenza DATE NULL, ImportoPag DECIMAL(18,2) NULL, IBAN VARCHAR(34) NULL, Ordine NVARCHAR(30) NULL,
    CIG VARCHAR(15) NULL, NLinee INT NOT NULL, Stato VARCHAR(20) NOT NULL, MovExt NVARCHAR(100) NULL, TotSysdat DECIMAL(18,2) NULL, Segno SMALLINT NOT NULL);
CREATE TABLE #righe (K INT NOT NULL, Linea SMALLINT NOT NULL, Descrizione NVARCHAR(1000) NOT NULL, Quantita DECIMAL(18,4) NOT NULL, UM NVARCHAR(10) NULL,
    Prezzo DECIMAL(18,6) NOT NULL, Totale DECIMAL(18,2) NOT NULL, CodiceIVA VARCHAR(10) NOT NULL, Dal DATE NULL, Al DATE NULL, Articolo NVARCHAR(35) NULL,
    Conto VARCHAR(20) NULL);
GO
"""]
    rc = []
    for k in chiavi:
        c = cli[k]
        cf = cf_valido(c['cf'])
        pf = not c['piva'] and cf is not None and len(cf) == 16
        rc.append(f"({q(k)},{q(sysext.get(k))},{q((c['denominazione'] or k)[:200])},{q(pf)},{q(c['paese'] or 'IT')},{q(c['piva'])},{q(cf)},"
                  f"{q(' '.join(x for x in (c['indirizzo'], c['civico']) if x)[:150] or None)},{q(c['cap'])},{q((c['comune'] or '')[:80] or None)},"
                  f"{q(c['provincia'])},{q(c['coddest'] if c['coddest'] and c['coddest'] != '0000000' else None)})")
    blocchi(out, 'INSERT #cli (Chiave, SysdatExt, RagioneSociale, PersonaFisica, IdPaese, PartitaIVA, CodiceFiscale, Indirizzo, CAP, Comune, Provincia, CodiceDestinatario) VALUES', rc)
    rf, rr = [], []
    for i, f in enumerate(fs, 1):
        imp = sum(r[2] for r in f['riepilogo']); iv = sum(r[3] for r in f['riepilogo'])
        es = sum(r[2] for r in f['riepilogo'] if not r[0])
        nat = ','.join(sorted({r[1] for r in f['riepilogo'] if r[1]})) or None
        split = any(r[4] == 'S' for r in f['riepilogo'])
        p = f['pagamenti'][0] if f['pagamenti'] else (None, None, None, None, None)
        cf = f['cliente']['cf']
        cig = f['cig'] if f['cig'] and f['cig'].strip('0') and re.fullmatch(r'[A-Za-z0-9]{1,15}', f['cig']) else None
        s = f['sysdat']
        rf.append(f"({i},{q(f'{ORIGINE}:{ANNO}/{f['cartella']}/{f['file']}')},{q(f'{ANNO}-{f['cartella']}')},{q(f['file'])},{q(f['progressivo'])},{q(f['tipo'])},"
                  f"{q(f['sez'])},{q(f['numero'])},{q(int(f['num'])) if f['num'].isdigit() else 'NULL'},{q(f['data'])},{q(f['cli'])},"
                  f"{q(cf if cf and cf_valido(cf) is None else None)},{q(imp)},{q(iv)},{q(f['totale'])},{q(es)},{q(nat)},{q(split)},{q(p[1])},{q(p[2])},"
                  f"{q(p[3]) if p[3] is not None else 'NULL'},{q(p[4])},{q((f['ordine'] or '')[:30] or None)},{q(cig)},{len(f['linee'])},{q(f['stato'])},"
                  f"{q(s['ext'] if s else None)},{q(s['totale'] if s else None)},{-1 if f['tipo'] == 'TD04' and f['totale'] < 0 else 1})")
        for l, conto in zip(f['linee'], conti_righe(f)):
            nl, de, qt, um, pu, pt, al, na, dal, al_, art = l
            esig = 'S' if split and al else 'I'
            rr.append(f"({i},{nl},{q(de or '-')},{num(qt)},{q((um or '')[:10] or None)},{num(pu)},{q(pt)},{q(codice_iva(al, na, esig))},{q(dal)},{q(al_)},{q((art or '')[:35] or None)},{q(conto)})")
    blocchi(out, 'INSERT #fat (K, Ext, Cartella, NomeFile, Progressivo, TipoDocumento, Sezionale, Numero, NumeroInt, Data, Cliente, CfOriginale, Imponibile, Imposta, Totale, '
                 'Esente, Nature, Split, MP, Scadenza, ImportoPag, IBAN, Ordine, CIG, NLinee, Stato, MovExt, TotSysdat, Segno) VALUES', rf)
    blocchi(out, 'INSERT #righe (K, Linea, Descrizione, Quantita, UM, Prezzo, Totale, CodiceIVA, Dal, Al, Articolo, Conto) VALUES', rr)
    reg_vals = ', '.join(f"('{c}', N'{d}', '{s}')" for s, (c, d) in REGISTRI.items())
    nat_vals = ', '.join(f"('{c}', {q(d)}, '{c}')" for c, d in NATURE.items())
    out.append(f"""
-- controlli sui dati caricati
IF (SELECT COUNT(*) FROM #fat) <> {len(fs)} OR (SELECT COUNT(*) FROM #righe) <> {n_righe} OR (SELECT COUNT(*) FROM #cli) <> {len(chiavi)}
    THROW 50101, 'Dati di appoggio incompleti: lo script non è stato eseguito per intero.', 1;
IF (SELECT SUM(Totale) FROM #fat) <> {tot:.2f} THROW 50102, 'Totale delle fatture diverso da quello atteso.', 1;
GO
BEGIN TRY
    BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM #fat WHERE MovExt IS NOT NULL)
       AND NOT EXISTS (SELECT 1 FROM contab.Movimenti WHERE Anno = {ANNO} AND Origine = '{ORIG_SYSDAT}')
        THROW 50103, 'Manca l''import del giornale Sysdat {ANNO}: eseguite prima 10_import_sysdat_{ANNO}.sql e 11_iva_documenti_sysdat_{ANNO}.sql.', 1;

    -- registri e codici IVA che servono
    INSERT contab.RegistriIVA (Codice, Descrizione, Tipo, Sezionale)
    SELECT v.Codice, v.Descrizione, 'V', '/' + v.Sez FROM (VALUES {reg_vals}) v(Codice, Descrizione, Sez)
    WHERE NOT EXISTS (SELECT 1 FROM contab.RegistriIVA r WHERE r.Codice = v.Codice);
    INSERT contab.CodiciIVA (Codice, Descrizione, Aliquota, Natura, Tipo)
    SELECT v.Codice, v.Descrizione, 0, v.Natura, 'ES' FROM (VALUES {nat_vals}) v(Codice, Descrizione, Natura)
    WHERE NOT EXISTS (SELECT 1 FROM contab.CodiciIVA c WHERE c.Codice = v.Codice);
    IF EXISTS (SELECT 1 FROM #righe r WHERE NOT EXISTS (SELECT 1 FROM contab.CodiciIVA c WHERE c.Codice = r.CodiceIVA))
        THROW 50104, 'Codice IVA mancante in contab.CodiciIVA.', 1;

    -- fatture di questo trimestre già caricate: si sostituiscono
    DELETE r FROM contab.FattureAttiveRighe r JOIN contab.FattureAttive f ON f.Id = r.FatturaId WHERE f.Origine = '{ORIGINE}' AND ({prefissi.replace('ExtKey', 'f.ExtKey')});
    DELETE FROM contab.FattureAttive WHERE Origine = '{ORIGINE}' AND ({prefissi});
    DELETE FROM contab.ImportFattureEmesse WHERE {prefissi};
    IF EXISTS (SELECT 1 FROM contab.FattureAttive f JOIN contab.RegistriIVA r ON r.Id = f.RegistroIVAId JOIN #fat x ON x.NumeroInt = f.Numero AND YEAR(x.Data) = f.Anno
               JOIN contab.RegistriIVA rx ON rx.Codice = CASE x.Sezionale WHEN '01' THEN 'SYV01' ELSE 'SYV00' END AND rx.Id = r.Id)
        THROW 50105, 'Nei registri SYV00/SYV01 ci sono già fatture con gli stessi numeri non importate da questo script: import annullato.', 1;

    -- clienti: 1) anagrafica Sysdat abbinata 2) partita IVA 3) codice fiscale 4) import precedente 5) nuova
    -- se il cliente è stato unificato con quello del CRM (17_unifica_clienti), si usa il cliente che resta
    UPDATE c SET AnagraficaId = COALESCE(u.UnificataIn, a.Id) FROM #cli c JOIN contab.Anagrafiche a ON a.ExtKey = c.SysdatExt
    LEFT JOIN contab.AnagraficheUnificate u ON u.AnagraficaId = a.Id;
    UPDATE c SET AnagraficaId = (SELECT MIN(COALESCE(u.UnificataIn, a.Id)) FROM contab.Anagrafiche a LEFT JOIN contab.AnagraficheUnificate u ON u.AnagraficaId = a.Id
                                 WHERE a.PartitaIVA = c.PartitaIVA AND a.IdPaese = c.IdPaese AND a.Tipo IN ('C','E'))
    FROM #cli c WHERE c.AnagraficaId IS NULL AND c.PartitaIVA IS NOT NULL;
    UPDATE c SET AnagraficaId = (SELECT MIN(COALESCE(u.UnificataIn, a.Id)) FROM contab.Anagrafiche a LEFT JOIN contab.AnagraficheUnificate u ON u.AnagraficaId = a.Id
                                 WHERE a.CodiceFiscale = c.CodiceFiscale AND a.Tipo IN ('C','E'))
    FROM #cli c WHERE c.AnagraficaId IS NULL AND c.CodiceFiscale IS NOT NULL;
    UPDATE c SET AnagraficaId = COALESCE(u.UnificataIn, a.Id) FROM #cli c JOIN contab.Anagrafiche a ON a.ExtKey = c.Chiave
    LEFT JOIN contab.AnagraficheUnificate u ON u.AnagraficaId = a.Id WHERE c.AnagraficaId IS NULL;
    INSERT contab.Anagrafiche (Tipo, RagioneSociale, PersonaFisica, IdPaese, PartitaIVA, CodiceFiscale, Indirizzo, CAP, Comune, Provincia, Nazione, CodiceDestinatario, ExtKey, Note)
    SELECT 'C', c.RagioneSociale, c.PersonaFisica, c.IdPaese, c.PartitaIVA, c.CodiceFiscale, c.Indirizzo, c.CAP, c.Comune, c.Provincia, 'IT', c.CodiceDestinatario, c.Chiave,
           N'Importato da fatture emesse XML {ANNO}'
    FROM #cli c WHERE c.AnagraficaId IS NULL;
    UPDATE c SET AnagraficaId = a.Id FROM #cli c JOIN contab.Anagrafiche a ON a.ExtKey = c.Chiave WHERE c.AnagraficaId IS NULL;
    IF EXISTS (SELECT 1 FROM #cli WHERE AnagraficaId IS NULL) THROW 50106, 'Cliente non risolto.', 1;
    -- completa i dati mancanti delle anagrafiche esistenti (solo campi vuoti)
    UPDATE a SET PartitaIVA = ISNULL(a.PartitaIVA, c.PartitaIVA),
                 CodiceFiscale = ISNULL(a.CodiceFiscale, c.CodiceFiscale),
                 Indirizzo = ISNULL(a.Indirizzo, c.Indirizzo), CAP = ISNULL(a.CAP, c.CAP), Comune = ISNULL(a.Comune, c.Comune),
                 Provincia = ISNULL(a.Provincia, c.Provincia), CodiceDestinatario = ISNULL(a.CodiceDestinatario, c.CodiceDestinatario)
    FROM contab.Anagrafiche a JOIN #cli c ON c.AnagraficaId = a.Id
    WHERE a.PartitaIVA IS NULL OR a.CodiceFiscale IS NULL OR a.Indirizzo IS NULL OR a.Comune IS NULL;

    -- fatture
    INSERT contab.FattureAttive (RegistroIVAId, Anno, Numero, NumeroCompleto, Data, TipoDocumento, AnagraficaId, Divisa, CIG, RifOrdineNumero,
                                 Imponibile, Imposta, ImportoBollo, Totale, Stato, ProgressivoInvio, NomeFileXML, MovimentoId, Origine, ExtKey, UtenteIns)
    SELECT r.Id, YEAR(x.Data), x.NumeroInt, x.Numero, x.Data, x.TipoDocumento, c.AnagraficaId, 'EUR', x.CIG, x.Ordine,
           x.Segno * x.Imponibile, x.Segno * x.Imposta, 0, x.Segno * x.Totale, 'INVIATA', x.Progressivo, x.NomeFile, m.Id, '{ORIGINE}', x.Ext, 'import XML'
    FROM #fat x
    JOIN #cli c ON c.Chiave = x.Cliente
    JOIN contab.RegistriIVA r ON r.Codice = CASE x.Sezionale WHEN '01' THEN 'SYV01' ELSE 'SYV00' END
    LEFT JOIN contab.Movimenti m ON m.Origine = '{ORIG_SYSDAT}' AND m.ExtKey = x.MovExt;
    IF @@ROWCOUNT <> {len(fs)} THROW 50107, 'Numero di fatture inserite diverso da quello atteso.', 1;

    INSERT contab.FattureAttiveRighe (FatturaId, NumeroLinea, CodiceArticolo, Descrizione, Quantita, UnitaMisura, PrezzoUnitario, ScontoPerc, PrezzoTotale,
                                      CodiceIVAId, ContoRicavoId, DataInizioPeriodo, DataFinePeriodo)
    SELECT f.Id, r.Linea, r.Articolo, r.Descrizione, r.Quantita, r.UM, x.Segno * r.Prezzo, 0, x.Segno * r.Totale, ci.Id, pc.Id, r.Dal, r.Al
    FROM #righe r JOIN #fat x ON x.K = r.K JOIN contab.FattureAttive f ON f.ExtKey = x.Ext JOIN contab.CodiciIVA ci ON ci.Codice = r.CodiceIVA
    LEFT JOIN contab.PianoConti pc ON pc.Codice = r.Conto;
    IF @@ROWCOUNT <> {n_righe} THROW 50108, 'Numero di righe inserite diverso da quello atteso.', 1;

    INSERT contab.ImportFattureEmesse (ExtKey, Cartella, NomeFile, ProgressivoInvio, TipoDocumento, Sezionale, Numero, Data, ClienteChiave, ClienteDenominazione,
        ClientePaese, ClientePartitaIVA, ClienteCodiceFiscale, ClienteIndirizzo, ClienteCAP, ClienteComune, ClienteProvincia, CodiceDestinatario,
        Imponibile, Imposta, Totale, ImponibileEsente, NatureEsenzione, SplitPayment, ModalitaPagamento, DataScadenza, ImportoPagamento, IBAN, RifOrdine,
        NumeroLinee, StatoContabile, MovimentoExtKey, TotaleSysdat, AnagraficaId, FatturaAttivaId)
    SELECT x.Ext, x.Cartella, x.NomeFile, x.Progressivo, x.TipoDocumento, x.Sezionale, x.Numero, x.Data, x.Cliente, c.RagioneSociale,
        c.IdPaese, c.PartitaIVA, ISNULL(c.CodiceFiscale, x.CfOriginale), c.Indirizzo, c.CAP, c.Comune, c.Provincia, c.CodiceDestinatario,
        x.Imponibile, x.Imposta, x.Totale, x.Esente, x.Nature, x.Split, x.MP, x.Scadenza, x.ImportoPag, x.IBAN, x.Ordine,
        x.NLinee, x.Stato, x.MovExt, x.TotSysdat, c.AnagraficaId, f.Id
    FROM #fat x JOIN #cli c ON c.Chiave = x.Cliente JOIN contab.FattureAttive f ON f.ExtKey = x.Ext;
    IF @@ROWCOUNT <> {len(fs)} THROW 50109, 'Numero di righe in contab.ImportFattureEmesse diverso da quello atteso.', 1;

    COMMIT TRANSACTION;
    PRINT 'Fatture emesse {ANNO} T{t} importate: {len(fs)} fatture, {n_righe} righe.';
    SELECT StatoContabile, COUNT(*) AS Fatture, SUM(Totale) AS Totale, SUM(CASE WHEN TotaleSysdat IS NOT NULL AND TotaleSysdat <> Totale THEN 1 ELSE 0 END) AS ImportoDiversoDaSysdat
    FROM contab.ImportFattureEmesse WHERE {prefissi} GROUP BY StatoContabile;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH
GO
""")
    return nome, '\n'.join(out), {'fatture': len(fs), 'righe': n_righe, 'totale': tot, 'clienti': len(chiavi), 'stati': dict(st)}


def report(cartella, fatture, senza, m):
    with open(os.path.join(cartella, f'fatture_emesse_{ANNO}.csv'), 'w', newline='', encoding='utf-8-sig') as fh:
        w = csv.writer(fh, delimiter=';')
        w.writerow(['File', 'Sezionale', 'Numero', 'Data', 'Tipo', 'Cliente', 'PartitaIVA', 'CodiceFiscale', 'Imponibile', 'Imposta', 'Totale',
                    'Modalita', 'Scadenza', 'StatoContabile', 'RegistrazioneSysdat', 'TotaleSysdat'])
        for f in sorted(fatture, key=lambda f: (f['data'], f['sez'], f['num'].zfill(8))):
            c = f['cliente']; s = f['sysdat']; p = f['pagamenti'][0] if f['pagamenti'] else (None,) * 5
            w.writerow([f"{f['cartella']}/{f['file']}", f['sez'], f['numero'], f['data'], f['tipo'], c['denominazione'], c['piva'] or '', c['cf'] or '',
                        str(sum(r[2] for r in f['riepilogo'])).replace('.', ','), str(sum(r[3] for r in f['riepilogo'])).replace('.', ','),
                        str(f['totale']).replace('.', ','), p[1] or '', p[2] or '', f['stato'], s['n'] if s else '', str(s['totale']).replace('.', ',') if s else ''])
    with open(os.path.join(cartella, f'sysdat_vendite_senza_xml_{ANNO}.csv'), 'w', newline='', encoding='utf-8-sig') as fh:
        w = csv.writer(fh, delimiter=';')
        w.writerow(['RegistrazioneSysdat', 'Registro', 'NumeroDocumento', 'DataDocumento', 'Cliente', 'Totale', 'Nota'])
        for n, r, x in senza:
            nota = 'fattura PA (formato FPA12, non presente nell\'archivio)' if r['registro'] == 'SYV04' else ''
            w.writerow([n, r['registro'], x['numdoc'], x['datadoc'].isoformat(), m['anagrafiche'].get(x['anag'], {}).get('ragione', ''),
                        str(r['totale']).replace('.', ','), nota])
    anom = []
    for f in fatture:
        cf = f['cliente']['cf']
        if cf and not cf_valido(cf): anom.append((f"{f['cartella']}/{f['file']}", f['numero'], f['data'], 'Codice fiscale non valido', cf))
        if f['sysdat'] and abs(f['sysdat']['totale'] - f['totale']) > Decimal('0.01'):
            anom.append((f"{f['cartella']}/{f['file']}", f['numero'], f['data'], 'Totale diverso dalla registrazione Sysdat',
                         f"XML {f['totale']} · Sysdat {f['sysdat']['totale']}"))
        if f['stato'] == 'DA CONTABILIZZARE' and f['data'] < f'{ANNO}-04-01':
            anom.append((f"{f['cartella']}/{f['file']}", f['numero'], f['data'], '1° trimestre: fattura non trovata nel giornale Sysdat', str(f['totale'])))
    with open(os.path.join(cartella, f'anomalie_fatture_emesse_{ANNO}.csv'), 'w', newline='', encoding='utf-8-sig') as fh:
        w = csv.writer(fh, delimiter=';')
        w.writerow(['File', 'Numero', 'Data', 'Anomalia', 'Dettaglio'])
        w.writerows(anom)
    return anom


def gruppi_demo(m):
    """Stessa numerazione delle registrazioni dell'anteprima (demo_json.py): n Sysdat -> id."""
    from demo_json import RIEPILOGATE
    gruppi = collections.OrderedDict()
    for x in m['movimenti']:
        k = (x['data'], x['causale']) if x['causale'] in RIEPILOGATE else ('n', x['n'])
        gruppi.setdefault(k, []).append(x['n'])
    from demo_json import basi
    base = basi(m['anno'])[0]
    return {n: base + i for i, ns in enumerate(gruppi.values(), 1) for n in ns}


def json_demo(fatture, cli, m, uscita):
    idmov = gruppi_demo(m)
    chiavi = sorted(cli)
    pos = {k: i for i, k in enumerate(chiavi)}
    clienti = [[cli[k]['denominazione'], cli[k]['piva'] or (cli[k]['cf'] or '').replace(' ', ''), cli[k]['comune'] or ''] for k in chiavi]
    righe = []
    stato = {s: i for i, s in enumerate(STATI)}
    for i, f in enumerate(sorted(fatture, key=lambda f: (f['data'], f['sez'], f['num'].zfill(8))), 1):
        imp22 = sum(r[2] for r in f['riepilogo'] if r[0]); iva = sum(r[3] for r in f['riepilogo']); es = sum(r[2] for r in f['riepilogo'] if not r[0])
        p = f['pagamenti'][0] if f['pagamenti'] else (None,) * 5
        righe.append([i, f['numero'], f['data'], 1 if f['tipo'] == 'TD04' else 0, pos[f['cli']], float(imp22), float(iva), float(es), (p[1] or '')[2:],
                      p[2] or '', stato[f['stato']], idmov.get(f['sysdat']['n']) if f['sysdat'] else 0, f['file'][14:-4], len(f['linee'])])
    json.dump({'clienti': clienti, 'stati': STATI, 'fatture': righe}, open(uscita, 'w', encoding='utf-8'), ensure_ascii=False, separators=(',', ':'))
    st = collections.Counter(f['stato'] for f in fatture)
    sintesi = {'documenti': len(fatture), 'noteCredito': sum(1 for f in fatture if f['tipo'] == 'TD04'), 'totale': float(sum(f['totale'] for f in fatture)),
               'registrate': st['REGISTRATA'], 'daContabilizzare': st['DA CONTABILIZZARE'], 'clienti': len(cli),
               'dal': min(f['data'] for f in fatture), 'al': max(f['data'] for f in fatture)}
    json.dump(sintesi, open(os.path.join(os.path.dirname(uscita), 'emesse2025_sintesi.json'), 'w', encoding='utf-8'))
    return len(righe), os.path.getsize(uscita)


if __name__ == '__main__':
    m = pickle.load(open(sys.argv[1], 'rb'))
    fatture = pickle.load(open(sys.argv[2], 'rb'))['fatture']
    cartella = sys.argv[3]
    senza, _ = abbina(m, fatture)
    cli, sysext = clienti(fatture)
    for t in TRIMESTRI:
        nome, testo, info = sql_trimestre(t, fatture, cli, sysext, len(fatture))
        open(os.path.join(cartella, nome), 'w', encoding='utf-8').write(testo)
        print(nome, f'{len(testo.encode()) / 1e6:.1f} MB', info)
    anom = report(cartella, fatture, senza, m)
    print('stati', collections.Counter(f['stato'] for f in fatture), 'clienti', len(cli), 'con anagrafica Sysdat', len(sysext))
    print('Sysdat senza XML', len(senza), collections.Counter(r['registro'] for _, r, _ in senza), 'anomalie', collections.Counter(a[3] for a in anom))
    if len(sys.argv) > 4: print('json', json_demo(fatture, cli, m, sys.argv[4]))
