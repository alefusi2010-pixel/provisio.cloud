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
- `src/Previsio.Web/Accesso.cs`: login a cookie, ruoli ADMIN / CONTABILE / LETTURA, utenti in `previsio.Utenti`.
- `src/Previsio.Importer`: `backup`, `db-init`, `utente`, `berp-dati`, `ifm-copia`, `ifm-dati`.
- `tests/Previsio.Verifiche`: verifiche senza database (`dotnet run --project tests/Previsio.Verifiche`).

## Comandi
```
dotnet build Previsio.slnx
dotnet run --project tests/Previsio.Verifiche
ConnectionStrings__Previsio="..." dotnet run --project src/Previsio.Web
```
Per controllare che ogni chiamata del frontend BERP abbia la sua rotta: confronta le chiamate `M.get/post/put/del` in
`berp/assets/berp-app.js` con le `Map*` in `src/Previsio.Web`.
