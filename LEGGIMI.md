# Previsio: installazione su previsio.cloud

Previsio mette insieme il cruscotto finanziario IFM (`/ifm`) e la contabilità BERP (`/berp`) con un solo login.
Gira sullo stesso VPS OVH di tariffe.vip, con un sito IIS e un database propri. tariffe.vip non viene toccato:
le tabelle IFM vengono **copiate** dal database di tariffe, mai spostate o cancellate.

## Prima installazione (sul VPS, PowerShell come Amministratore)
1. Clona il repository, ad esempio in `C:\Previsio\sorgente`.
2. Copia i dati estratti da BERP (archivio `berp-dati-*.tar.gz`, non è nel repository) in `C:\Previsio\config\berp-dati\`.
3. Lancia:
   ```
   Set-ExecutionPolicy -Scope Process Bypass -Force
   .\deploy\installa.ps1
   ```
   Lo script, in ordine: controlla .NET 10 e SQL Server, crea la configurazione, compila e lancia le verifiche,
   **fa il backup** dei database `Previsio` (se c'è) e `Tariffe`, crea solo le tabelle mancanti, carica i dati BERP
   nelle tabelle vuote, copia le tabelle IFM da tariffe, crea il sito IIS `previsio.cloud` e chiede il primo utente amministratore.
4. Controllo: `https://previsio.cloud/salute` deve rispondere `{"stato":"ok"}`.

## Cloudflare
Il DNS di previsio.cloud punta già al VPS. Senza certificato sul server usa la modalità SSL «Flexible»;
per «Full (strict)» crea un Origin Certificate in Cloudflare, importalo nel certificato del computer (LocalMachine\My) e rilancia `installa.ps1`.

## Comandi utili dell'importatore (`C:\Previsio\importer\Previsio.Importer.exe`)
| Comando | Cosa fa |
|---|---|
| `backup [--altri Tariffe]` | backup COPY_ONLY verificato in `C:\Previsio\backup` |
| `db-init` | crea le tabelle mancanti (rifiuta script con DROP/TRUNCATE) |
| `utente --username x --ruolo ADMIN\|CONTABILE\|LETTURA` | crea o aggiorna un utente (password al prompt) |
| `utente --elenco` / `utente --username x --disattiva` | elenco / disattivazione |
| `berp-dati --cartella … [--simulazione]` | carica i dati BERP solo nelle tabelle vuote, tutto o niente |
| `ifm-copia [--simulazione]` | copia lo schema `ifm` dal database di tariffe, solo nelle tabelle vuote |

## Pubblicazione automatica
Dopo ogni merge su `main` il workflow «Pubblicazione» lancia `deploy/aggiorna.ps1` sul VPS: compila, verifica,
fa il backup, crea le tabelle mancanti e ripubblica il sito. Se qualcosa non va il sito resta alla versione di prima.

Attivazione, una volta sola dopo `installa.ps1` (PowerShell come Amministratore):
```
Set-ExecutionPolicy -Scope Process Bypass -Force
C:\Previsio\sorgente\deploy\registra-runner.ps1
```
Lo script chiede il codice di registrazione che GitHub mostra in provisio.cloud → Settings → Actions → Runners →
New self-hosted runner (la stringa dopo `--token`). Installa un secondo servizio in `C:\actions-runner-previsio`
con etichetta `previsio-vps`; il runner di tariffe-it non viene toccato.

## Esercizi passati del giornale Sysdat (`https://previsio.cloud/importa-esercizio`)
Solo per gli amministratori. Si carica il file dell'esercizio (`previsio-esercizio-<anno>.json.gz`, preparato con gli strumenti in `strumenti/import-sysdat` dal libro giornale di Sysdat, istruzioni nel loro LEGGIMI):
la simulazione fa tutti i controlli e il caricamento completo e poi lo annulla; se il riepilogo va bene, «Registra l'esercizio» lo scrive davvero.
Si aggiungono solo i conti, le causali e i registri che mancano; un esercizio già presente non viene ricaricato e non si cancella niente.
Il file contiene dati aziendali: non va nel repository.

## Diario Ruffini (`https://previsio.cloud/RUFFINI`)
Calendario di interrogazioni e verifiche, pagine da studiare e test di 20 domande corretti da Claude. Si apre senza utente e password,
back office compreso. Le tabelle (schema `ruffini`) le crea `db-init` alla pubblicazione. Per domande e correzioni serve la chiave di Claude
nella configurazione del server, `C:\Previsio\config\appsettings.Production.json`:
```
"Ruffini": { "ChiaveApi": "sk-ant-..." }
```
Se c'è già `Assistente:ChiaveApi`, il diario usa quella. Dopo aver aggiunto la chiave riavvia il pool `Previsio` in IIS.
In alternativa, senza entrare nel server: salva la chiave come segreto `ANTHROPIC_API_KEY` in GitHub (provisio.cloud → Settings →
Secrets and variables → Actions) e rilancia il workflow «Pubblicazione»: `aggiorna.ps1` la scrive nella configurazione (con una copia di sicurezza) e riavvia il sito.

## Invio per posta dei business plan
Dal prospetto finanziario i business plan si possono inviare per posta a interni o alla banca. Serve un account SMTP
nella configurazione del server, `C:\Previsio\config\appsettings.Production.json` (mai nel repository):
```
"Posta": { "Host": "smtp.esempio.it", "Porta": 587, "Ssl": true, "Utente": "utente", "Password": "...", "Mittente": "amministrazione@esempio.it", "NomeMittente": "Active Network" }
```
Porta 587 con STARTTLS (la porta 465 con SSL implicito non è supportata). Dopo la modifica riavvia il pool `Previsio` in IIS.
Senza questa sezione la pagina permette solo di visualizzare o salvare il PDF.
In alternativa, senza entrare nel server: in GitHub (provisio.cloud → Settings → Secrets and variables → Actions) crea i segreti
`POSTA_HOST`, `POSTA_MITTENTE`, `POSTA_PASSWORD` (e se servono `POSTA_UTENTE`, se diverso dal mittente, e `POSTA_PORTA`), poi rilancia il workflow «Pubblicazione»:
`aggiorna.ps1` scrive la sezione `Posta` (con una copia di sicurezza) e riavvia il sito. Microsoft 365: `smtp.office365.com`; Google Workspace: `smtp.gmail.com`
con una password per le app; Aruba: `smtps.aruba.it` (porta 587 se disponibile, la 465 non è supportata).

## Movimenti bancari nell'Andamento reale del prospetto
Lo script `Import-Movimenti.ps1` (import giornaliero dei movimenti bancari, fuori da questo repository) dopo l'import manda a
`POST /api/prospetto/movimenti/invio` gli importi giorno per giorno e per tipo di movimento (un giorno rimandato sostituisce il precedente);
Previsio somma i giorni dal 1° gennaio, li abbina alle voci del prospetto e salva la rilevazione dell'ultimo giorno nell'«Andamento reale» (abbinamenti modificabili nella stessa sezione). Serve una chiave di almeno 32 caratteri,
uguale nello script (file `chiave-previsio.txt` accanto allo script) e nella configurazione del server, `C:\Previsio\config\appsettings.Production.json`:
```
"Prospetto": { "ChiaveMovimenti": "..." }
```
Dopo la modifica riavvia il pool `Previsio` in IIS. In alternativa, senza entrare nel server: crea il segreto GitHub `CHIAVE_MOVIMENTI`
(provisio.cloud → Settings → Secrets and variables → Actions) e rilancia il workflow «Pubblicazione». Senza chiave l'invio è rifiutato.

## Cosa non è ancora attivo
Invio delle fatture allo SDI e import dei file XML, import automatico dal CRM, file LIPE, distinte SDD,
contabilizzazione automatica di ammortamenti e ratei/risconti, assistente AI. BERP lo dice con un messaggio chiaro
quando si prova a usarli; i dati esistenti (fatture fornitori 2026, fatture CRM, registri 2025) sono già caricati.
