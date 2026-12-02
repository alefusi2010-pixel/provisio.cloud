# Previsio (previsio.cloud)

Piattaforma unica di Active Network per la finanza aziendale:

- **IFM** – cruscotto finanziario previsionale (tesoreria, finanziamenti, piano 2027–2030), su `/ifm`.
- **BERP** – gestionale contabile (prima nota, fatture, IVA, scadenzario, banche, finanziamenti, cespiti), su `/berp`.

Un solo accesso per entrambi. .NET 10, SQL Server con Dapper, pubblicato su IIS del VPS OVH.

I dati restano nel database: schema `ifm` (le tabelle già esistenti del cruscotto, condivise con tariffe.it e mai
spostate), schema `berp` e schema `previsio` (utenti e registro). Gli script in `database/` sono idempotenti:
creano solo ciò che manca e non cancellano mai nulla.
