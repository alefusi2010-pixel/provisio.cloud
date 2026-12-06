"""Lettura delle fatture elettroniche emesse (FatturaPA 1.2) in una struttura Python.

Uso: python fatture_xml.py <cartella con gli XML> <uscita.pkl>
Ogni fattura diventa un dict; le date sono stringhe ISO, gli importi Decimal.
"""
import os
import pickle
import sys
from decimal import Decimal
from multiprocessing import Pool

from lxml import etree

D0 = Decimal(0)


def _t(el, path):
    x = el.find(path)
    return x.text.strip() if x is not None and x.text is not None else None


def _d(el, path):
    v = _t(el, path)
    return Decimal(v) if v not in (None, '') else None


def leggi(percorso):
    try:
        root = etree.parse(percorso).getroot()
    except Exception as e:  # file illeggibile: lo segnalo, non interrompo
        return {'file': percorso, 'errore': str(e)}
    h = root.find('FatturaElettronicaHeader')
    bodies = root.findall('FatturaElettronicaBody')
    tr = h.find('DatiTrasmissione')
    cc = h.find('CessionarioCommittente')
    da = cc.find('DatiAnagrafici')
    sede = cc.find('Sede')
    an = da.find('Anagrafica')
    den = _t(an, 'Denominazione')
    nome, cognome = _t(an, 'Nome'), _t(an, 'Cognome')
    cliente = {
        'paese': _t(da, 'IdFiscaleIVA/IdPaese'), 'piva': _t(da, 'IdFiscaleIVA/IdCodice'), 'cf': _t(da, 'CodiceFiscale'),
        'denominazione': den or ' '.join(x for x in (cognome, nome) if x), 'nome': nome, 'cognome': cognome, 'pf': den is None,
        'indirizzo': _t(sede, 'Indirizzo'), 'civico': _t(sede, 'NumeroCivico'), 'cap': _t(sede, 'CAP'), 'comune': _t(sede, 'Comune'),
        'provincia': _t(sede, 'Provincia'), 'nazione': _t(sede, 'Nazione'),
        'coddest': _t(tr, 'CodiceDestinatario'), 'pec': _t(tr, 'PECDestinatario'),
    }
    out = []
    for b in bodies:
        dg = b.find('DatiGenerali/DatiGeneraliDocumento')
        coll = b.find('DatiGenerali/DatiFattureCollegate')
        ordine = b.find('DatiGenerali/DatiOrdineAcquisto')
        linee = []
        for l in b.findall('DatiBeniServizi/DettaglioLinee'):
            linee.append((int(_t(l, 'NumeroLinea') or 0), (_t(l, 'Descrizione') or '')[:1000], _d(l, 'Quantita') or Decimal(1),
                          _t(l, 'UnitaMisura'), _d(l, 'PrezzoUnitario') or D0, _d(l, 'PrezzoTotale') or D0,
                          _d(l, 'AliquotaIVA') or D0, _t(l, 'Natura'), _t(l, 'DataInizioPeriodo'), _t(l, 'DataFinePeriodo'),
                          _t(l, 'CodiceArticolo/CodiceValore')))
        riep = [(_d(r, 'AliquotaIVA') or D0, _t(r, 'Natura'), _d(r, 'ImponibileImporto') or D0, _d(r, 'Imposta') or D0,
                 _t(r, 'EsigibilitaIVA'), _t(r, 'RiferimentoNormativo')) for r in b.findall('DatiBeniServizi/DatiRiepilogo')]
        pag = []
        for p in b.findall('DatiPagamento'):
            cond = _t(p, 'CondizioniPagamento')
            for dp in p.findall('DettaglioPagamento'):
                pag.append((cond, _t(dp, 'ModalitaPagamento'), _t(dp, 'DataScadenzaPagamento'), _d(dp, 'ImportoPagamento') or D0,
                            _t(dp, 'IBAN')))
        out.append({
            'file': os.path.basename(percorso), 'cartella': os.path.basename(os.path.dirname(percorso)),
            'progressivo': _t(tr, 'ProgressivoInvio'), 'cliente': cliente,
            'tipo': _t(dg, 'TipoDocumento'), 'divisa': _t(dg, 'Divisa'), 'data': _t(dg, 'Data'), 'numero': _t(dg, 'Numero'),
            'totale': _d(dg, 'ImportoTotaleDocumento'), 'bollo': _d(dg, 'DatiBollo/ImportoBollo') or D0,
            'causale': ' '.join(x.text or '' for x in dg.findall('Causale'))[:400] or None,
            'ordine': _t(ordine, 'IdDocumento') if ordine is not None else None,
            'cig': _t(ordine, 'CodiceCIG') if ordine is not None else None,
            'cup': _t(ordine, 'CodiceCUP') if ordine is not None else None,
            'rif_num': _t(coll, 'IdDocumento') if coll is not None else None, 'rif_data': _t(coll, 'Data') if coll is not None else None,
            'linee': linee, 'riepilogo': riep, 'pagamenti': pag,
        })
    return out if len(out) != 1 else out[0]


def tutti(cartella):
    files = sorted(os.path.join(r, f) for r, _, fs in os.walk(cartella) for f in fs if f.lower().endswith('.xml'))
    with Pool() as p:
        ris = p.map(leggi, files, chunksize=500)
    fatture, errori = [], []
    for r in ris:
        for x in (r if isinstance(r, list) else [r]):
            (errori if 'errore' in x else fatture).append(x)
    return fatture, errori


if __name__ == '__main__':
    f, e = tutti(sys.argv[1])
    pickle.dump({'fatture': f, 'errori': e}, open(sys.argv[2], 'wb'))
    print(len(f), 'fatture,', len(e), 'errori')
