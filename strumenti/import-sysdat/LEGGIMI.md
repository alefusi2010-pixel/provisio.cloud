# Strumenti di import del giornale Sysdat

Script Python (3.10 o successivo) che leggono il libro giornale di Sysdat e preparano i dati per BERP e per Previsio.
Girano fuori dal sito, su un computer con i file di Sysdat: **nessun dato sta in questa cartella** (stampe, modelli `.pkl`,
file degli esercizi e script SQL generati sono esclusi da Git e dalla CI).

Serve `pdftotext`/`pdfinfo` (Poppler) per le stampe PDF, `openpyxl` per gli export `.xlsx`.

## Un esercizio passato su previsio.cloud (pagina «Importa esercizio»)

```
python giornale_pdf.py GIORNALE.pdf righe_2024.pkl righe_2025_q1.pkl [righe_2025_q2.pkl ...]
python modello.py righe_2024.pkl modello2024.pkl
python demo_json.py modello2024.pkl sysdat2024.json
python dettaglio_movimenti.py modello2024.pkl movimenti2024.json
python previsio_esercizio.py modello2024.pkl sysdat2024.json movimenti2024.json previsio-esercizio-2024.json.gz
```

1. `giornale_pdf.py` legge la stampa TeamSystem «GIORL - Stampa giornale contabile» (tracciato fisso, colonne riconosciute dalla
   posizione delle parole) e scrive le stesse righe dell'export `.xlsx`. Controlla la lettura con i **totali progressivi** stampati
   a fine pagina: le differenze dovute alle righe a cavallo di due pagine si annullano alla pagina dopo, le altre vengono elencate.
   Il codice causale non è stampato: si ricava dalle righe di un export `.xlsx` già letto (gli `.pkl` dati in fondo) e da `CAUSALI_EXTRA`.
2. `modello.py` costruisce il modello comune: piano dei conti con raccordo CEE (`MASTRI`, `GRUPPI`, `CEE_GRUPPO`: un mastro o gruppo
   nuovo va aggiunto lì), clienti e fornitori, registrazioni in partita doppia, arrotondamenti al centesimo pareggiati sui conti abbuoni.
3. `demo_json.py` riduce il giornale (vendite e saldi fattura riepilogati per giorno) e ricostruisce registri IVA, liquidazioni e fatture ricevute;
   `dettaglio_movimenti.py` estrae la prima nota di tesoreria (giroconti, versamenti degli incassi, storni, rettifiche);
   `finanziamenti.py` stock al 1° gennaio e variazioni dei finanziamenti.
4. `previsio_esercizio.py` scrive il file `previsio-esercizio-<anno>.json.gz` (formato `previsio-esercizio-1`) da caricare in
   `https://previsio.cloud/importa-esercizio` (solo ADMIN): prima la simulazione, poi «Registra». Il file contiene dati aziendali:
   non va nel repository né condiviso fuori dall'azienda.
   Il file porta anche l'anagrafica di tutti i finanziamenti movimentati nell'anno, compresi quelli estinti (`attivo = false`, debito
   a fine anno zero): Previsio crea quelli che mancano, così ne resta traccia. Per un esercizio già caricato con un file senza anagrafica
   si ricarica il file nuovo con la casella «completa solo i finanziamenti».

Gli id del file dipendono dall'anno (`demo_json.basi`): esercizi diversi non si sovrappongono.

## Script SQL per l'installazione BERP su WooowEcomm

`script_contab.py` (registrazioni), `script_iva.py` (registri IVA e fatture ricevute), `verifica.py` (bilancio di verifica atteso),
`assestamenti.py`, `finanziamenti.py`, `piano_finanziamenti.py`, `fatture_xml.py` + `fatture_emesse.py` (fatture emesse dagli XML),
`ricavi_categorie.py`: generano gli script `10`–`16` del progetto BERP (istruzioni in `sql/import/LEGGIMI.md` di quel progetto).
`SYSDAT_STOCK_TOTALE` (variabile d'ambiente, facoltativa): totale dello stock dei finanziamenti dell'anno dopo indicato dall'amministrazione.
