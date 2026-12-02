using System.Text.Json;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Web.Berp;

/// <summary>
/// Import dal CRM (database WooowEcomm): configurazione delle sorgenti e registro. La lettura diretta del database del CRM
/// richiede una stringa di connessione dedicata (Berp:CrmConnectionString) e non è ancora attiva: le configurazioni si salvano.
/// </summary>
public static class BerpImport
{
    static readonly Dictionary<string, (string nome, string descrizione, bool obbligatorio)[]> Tracciati = new()
    {
        ["CLIENTI"] = [("ext_key", "Chiave univoca nel CRM (ID cliente/fornitore)", true), ("ragione_sociale", "Ragione sociale o nominativo", true), ("nome", "Nome (persone fisiche)", false), ("cognome", "Cognome (persone fisiche)", false), ("partita_iva", "Partita IVA", false), ("codice_fiscale", "Codice fiscale", false), ("indirizzo", "Indirizzo", false), ("cap", "CAP", false), ("comune", "Comune", false), ("provincia", "Provincia (sigla)", false), ("nazione", "Nazione (ISO, default IT)", false), ("email", "E-mail", false), ("pec", "PEC", false), ("codice_destinatario", "Codice destinatario SDI", false), ("iban", "IBAN (per addebito SDD)", false), ("mandato_sdd", "Identificativo mandato SDD", false), ("data_mandato", "Data sottoscrizione mandato", false), ("condizione_pagamento", "Codice condizione di pagamento BERP", false), ("split_payment", "Soggetto a split payment (1/0)", false), ("pubblica_amministrazione", "Pubblica amministrazione (1/0)", false)],
        ["FATTURE"] = [("ext_key", "Chiave univoca della fattura nel CRM", true), ("cliente_ext_key", "Chiave del cliente nel CRM", true), ("tipo_documento", "Tipo documento SDI (default TD01)", false), ("numero", "Numero fattura", true), ("data", "Data fattura", true), ("descrizione", "Descrizione della riga", false), ("codice_iva", "Codice IVA BERP (es. 22, N4)", false), ("aliquota", "Aliquota IVA %", false), ("imponibile", "Imponibile della riga", true), ("imposta", "Imposta (controllo di coerenza)", false), ("conto_ricavo", "Codice conto di ricavo", false), ("competenza_da", "Inizio periodo di competenza", false), ("competenza_a", "Fine periodo di competenza", false)],
        ["INCASSI"] = [("ext_key", "Chiave univoca dell'incasso", true), ("cliente_ext_key", "Chiave del cliente", true), ("fattura_ext_key", "Chiave della fattura incassata", false), ("data", "Data incasso", true), ("importo", "Importo incassato", true), ("banca", "Codice banca o IBAN", false), ("descrizione", "Descrizione", false)],
    };

    public static void Mappa(RouteGroupBuilder api, RouteGroupBuilder scrivi, RouteGroupBuilder admin)
    {
        api.MapGet("/import/sorgenti", async (Db db) => Results.Json(await B.Righe(db, "SELECT * FROM berp.SorgentiImport ORDER BY id", null, "mappa")));
        admin.MapPost("/import/sorgenti", (JsonElement s, Db db) => BerpTabelle.SalvaGenerico(db, "berp.SorgentiImport", s, B.I(s, "id")));
        api.MapGet("/import/log", async (Db db) => Results.Json(await B.Righe(db, "SELECT TOP (100) * FROM berp.ImportLog ORDER BY id DESC", null, "errori")));
        api.MapGet("/import/tracciati/{entita}", (string entita) =>
        {
            var e = entita.ToUpperInvariant() == "FORNITORI" ? "CLIENTI" : entita.ToUpperInvariant();
            return Tracciati.TryGetValue(e, out var t) ? Results.Json(t.Select(x => new { x.nome, x.descrizione, x.obbligatorio, tipo = 0 })) : Results.NotFound();
        });
        api.MapGet("/import/database", (IConfiguration cfg) => Results.Json(string.IsNullOrEmpty(cfg["Berp:CrmConnectionString"]) ? Array.Empty<string>() : new[] { "WooowEcomm" }));
        api.MapGet("/import/database/{nome}/oggetti", () => Results.Json(Array.Empty<object>()));
        api.MapGet("/import/database/{nome}/colonne", () => Results.Json(Array.Empty<object>()));
        api.MapGet("/import/sorgenti/{id:int}/anteprima", () => Results.Json(Array.Empty<object>()));
        scrivi.MapPost("/import/sorgenti/{id:int}/esegui", () => B.Errore("L'import automatico dal CRM non è ancora collegato su Previsio: serve l'accesso in lettura al database del CRM."));
    }
}
