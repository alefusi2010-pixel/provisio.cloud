# Schema delle tabelle

Il cruscotto legge 18 tabelle. Le 17 tabelle di dati stanno nel database del portale, schema `ifm` (`database/10_ifm.sql`: `voci` → `ifm.Voci`, `costi_mensili` → `ifm.CostiMensili` e così via, con le stesse colonne più `riga` per l'ordine); le operazioni pianificate stanno in `ifm.OperazioniPianificate`. Si caricano con `TariffeIt.Importer ifm-dati --cartella <cartella>`, che legge i file `<tabella>.csv` descritti qui sotto. In `config.js` una tabella si può collegare anche a JSON, Google Sheets o API REST. Le intestazioni di colonna devono avere esattamente questi nomi; l'ordine non conta. Numeri con virgola o punto decimale e date `AAAA-MM-GG` o `GG/MM/AAAA` sono accettati.

Tipi: `month` = primo giorno del mese (es. `2027-01-01`), `date` = giorno, `number`, `text`, `enum:a|b` = uno dei valori elencati.

## voci

**Anagrafica voci.** Catalogo delle voci di entrata e uscita con classificazione, IVA e regola di proiezione (Regole di ingaggio).

File da caricare: `voci.csv` · chiave: `voce`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `voce` | text | sì | Nome univoco della voce (deve coincidere con costi_mensili / entrate_mensili) |
| `tipo` | enum:uscita / entrata | sì | Direzione del flusso |
| `macrocategoria` | text | sì | Raggruppamento per i grafici (es. Fornitori telecom, Finanza, Erario e oneri) |
| `core` | enum:si / no | sì | Concorre alle "uscite core" (fornitori telecom) |
| `in_valore_aggiunto` | enum:si / no | sì | Costo esterno operativo incluso nel valore aggiunto |
| `aliquota_iva` | number | sì | Aliquota IVA per lo scorporo (0,22 = 22%) |
| `quota_iva_recuperabile` | number | sì | Quota di IVA detraibile (1 = 100%, auto 0,4) |
| `personale` | enum:si / no | no | Costo del personale (stipendi, compensi) |
| `regola` | enum:tabella / lineare / composto / fisso / perc_entrate | sì | Regola di proiezione: tabella = solo dati; lineare = base + parametro × mesi; composto = base × (1+parametro)^mesi; perc_entrate = parametro × entrate del mese |
| `base_nov26` | number | no | Valore base al mese di baseline |
| `parametro` | number | no | Incremento €/mese, tasso mensile o percentuale |
| `minimo` | number | no | Valore minimo mensile |

## costi_mensili

**Uscite mensili per voce.** Piano mensile delle uscite (foglio Dettaglio costi), formato lungo: una riga per mese e voce.

File da caricare: `costi_mensili.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `mese` | month | sì | Primo giorno del mese, es. 2027-01-01 |
| `voce` | text | sì | Voce di uscita |
| `importo` | number | sì | Importo IVA inclusa, positivo = uscita |

## entrate_mensili

**Entrate mensili per categoria.** Flussi in ingresso attesi per categoria (foglio trend Flussi in ingresso), formato lungo.

File da caricare: `entrate_mensili.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `mese` | month | sì | Primo giorno del mese |
| `voce` | text | sì | Categoria di incasso |
| `importo` | number | sì | Importo IVA inclusa |

## debito_mensile

**Debito M/L e servizio del debito.** Debito residuo M/L, utilizzo castelletti e servizio del debito per mese (colonne I, J, M dei fogli 2027-2030).

File da caricare: `debito_mensile.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `mese` | month | sì | Primo giorno del mese |
| `debito_ml` | number | sì | Debito residuo M/L a fine mese |
| `utilizzo_castelletti` | number | sì | Utilizzo linee autoliquidanti |
| `servizio_debito` | number | sì | Rate pagate nel mese (capitale + interessi) |

## finanziamenti

**Finanziamenti.** Anagrafica dei contratti di finanziamento (foglio Evoluzione finanziamenti).

File da caricare: `finanziamenti.csv` · chiave: `id`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `id` | text | sì | Codice interno, es. Fin.4 |
| `banca` | text | sì | Istituto |
| `contratto` | text | sì | Numero contratto |
| `data_stipula` | date | no | Data stipula |
| `importo` | number | sì | Importo erogato |
| `tasso_annuo` | number | sì | Tasso annuo applicato (0,05 = 5%) |
| `indicizzazione` | text | no | Euribor 1M/6M o Fisso |
| `tipo_tasso` | enum:variabile / fisso/da contratto | sì | Soggetto allo shock BCE se variabile |
| `n_rate` | text | no | Numero rate |
| `periodicita_rata_in_mesi` | number | no | Periodicità della rata in mesi (1 mensile, 3 trimestrale, 6 semestrale) |
| `scadenza_rata` | text | no | Giorno di addebito |
| `natura` | text | no | Chirografario, ipotecario, agevolato… |
| `debito_residuo` | number | sì | Debito residuo alla data_residuo |
| `data_residuo` | date | sì | Data di riferimento del residuo |
| `fine_mutuo` | text | no | Scadenza finale |

## rate_finanziamenti

**Piano rate finanziamenti.** Rate mensili programmate per contratto.

File da caricare: `rate_finanziamenti.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `mese` | month | sì | Mese della rata |
| `id_finanziamento` | text | sì | Riferimento a finanziamenti.id |
| `rata` | number | sì | Importo della rata |
| `quota_interessi` | number | no | Quota interessi della rata (piano della banca); vuota = stimata dal residuo e dal tasso |
| `quota_capitale` | number | no | Quota capitale della rata (piano della banca); vuota = rata − interessi stimati |

## fidi

**Linee di credito (fidi).** Affidamenti autoliquidanti, a revoca e crediti di firma (foglio Situazione FIDI).

File da caricare: `fidi.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `categoria` | text | sì | Autoliquidante · A revoca · Crediti di firma |
| `forma_tecnica` | text | sì | Anticipo SBF, scoperto di c/c… |
| `banca` | text | sì | Istituto |
| `accordato` | number | sì | Importo accordato |
| `utilizzato` | number | sì | Importo utilizzato |
| `garanzia` | text | no | Tipo garanzia |
| `importo_garanzia` | number | no | Importo garanzia |

## erario_debito_2026

**Debito erariale 2026.** Debito erariale non ancora rateizzato (avviso bonario 72 rate).

File da caricare: `erario_debito_2026.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `componente` | text | sì | IVA, IRES + IRAP |
| `periodo` | text | sì | Trimestre o anno |
| `importo` | number | sì | Importo |
| `stato` | text | no | Stato |

## parametri

**Parametri del modello.** Soglie, aliquote, pesi della scorecard e ipotesi generali.

File da caricare: `parametri.csv` · chiave: `chiave`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `chiave` | text | sì | Nome del parametro |
| `valore` | text | sì | Valore (numero o data) |
| `descrizione` | text | no | Significato |

## parametri_annui

**Parametri fiscali annui.** Aliquote, crediti R&S, interessi e quote per anno.

File da caricare: `parametri_annui.csv` · chiave: `anno`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `anno` | number | sì | Anno |
| `aliquota_fiscale` | number | sì | IRES+IRAP complessiva |
| `credito_rs` | number | sì | Credito d’imposta R&S |
| `f24_figurativo_personale` | number | sì | Oneri F24 figurativi del personale |
| `interessi_mutui` | number | sì | Interessi su mutui |
| `interessi_leasing` | number | sì | Interessi leasing |
| `interessi_deducibili_extra` | number | sì | Altri interessi dedotti dalla base imponibile |
| `quota_saldo_corrente_iva` | number | sì | Quota IVA coperta da ERARIO SALDO CORRENTE |

## strategia_piano

**Strategia di riduzione del debito.** Cuscinetto minimo e rimborsi anticipati per anno (foglio strategia finanziaria).

File da caricare: `strategia_piano.csv` · chiave: `anno`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `anno` | number | sì | Anno |
| `liquidita_esercizio` | number | sì | Liquidità generata nell’esercizio |
| `cuscinetto_minimo` | number | sì | Liquidità minima da preservare |
| `rimborso_tributario` | number | sì | Rimborso tributario anticipato |
| `rimborso_bancario` | number | sì | Rimborso bancario anticipato |
| `rateizzazioni_incluse` | number | sì | Rateizzazioni/proroghe già nei flussi |
| `rate_ml_ordinarie` | number | sì | Rate M/L ordinarie |
| `azione` | text | no | Azione raccomandata |

## strategia_voci

**Fonti e impieghi annui.** Quadro sintetico fonti/impieghi per anno (foglio strategia finanziaria).

File da caricare: `strategia_voci.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `anno` | number | sì | Anno |
| `voce` | text | sì | Voce |
| `importo` | number | sì | Positivo = fonte, negativo = impiego |
| `natura` | enum:fonte / impiego | sì | Natura |

## operazioni_pianificate

**Operazioni pianificate.** Operazioni che si intende compiere (pagamenti, incassi, finanziamenti, rimborsi) da confrontare con le previsioni. Si inseriscono anche dalla pagina Tesoreria; questa tabella serve a condividerle.

File da caricare: `operazioni_pianificate.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `id` | text | no | Codice univoco dell’operazione |
| `data` | date | sì | Giorno previsto |
| `descrizione` | text | sì | Descrizione libera |
| `tipo` | enum:uscita / entrata / finanziamento / rimborso | sì | uscita/entrata = pagamento o incasso; finanziamento = nuovo debito incassato; rimborso = rimborso anticipato di debito |
| `importo` | number | sì | Importo positivo, IVA inclusa |
| `voce` | text | no | Voce del piano collegata (facoltativa, come in voci.voce) |
| `natura` | enum:aggiuntiva / rettifica | no | aggiuntiva = in più rispetto alle previsioni; rettifica = sostituisce l’importo previsto della voce in quel mese |
| `ripetizioni` | number | no | Numero di mesi consecutivi (1 = una tantum) |
| `note` | text | no | Note |

## tesoreria_giornaliera

**Tesoreria giornaliera.** Movimenti giornalieri pianificati (foglio Pianificazione AFC Evolution).

File da caricare: `tesoreria_giornaliera.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `data` | date | sì | Giorno |
| `sezione` | enum:Uscite / Entrate / Saldo / Utilizzo castelletto / Castelletto / Scarichi castelletto | sì | Sezione del prospetto |
| `voce` | text | sì | Voce o banca |
| `importo` | number | sì | Importo |

## tesoreria_righe

**Righe della griglia di tesoreria.** Righe della tesoreria giornaliera modificabile, sul modello del mese di dicembre 2026 del foglio Pianificazione AFC Evolution. Le righe con anticipo = si passano dal castelletto.

File da caricare: `tesoreria_righe.csv` · chiave: `codice`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `codice` | text | sì | Codice univoco della riga (minuscole, cifre e _) |
| `etichetta` | text | sì | Nome mostrato nella griglia |
| `sezione` | enum:uscite_core / uscite_altre / entrate / scarichi / utilizzo / rettifica | sì | uscite_core/uscite_altre/entrate = flussi di cassa; scarichi = castelletto liberato; utilizzo = anticipi presentati sulla banca; rettifica = allineamento di saldo o castelletto |
| `banca` | text | no | Banca per scarichi, utilizzi e rettifiche (CASSA, ATTESA = non attribuito) |
| `anticipo` | enum:si / no | no | si = l’entrata è un anticipo e usa il castelletto |
| `ordine` | number | no | Ordine di visualizzazione |

## tesoreria_previsione

**Previsione giornaliera per riga.** Importi previsti giorno per riga della griglia (Pianificazione AFC Evolution). I codici apertura_cassa e apertura_<banca> danno saldo e castelletti prima del primo giorno. I giorni dopo l’ultimo previsto usano dicembre 2026 come modello.

File da caricare: `tesoreria_previsione.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `data` | date | sì | Giorno |
| `codice` | text | sì | Codice riga (tesoreria_righe.codice) o apertura_* |
| `importo` | number | sì | Importo previsto |

## fornitori

**Situazione fornitori.** Esposizione verso i fornitori (foglio situazione fornitori).

File da caricare: `fornitori.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `ragione_sociale` | text | sì | Fornitore |
| `codice` | text | no | Codice conto |
| `saldo` | number | sì | Saldo contabile (negativo = debito) |
| `saldo_rettificato` | number | sì | Saldo rettificato |
| `saldo_prospettico` | number | sì | Saldo prospettico |
| `pagamenti_non_registrati` | number | sì | Pagamenti non registrati |
| `pagamenti_da_effettuare` | number | sì | Pagamenti ancora da effettuare |
| `note_credito_da_ricevere` | number | sì | Note di credito attese |
| `fatture_in_arrivo` | number | sì | Fatture che arriveranno |
| `note` | text | no | Note |

## immobili

**Patrimonio immobiliare.** Immobili in proprietà o leasing (foglio SITUAZIONE IMMOBILI).

File da caricare: `immobili.csv`

| Colonna | Tipo | Obbl. | Descrizione |
|---|---|---|---|
| `tipo` | text | sì | Tipologia |
| `indirizzo` | text | sì | Indirizzo |
| `comune` | text | sì | Comune |
| `mq` | number | sì | Superficie |
| `valore_commerciale` | number | sì | Valore commerciale |
| `titolo` | text | sì | Proprietà o leasing |
| `gravami` | text | no | Gravami |

