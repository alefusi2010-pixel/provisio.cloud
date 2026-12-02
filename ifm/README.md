# Cruscotto Active Network · IFM

Cruscotto web di pianificazione strategico-finanziaria 2027–2030, ricostruito dal file
`pianificazione_pagamenti_ottimizzato - 1908 2026.xlsx`. Le pagine sono statiche; i dati stanno
nel **database del portale tariffe.it** (schema SQL `ifm`) e si leggono solo con l'accesso del back office.

## Dove stanno i dati

| Cosa | Dove |
|---|---|
| Dati di base (17 tabelle: voci, costi, entrate, debito, finanziamenti, rate, fidi, erario, parametri, strategia, tesoreria, fornitori, immobili) | tabelle `ifm.Voci`, `ifm.CostiMensili`, … in `database/10_ifm.sql` (una per tabella di `SCHEMA.md`, stesse colonne) |
| Operazioni pianificate | `ifm.OperazioniPianificate` |
| Celle modificate della griglia di tesoreria e storico | `ifm.TesoreriaCelle`, `ifm.TesoreriaCelleStorico` |
| Registro dei caricamenti | `ifm.DatiCaricamenti` |

Il cruscotto legge i dati da `/admin/api/ifm/dati/<tabella>`: senza accesso al back office mostra solo
il pulsante **Accedi**. Nel repository e nel sito **non ci sono più file CSV** (`IFM/data/` è esclusa
da Git e dalla pubblicazione, e il sito non la serve).

**Aggiornare i dati** (per esempio dopo una nuova versione del file Excel): si preparano i file
`<tabella>.csv` con le colonne di `SCHEMA.md` in una cartella del server, di solito
`C:\TariffeIt\config\ifm-dati`, e si lancia

```
C:\TariffeIt\importer\TariffeIt.Importer.exe ifm-dati --cartella C:\TariffeIt\config\ifm-dati
```

Si caricano solo i file presenti (`--tabelle fidi,voci` per sceglierli). Se un valore non è valido non
cambia nulla e il comando elenca riga e colonna da correggere. Al primo aggiornamento `installa.ps1`
copia da solo i CSV della versione installata in `config\ifm-dati` e li carica nelle tabelle vuote.

## Pubblicazione

Il cruscotto si pubblica insieme al portale con `deploy/installa.ps1` e si apre su `https://tariffe.vip/IFM/`.

Struttura:

```
IFM/
  index.html            pagina del cruscotto
  config.js             titolo e fonti dati (di base: le tabelle dello schema ifm)
  assets/               stile, motore di calcolo, interfaccia, libreria grafici (ECharts, locale)
  SCHEMA.md             documentazione delle tabelle
```

Note:
- In locale senza database: `dotnet run --project src/TariffeIt.Web -- --Dati:Sorgente=json --Dati:CartellaJson=../../dati-iniziali --Ifm:CartellaDati=<cartella con i CSV>`
  (la cartella dei CSV va tenuta fuori dal repository), poi accesso al back office e `/admin/ifm`.

## Collegare le fonti dati esterne

Di base ogni tabella arriva dal database. In `config.js` se ne può collegare una a un'altra sorgente:

```js
sources: {
  costi_mensili:   { type: 'gsheet', sheetId: 'ID_DEL_FOGLIO', sheet: 'costi_mensili' },
  fidi:            { type: 'api', url: 'https://…/api/fidi', path: 'rows' },
  fornitori:       { type: 'supabase', url: 'https://xxxx.supabase.co', key: 'ANON_KEY', table: 'fornitori' },
}
```

- **Google Sheets**: un foglio per tabella, prima riga = nomi colonna; condividi come "chiunque abbia il link può visualizzare".
- **API REST / JSON**: deve restituire un array di oggetti con i nomi colonna (o un oggetto da cui estrarlo con `path`).
- **Supabase**: tabelle Postgres con gli stessi nomi colonna, lettura consentita alla chiave anon.

Nella pagina **Fonti dati** si vedono stato, righe e avvisi di ogni tabella, si possono scaricare
i dati attuali in CSV (come modello per `ifm-dati`) e caricare un CSV di prova, che resta solo nel
browser di chi lo carica.

## Finanziamenti: piano con interessi e quota capitale, aggiornamento da Excel

La pagina **Finanziamenti** mostra il piano di ogni contratto, rata per rata e per anno, con interessi,
quota capitale e debito residuo. Dove c'è il piano della banca (colonne `quota_interessi` e
`quota_capitale` della tabella `rate_finanziamenti`) valgono quei valori ("Piano banca"); dove manca
il cruscotto li stima: interessi = residuo × tasso / 12, capitale = rata − interessi ("Stima").

Dalla stessa pagina:
1. **Scarica il modello Excel**: fogli *Finanziamenti* (un contratto per riga, colonne come `finanziamenti`),
   *Rate* (mese, id_finanziamento, rata, quota_interessi, quota_capitale) e *Istruzioni*, già riempiti con i dati attuali.
2. **Carica l'Excel compilato**: il cruscotto mostra le differenze per contratto (nuovo, modificato, invariato,
   campi cambiati, rate cambiate) senza salvare.
3. **Conferma e salva**: i contratti del file si aggiornano o si aggiungono (per `id`), gli altri restano come sono.
   Le rate di un contratto si sostituiscono solo se il foglio *Rate* ne contiene almeno una. Interessi + capitale
   devono dare la rata (scarto massimo 5 centesimi); se un valore non va bene non si salva nulla.
   Il file può avere intestazioni con maiuscole, accenti e spazi (es. «Periodicità rata in mesi»), formule
   (si legge il valore calcolato, es. `fine_mutuo`) e mesi delle rate in qualsiasi giorno (31/01 vale gennaio).
   Le colonne `periodicita_rata_in_mesi`, `quota_interessi` e `quota_capitale` possono mancare: per i contratti
   già presenti resta il valore attuale.

API (accesso del back office): `GET /admin/api/ifm/finanziamenti/modello`, `POST /admin/api/ifm/finanziamenti/excel?conferma=0|1`
con il file .xlsx nel corpo (massimo 10 MB). Il caricamento resta registrato in `ifm.DatiCaricamenti` (file e utente).

## Cosa c'è nel cruscotto

Panoramica · Cash flow e liquidità · Rating e scorecard · Scenari e regole di ingaggio ·
Conto economico e valore aggiunto · Costi · Entrate · Debito, fidi, bond 1 M e shock BCE ·
Finanziamenti (piano e Excel) · Fiscale · Strategia di rimborso · Tesoreria giornaliera (griglia modificabile) · Operazioni e analisi di cassa · Analisi prospettica · Fornitori · Patrimonio immobiliare · Fonti dati.

Gli scenari (shock su entrate, uscite, tassi, regole per voce, parametri, bond) si salvano nel
browser e si esportano/importano in JSON.

## Operazioni pianificate e analisi prospettica

Nella pagina **Operazioni e analisi di cassa** si inseriscono le operazioni che si intende compiere
(pagamenti, incassi, nuovi finanziamenti, rimborsi anticipati), anche ripetute per più mesi.
Un'operazione può essere *in più* rispetto alle previsioni oppure *sostituire* l'importo previsto
di una voce del piano in quel mese. La pagina **Analisi prospettica** confronta, sui prossimi due
mesi e sugli anni del piano, saldo di cassa giornaliero, cash flow, liquidità, debito, PFN e rating
con le previsioni generali.

Sul portale tariffe.it le operazioni si salvano nel **database** (schema SQL `ifm`, tabella
`ifm.OperazioniPianificate`, separata dalle tabelle del comparatore): serve l'accesso al back office,
il cruscotto mostra il pulsante "Accedi e salva nel database". Ogni riga registra chi l'ha creata o
modificata; le eliminazioni sono logiche. Senza accesso (o se il cruscotto è pubblicato altrove come
sito statico) le operazioni restano nel browser e si possono esportare in CSV per la tabella
`operazioni_pianificate` (vedi `SCHEMA.md`). In `config.js`, `archivioOperazioni: null` disattiva il database.

## Tesoreria giornaliera (griglia simil Excel)

La pagina **Tesoreria giornaliera** mostra la tesoreria giornaliera come una griglia: una riga per
ogni voce del mese di dicembre 2026 del foglio *Pianificazione AFC Evolution* (uscite core, altre
uscite, entrate, scarichi e anticipi per banca, rettifiche) e una colonna per ogni giorno lavorativo.
Le celle da oggi a +3 mesi sono evidenziate e si modificano come in Excel (frecce, Invio, Tab, Canc,
formule semplici come `=1200+350`, incolla di un blocco copiato da Excel). Ogni modifica ricalcola
totali, saldo di cassa, utilizzo e castelletti per banca e mostra lo scostamento dalla previsione.

- Righe: tabella `tesoreria_righe`; previsione giorno per riga: tabella `tesoreria_previsione`
  (novembre 2026 – gennaio 2027, quadra con l'Excel su saldo di cassa e castelletti per banca).
- I giorni oltre l'ultimo previsto usano come modello il giorno lavorativo corrispondente di
  dicembre 2026 (intestazione *mod. dic*). Febbraio 2027 nel foglio è un modello a quote i cui totali
  non coincidono con le righe, per questo non è stato importato.
- Le modifiche si salvano con **Salva nel database** (tabelle `ifm.TesoreriaCelle` e
  `ifm.TesoreriaCelleStorico`, API `/admin/api/ifm/tesoreria` con l'accesso al back office) e restano
  visibili a tutti a ogni accesso. Senza accesso si salvano nel browser. In `config.js`,
  `archivioTesoreria: null` disattiva il database.
