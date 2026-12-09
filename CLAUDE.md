# Previsio (previsio.cloud)

Unione di IFM (cruscotto finanziario previsionale) e BERP (contabilità generale) in un solo sito ASP.NET Core (.NET 10)
su IIS, VPS Windows OVH, database SQL Server Express `Previsio` con gli schemi `previsio`, `ifm`, `berp`.

## Regole che non si discutono
- **Mai cancellare tabelle o dati.** Gli script in `database/` sono idempotenti: `IF OBJECT_ID(...) IS NULL CREATE TABLE`,
  seed solo `IF NOT EXISTS`. Niente DROP, TRUNCATE o DELETE: lo controllano `db-init` (si rifiuta di eseguirli) e le verifiche.
- **Backup prima di ogni modifica allo schema**: `Previsio.Importer backup` (COPY_ONLY). `deploy/aggiorna.ps1` lo fa da solo.
- **Nessun dato o segreto nel repository**: i dati estratti da BERP stanno sul server in `C:\Previsio\config\berp-dati`,
  la configurazione in `C:\Previsio\config\appsettings.Production.json`. La CI blocca file .csv, .bak, appsettings.Production, file > 2 MB.
- Deploy, DNS e Cloudflare solo con l'OK di paolo.
- Testi per l'utente in italiano.

## Struttura
- `ifm/`: frontend statico di IFM (copiato da tariffe-it/IFM, senza `data/`). API in `src/Previsio.Web/IfmApi.cs` sotto `/admin/api/ifm`, JSON camelCase.
- `berp/`: build del frontend React di BERP. `assets/berp-app.js` è il bundle originale con una sola modifica:
  all'avvio non carica più il mock con i dati di esempio ma chiama subito il server (`xx();`). Poi: nome visibile "Previsio" al posto di "BERP" (logo, login, testi) e pulsante "Previsio Ai" sotto Data connector che porta a `/ifm/` (stile in `berp.css`, classe `bottone-previsio-ai`). Nella pagina Bilancio c'è la scheda "Sezioni contrapposte" (funzioni `pvSc*` nel bundle, stili `.sc-*`, API `BerpSezioniContrapposte.cs`). Quando si modifica il bundle o il CSS, cambiare `?v=` in `berp/index.html`, altrimenti i browser tengono la versione vecchia. Chiama `/api/...` con `X-BERP: 1`.
- `src/Previsio.Web/Berp/*.cs`: le API di BERP ricostruite. Le colonne SQL hanno lo stesso nome dei campi JSON (camelCase),
  le strutture annidate sono colonne JSON (`rate`, `righe`, `mappa`...). `BerpScritture.Scritture.ScriviAsync` scrive in prima nota dentro una transazione.
- News fiscali: tabelle `previsio.News`, `previsio.NewsFonti` (feed RSS, modificabili nel DB), `previsio.NewsAggiornamenti` (`database/30_news.sql`).
  Logica in `src/Previsio.Core/News` (lettura feed, punteggio e "impatto sul software" per parole chiave in `ClassificatoreNews`, scelta delle 6 del box,
  max 2 per fonte). Gira ogni notte alle 2:30 con l'operazione pianificata "Previsio - news fiscali" (`Previsio.Importer news`, registrata da `deploy/aggiorna.ps1`)
  e a mano con "Aggiorna ora" (ADMIN). API `/api/news/*` in `src/Previsio.Web/NewsApi.cs`; nel bundle `pvNewsBox` (box sotto l'assistente nel Cruscotto) e
  `pvNewsArchivio` (pagina `/archivio-news`: archivio con ricerca, scheda "Impatto sul software", fonti), stili `.nw-*`. Le notizie non si cancellano mai.
- Diario Ruffini su `/RUFFINI` (interrogazioni e verifiche del 3° liceo scientifico, per paolo): **pubblico, senza accesso, anche il back office** (scelta di paolo).
  Frontend statico in `ruffini/` (`index.html` + `app.js`, cambiare `?v=` quando cambia `app.js`), API `/RUFFINI/api/*` in `src/Previsio.Web/Ruffini/`
  (scritture solo dalla stessa origine), tabelle nello schema `ruffini` (`database/40_ruffini.sql`), scansioni salvate nel database.
  Claude (SDK `Anthropic`, modello `claude-opus-5-5`, chiave `Ruffini:ChiaveApi` o `Assistente:ChiaveApi` nella configurazione del server) trascrive le scansioni,
  prepara 30 domande per materiale e corregge i test da 20 in background; con 60% o meno il test va ripetuto. "Elimina" imposta `eliminato = 1`.
- `src/Previsio.Web/Accesso.cs`: login a cookie, ruoli ADMIN / CONTABILE / LETTURA, utenti in `previsio.Utenti`.
- `src/Previsio.Importer`: `backup`, `db-init`, `utente`, `berp-dati`, `ifm-copia`, `ifm-dati`, `incassi`, `news`, `prospetto-dati`.
  `incassi --file … --simulazione [--banca …] [--banca-carte …] [--conto-cassa …]` (logica in `src/Previsio.Core/Berp/IncassiFatture.cs`) abbina un CSV di fatture pagate alle fatture attive e scrive un report: il comando fa solo la simulazione.
  La stessa simulazione è nella pagina `/incassi` (ADMIN, CONTABILE; `src/Previsio.Web/IncassiApi.cs`): il browser manda il CSV compresso gzip, il report si scarica da `/api/incassi/report/{id}`.
  Dalla stessa pagina, dopo la simulazione, «Registra in prima nota» (con conferma) scrive gli incassi in background: una registrazione IN/INC per banca e giorno
  (Banca dare, Clienti avere per fattura), salda le scadenze aperte e annota ogni fattura in `berp.IncassiImportati`, che impedisce di incassarla due volte.
  «Già incassata» = scadenze saldate o fattura in `IncassiImportati`; il campo `incasso` delle fatture del CRM non conta.
  Gli incassi già in prima nota fuori dall'import (Clienti in avere, banca/cassa in dare, senza IVA: `IncassiFatture.PrecedentiAsync`) si possono stornare
  dalla stessa pagina, per causale e origine, con conferma (`IncassiApi.StornaIncassoAsync`, alla stessa data): si storna solo la parte incassi
  (righe Clienti in avere e banca/cassa in dare per lo stesso importo; rimborsi a clienti, fornitori, giroconti ecc. restano), le altre righe dei riepiloghi bancari del vecchio BERP restano. Lo storno è limitato, per conto banca/cassa e mese,
  a quanto rimette il CSV della simulazione (`IncassiFatture.Pianifica`, quote salvate nel `.json` della simulazione): incassi di fatture di altri anni e righe escluse restano;
  con la casella «Storno totale» (`totale`, quote null) si storna tutta la parte incassi clienti. Mai cancellarli.
- Esercizi storici (`/importa-esercizio`, solo ADMIN, `src/Previsio.Web/EsercizioStoricoApi.cs`, logica in `src/Previsio.Core/Berp/EsercizioStorico.cs`):
  upload di un file JSON (anche `.json.gz`) con un esercizio passato del giornale Sysdat, preparato con `strumenti/import-sysdat/previsio_esercizio.py` (formato `previsio-esercizio-1`).
  Prima la simulazione (caricamento completo in transazione, poi annullato), poi «Registra» con conferma dell'anno. Aggiunge solo conti, voci CEE, causali e registri che mancano;
  scrive registrazioni e righe, registro IVA storico, prima nota di tesoreria (`PrimaNotaStorico`), liquidazioni, fatture ricevute e stock/variazioni dei finanziamenti già esistenti.
  Rifiuta il file se l'esercizio ha già registrazioni, registro IVA, prima nota o liquidazioni, o se gli id del file sono già usati: non cancella e non modifica niente. L'esercizio nasce chiuso (`stato = 'C'`).
  Finanziamenti: il file porta l'anagrafica di tutti quelli movimentati nell'anno (`finanziamenti.anagrafica`, anche gli estinti con `attivo = false`); quelli che mancano
  in `berp.Finanziamenti` (stesso codice) si creano, gli esistenti non si toccano. Con la casella «solo finanziamenti» (`soloFinanziamenti=true`, `CompletaFinanziamentiAsync`)
  si completano i finanziamenti di un esercizio già caricato: crea i mancanti e aggiunge stock e variazioni dell'anno solo a quelli che per l'anno non ne hanno.
- Dettaglio fatture passive (`/dettaglio-fatture-passive`, menu Fatturazione sotto «Fatture passive SDI»): upload di fatture fornitori XML FatturaPA, .p7m (anche base64) e .zip, anche più file e lotti.
  Lettura in `src/Previsio.Core/Berp/FatturaPA.cs` (p7m estratto con `System.Formats.Asn1`), API in `src/Previsio.Web/Berp/BerpDettaglioFatture.cs`,
  tabelle `berp.FattureFornitori` (+ `Righe`, `Riepiloghi`, `Pagamenti`). Chiave: fornitore + tipo + numero + data, una fattura già caricata si salta.
  L'abbinamento con `berp.FatturePassive` (numero, data, P.IVA con o senza paese) fa vedere le righe anche nella scheda di «Fatture passive SDI» (`dettaglio` in `GET /fatture-passive/{id}`, `pvFpDettaglio` nel bundle).
  Nel bundle: `pvDettFp`, `pvFf*`. Il frontend usa l'HashRouter: la pagina è `/berp/#/dettaglio-fatture-passive`.
- Prospetto finanziario 2027–2030 su `/prospetto_finanziario` (link nella home): flussi di cassa per voce (incassi, uscite operative, gestione straordinaria)
  proiettati anno per anno, solo dopo l'accesso (anche la pagina). Pagina statica in `prospetto_finanziario/index.html` (calcolo nel browser, funzione `calc()`), API `/api/prospetto/*` in
  `src/Previsio.Web/ProspettoApi.cs` (lettura per tutti, salvataggio ADMIN/CONTABILE, `POST /api/prospetto/importa` solo ADMIN), logica e accesso ai dati in
  `src/Previsio.Core/Prospetto/ProspettoFinanziario.cs` (`Calcola` deve restare uguale a `calc()`), tabelle nello schema `prospetto` (`database/50_prospetto.sql`:
  `Voci`, `Scenari`, `Ipotesi`, `IpotesiSezioni`; scenari Base, Prudente, Espansione). Voce `ric` = anno prima × (1 + (% voce + % sezione)/100), `punt` = importo
  dell'anno o 0, `agg` = somma delle figlie; un importo fisso sostituisce la %. I valori delle voci sono dati aziendali e non stanno nel repository:
  si caricano con il file `prospetto-dati.json` dalla pagina (ADMIN) o con `Previsio.Importer prospetto-dati --file …`. Le ipotesi tolte restano come righe NULL.
  Due pulsanti affiancati, «Business plan finanziario» (cassa, incassi e pagamenti per voce, debiti e DSCR) e «Business plan economico» (conto economico, rendiconto indiretto, stato patrimoniale, indicatori):
  `GET /api/prospetto/business-plan?tipo=finanziario|economico&scenarioId=…[&annoBilancio=…]` genera il PDF (PDFsharp-MigraDoc, `src/Previsio.Core/Prospetto/BusinessPlan.cs` per il modello,
  `BusinessPlanPdf.cs` per l'impaginazione). Bilancio di partenza = ultimo esercizio con ricavi nella contabilità BERP (`BerpContabilita.VociCeeAsync`, schema CEE);
  conto economico proiettato con gli indici delle voci del prospetto, liquidità degli anni di piano dal rendiconto finanziario indiretto (lo stato patrimoniale quadra),
  confronto con la cassa del prospetto e tra tutti gli scenari salvati. Nome azienda da `Prospetto:Azienda` (predefinito «Active Network»). Usa le ipotesi salvate, non le modifiche in pagina.
  Al clic la pagina chiede la destinazione (`#bpDlg`): visualizza ora, salva in locale (`showSaveFilePicker`), invia a interni, invia alla banca. `destinatario=interno|banca&banca=…`:
  interno = tutto il dettaglio (appendici A voci di cassa con base e ipotesi, B bilancio di partenza; `Piano.basiDettaglio`); banca = intestato alla banca, punti di forza
  (`BusinessPlan.PuntiDiForza`, solo affermazioni vere sui numeri), senza dettaglio per voce, coerenza, scenari e appendici, ma con i rischi finanziari rilevanti.
  Entrambi hanno «Evoluzione del merito creditizio (stime)» (`BusinessPlan.Merito`: Altman Z'' con classe equivalente, griglia bancaria 1–5, segnali del Codice della crisi; mai presentati come rating ufficiali).
  Invio: `POST /api/prospetto/business-plan/invia` (Scrittura) con SMTP da `Posta:*` (`src/Previsio.Web/Posta.cs`, configurazione in LEGGIMI.md); `GET /api/prospetto/posta` dice se è configurato.
  Bilancio di partenza (sezione in fondo alla pagina): le macrocategorie CEE dell'anno prima del prospetto (2026) si inseriscono a mano, costi positivi,
  e stanno in `prospetto.BilancioManuale` (`database/51_bilancio_partenza.sql`); `prospetto.BilancioPartenza.fonte` dice se i PDF usano i valori manuali
  o la contabilità (`GET/PUT /api/prospetto/bilancio`, logica in `src/Previsio.Core/Prospetto/BilancioPartenza.cs`, elenco `Macro` = le voci che legge `BusinessPlan.Calcola`).
  Ordine: fonte «contabilita» con l'esercizio presente → contabilità; poi valori manuali; poi l'ultimo esercizio chiuso della contabilità.
  Analisi di rating (pulsante «Analisi di rating» sopra il bilancio di partenza, blocco `#rat`, `POST /api/prospetto/rating` per tutti gli utenti con accesso, logica in `src/Previsio.Core/Prospetto/AnalisiRating.cs`): sui valori del bilancio di partenza in pagina (anche non salvati) calcola Altman Z'' (con `BusinessPlan.Merito`) e Z', griglia bancaria, indicatori del Codice della crisi (PN negativo, DSCR annuo stimato con le rate IFM dell'anno + interessi c/c e SBF della base, poi i 5 indici di settore CNDCEC 2019 con le soglie di `AnalisiRating.Settori`, predefinito servizi alle imprese; allerta se tutti e 5 oltre soglia quando manca il DSCR) e indici di bilancio. Passivo a breve = fornitori, fatture da ricevere, altri debiti, ratei, quota capitale mutui dell'anno dopo da IFM e scoperto. Sempre «stime», mai rating ufficiali.
  Archivio ipotesi di bilancio e rating (blocco `#ratArchD` sotto il pulsante, `GET/POST /api/prospetto/rating/archivio`, `GET …/{id}`, `POST …/{id}/ripristina` (scrittura), `src/Previsio.Core/Prospetto/ArchivioRating.cs`, tabelle `prospetto.ArchivioBilanci` e `prospetto.ArchivioRipristini`, `database/59_archivio_rating.sql`): «Salva nell'archivio» dopo l'analisi salva una riga nuova con valori del bilancio (anche non salvati), collegamenti effettivi della Base 2026, settore e analisi in JSON; nome = `ArchivioRating.Nome` (score Z'' di Altman, classe, anno, descrizione, data). «Richiama» riscrive bilancio di partenza (fonte manuale) e Base 2026 con l'ipotesi, dopo aver archiviato in automatico lo stato attuale se nessuna ipotesi coincide (`Impronta`); «in uso ora» = impronta uguale allo stato salvato. Nulla si cancella.
  Debiti divisi nel bilancio di partenza: finanziari in `SPP.FBB` (bancari a breve), `SPP.FQB` (quota a breve dei mutui), `SPP.FML` (mutui oltre 12 mesi) più `SPP.D.4` (altri finanziari o totale non diviso); tributari in `SPP.TRB` (a breve), `SPP.TCR` (crediti tributari fruibili a breve, sempre negativi: `Completa` gira un positivo) e `SPP.TRL` (oltre l'esercizio), `SPP.D.12` = altri debiti. I crediti tributari si tolgono anche dall'attivo (crediti) in `Quadratura`, `quad()`, `BusinessPlan` e `AnalisiRating`; nel business plan i finanziari divisi entrano nei debiti finanziari, i tributari negli altri debiti. Il rating usa banche a breve + quota a breve dei mutui come debito finanziario a breve quando inseriti (altrimenti la stima da IFM e scoperto).
  Imposte del bilancio di partenza: riga «Riduzione imposte» (`CE.RID`, `BilancioPartenza.RiduzioneImposte`, segno 0, in euro, non entra direttamente nell'utile); con la riga imposte (`CE.E.20`) vuota valgono 30% del risultato prima delle imposte meno la riduzione, mai sotto zero (`BilancioPartenza.Completa`/`ImposteProposte`, uguale a `impProp()` nella pagina). Nel cruscotto la voce `RIDIMP` «Riduzione imposte» (uscite operative, puntuale, euro per anno, positivo = minori imposte; `database/58_riduzione_imposte.sql` la aggiunge) si toglie dalle imposte del business plan; l'aliquota di piano è quella del bilancio al lordo della riduzione. `ERA` sono le imposte pregresse rateizzate: resta com'è.
  Leasing: sempre in % dalla base 2026 (`ProspettoFinanziario.SoloPercentuale`, `SOLO_PCT` in `calc()`): gli importi fissi della voce `LEASING` non valgono e non si salvano.
  Differenziale delle fatture da emettere: riga sotto i ricavi del bilancio di partenza, `CE.A.1.DFE` (`BilancioPartenza.DifferenzialeFde`, fine anno − fine anno prima); «Ricavi delle vendite» = fatturato. Il codice inizia con `CE.A.1.` apposta: le somme per prefisso (business plan, utile, imposte) lo contano nei ricavi, mentre le basi di cassa usano solo `CE.A.1` (fatturato + IVA); non si può collegare a una voce di cassa. `DaContabilita` lo separa dai ricavi.
  Differenziale dei ratei e risconti attivi: riga sotto «Altri ricavi» del bilancio di partenza, `CE.A.5.DRR` (`BilancioPartenza.DifferenzialeRatei`, ratei e risconti attivi di fine anno − fine anno prima, negativo se calano): entra nel valore della produzione, nell'utile, nelle imposte proposte e nel rating, non nelle basi di cassa (`BilancioPartenza.NonCollegabili`) né negli anni di piano (gli altri ricavi proiettati lo escludono). La riga SP «Ratei e risconti attivi» resta lo stock di fine anno. Simmetrica per i passivi: `CE.B.14.DRP` (`BilancioPartenza.DifferenzialeRateiPassivi`, sotto «Oneri diversi di gestione», costo positivo se aumentano): riduce utile, imposte proposte ed EBITDA del rating, esclusa da basi di cassa e anni di piano (gli oneri diversi proiettati lo escludono).
  Fatture da emettere e da ricevere: macrocategorie proprie `SPA.CFE` e `SPP.DFR` (`BilancioPartenza.FattureDaEmettere/FattureDaRicevere`), da inserire a mano (dalla contabilità valgono 0); nel business plan sono righe dello stato patrimoniale, proiettate con l'indice dei ricavi e di acquisti + servizi, ed entrano nel circolante e negli indicatori. Il prospetto di cassa non cambia (il 2027 parte già dai ricavi 2026 + IVA). I nuovi codici non devono iniziare con un codice CEE seguito da «.» (le somme `S` per prefisso li conterebbero due volte).
  Voci bancarie: `RATA` = rate dei mutui con gli interessi inclusi; `INT_CC` e `INT_SBF` (interessi su c/c e anticipi SBF) vanno negli oneri finanziari del business plan (la loro base si toglie dagli interessi del bilancio, il resto sono gli interessi dei mutui, proporzionali al debito); `COMM` (competenze e commissioni bancarie) tra i servizi; il DSCR conta rate + interessi c/c e SBF. Senza queste voci il calcolo resta quello di prima.
  Mutui da IFM: se `ifm.Finanziamenti`/`ifm.RateFinanziamenti` hanno dati, il business plan prende interessi e quota capitale dei mutui anno per anno dal piano di IFM (`src/Previsio.Core/Prospetto/MutuiIfm.cs`, stessa logica di engine.js: piano della banca dove c'è, altrimenti residuo × tasso / 12); senza dati resta la stima proporzionale al debito.
  Rate dei mutui da IFM in tutti gli scenari: `ProspettoApi.DatiAsync` legge il totale annuo delle rate di `ifm.RateFinanziamenti` (`MutuiIfm.RatePerAnnoAsync`) in `DatiProspetto.rateMutui`; negli anni che IFM copre la voce `RATA` vale −totale, prima di % e importi fissi (in `calc()` con `rateMutui` da `GET /api/prospetto`, la cella mostra «da IFM»). Si aggiorna da sola quando cambia il piano in IFM; i nuovi mutui vanno inseriti in IFM.
  Scoperto di c/c (`prospetto.Scenari.fidoCC`, `database/55_fido.sql`, campo in fondo alla tabella della pagina): con un valore > 0 la voce `INT_CC` senza importo fisso vale il valore calcolato × utilizzo, utilizzo = 1 − (cassa inizio anno − cassa iniziale) / fido tra 0 e 1 (in `calc()` e in `Calcola`, identici). Il file `prospetto-dati.json` può portare `fidoCC` (scritto solo dove manca) e `variazioni` % proposte (es. INT_SBF −30% l'anno, solo dove la voce e l'anno non hanno ipotesi).
  Se la contabilità ha anche l'esercizio prima (es. 2025 accanto al 2026 inserito a mano), i PDF lo mostrano come colonna in più (`BusinessPlan.ConPrecedente`, `Piano.storici` = colonne di consuntivo; nel PDF `k1` = prima colonna di piano).
  Base 2026 delle voci di cassa (sezione «Base 2026», `GET/PUT /api/prospetto/basi`, `src/Previsio.Core/Prospetto/BasiCassa.cs`, tabella `prospetto.VociBase`, `database/53_basi_cassa.sql`):
  ogni voce ricorrente si collega a una macrocategoria CE del bilancio di partenza con la sua IVA (senza righe salvate valgono i collegamenti di `BasiCassa.Proposto`);
  l'importo 2026 inserito a mano ha sempre la precedenza (scelta di paolo); se manca,   base = macrocategoria × (1 + IVA) × quota (peso di `valoreBase` tra le voci della stessa macrocategoria), incassi +, uscite −; senza macrocategoria `importo2026` o `valoreBase`.
  Il primo anno (2027) = base × (1 + % voce + % sezione) o importo fisso; le puntuali restano `valoreBase`. `ProspettoApi.DatiAsync` aggiunge le basi a `DatiProspetto.basi`,
  la pagina le riceve in `basi` da `GET /api/prospetto` (`baseDi()` in `calc()`). Il «Salva» in alto salva anche le modifiche pendenti della sezione «Base 2026» (`window.pvBasi`); le % di sezione valgono dal primo anno (2027) compreso. Con bilancio 2026 e basi, il business plan misura la crescita dal 2026.
  Le sezioni in fondo («Andamento reale», «Base 2026», «Collegamento con IFM») sono `<details class="apri">` chiuse all'apertura della pagina.
  Andamento reale (sezione sopra «Base 2026», `GET/PUT /api/prospetto/consuntivi`, `src/Previsio.Core/Prospetto/Consuntivi.cs`, tabella `prospetto.Consuntivi`, `database/54_consuntivi.sql`):
  per una data dell'anno si scrivono gli importi effettivi per voce dal 1° gennaio (IVA inclusa, positivi per incassi e uscite, con il segno per gli straordinari);
  la pagina (`renderRea()` nel blocco principale, usa `calc()`) li confronta con il target dell'anno dello scenario in pagina: % raggiunta e atteso lineare alla data. Un importo tolto resta come riga NULL.
  Si possono salvare anche rilevazioni dell'anno prima del prospetto (2026, `MovimentiBanca.AnniRilevazione`): lì il target è la base della voce (`baseDi()`).
  Movimenti bancari (`src/Previsio.Core/Prospetto/MovimentiBanca.cs`, `database/56_movimenti_banca.sql`): lo script esterno Import-Movimenti.ps1 manda ogni mattina
  a `POST /api/prospetto/movimenti/invio` (senza accesso, header `X-Chiave` = `Prospetto:ChiaveMovimenti`, esente dal controllo di origine in `Program.cs`) gli importi
  giorno per giorno e per TipoInterno (entrate, uscite positive) in `prospetto.MovimentiGiorno` (chiave data + tipo: un giorno rimandato sostituisce il precedente, i tipi spariti vanno a zero;
  lo script rimanda gli ultimi 40 giorni). Per ogni anno toccato i totali dal 1° gennaio all'ultimo giorno con movimenti passano da `Abbina` alle voci (collegamento in `prospetto.CollegamentiMovimenti`, altrimenti voce con lo stesso codice,
  `GI` e `SBF` esclusi, `SPEDIZIONI`→`SPEDIZ`, `COMP`→`COMM`, poi voce trovata per nome con le regole di `MovimentiBanca.PerNome`: ANT-IRIS→IRIS, VITUMA, ANT-WHS→Anticipi canoni WHS, INT-WHS→integrative, ANT-SDD→Anticipi ordinari, ANT-MANUALI→Manuali, ZAL, INT-IRIS→Integrativa IRIS, SDD e SDD-DETRATTI→Incassi SDD ordinari, PDR-RIMBORSI→Rimborsi, ENO→Bonifici, ALT→Gestione, FO HW); le voci di incasso con valore negativo (rettifiche: insoluti, rimborsi, `MovimentiBanca.Rettifica`) ricevono uscite − entrate positive e nella pagina si sottraggono dai totali (`sg()` in `renderRea`) e e si salvano in `prospetto.Consuntivi` alla data di quel giorno, con `aggiornatoDa = 'import movimenti'`; ogni invio resta in `prospetto.InviiMovimenti`.
  Abbinamenti nella stessa sezione (`GET/PUT /api/prospetto/movimenti`, blocco `#mov`): al salvataggio l'ultima rilevazione si ricalcola.
  Collegamento con IFM (sezione in fondo alla pagina, `GET/PUT /api/prospetto/ifm`): ogni voce di IFM si abbina a una voce del prospetto (`prospetto.CollegamentiIfm`,
  attivazione e scenario in `prospetto.CollegamentoIfm`, `database/52_collegamento_ifm.sql`). Se attivo, `/admin/api/ifm/dati/entrate_mensili|costi_mensili`
  restituisce gli anni del prospetto riscalati sul totale annuo del prospetto con la stagionalità di IFM (`CollegamentoIfm.Applica`); le tabelle `ifm.*` non cambiano.
- `strumenti/import-sysdat/`: script Python che leggono il giornale Sysdat (export `.xlsx` o stampa PDF, `giornale_pdf.py`) e preparano il file per «Importa esercizio» (`previsio_esercizio.py`) e gli script SQL dell'installazione BERP. Girano fuori dal sito; nessun dato nella cartella (`.gitignore`), istruzioni in `strumenti/import-sysdat/LEGGIMI.md`. La CI controlla la sintassi.
- Accesso: le chiavi dei cookie stanno in `C:\Previsio\config\chiavi-accesso` (creata e autorizzata per il pool da `deploy/aggiorna.ps1`), così un aggiornamento non fa scadere le sessioni. Nel prospetto un 401 durante un salvataggio non ricarica la pagina: `pvScaduto()` mostra un avviso con il link per rifare l'accesso in un'altra scheda (`accesso-fatto.html`), poi si salva di nuovo.
- `tests/Previsio.Verifiche`: verifiche senza database (`dotnet run --project tests/Previsio.Verifiche`).

## Comandi
```
dotnet build Previsio.slnx
dotnet run --project tests/Previsio.Verifiche
ConnectionStrings__Previsio="..." dotnet run --project src/Previsio.Web
```
Per controllare che ogni chiamata del frontend BERP abbia la sua rotta: confronta le chiamate `M.get/post/put/del` in
`berp/assets/berp-app.js` con le `Map*` in `src/Previsio.Web`.
