/*
 * IFM · Cruscotto Active Network — configurazione
 * ------------------------------------------------
 * I dati di base del cruscotto stanno nelle tabelle dello schema "ifm" del database del portale
 * (database/10_ifm.sql) e si leggono da /admin/api/ifm/dati/<tabella>, solo con l'accesso del back office.
 * Non ci sono più file CSV nel sito né nel repository: per aggiornarli si usa l'importatore
 *   TariffeIt.Importer ifm-dati --cartella C:\TariffeIt\config\ifm-dati [--tabelle fidi,voci]
 * con i file <tabella>.csv estratti dal file Excel (formato in SCHEMA.md).
 *
 * Una tabella si può ancora collegare a un'altra sorgente (vedi SCHEMA.md), aggiungendola in "sources":
 *   json      { type: 'json', url: 'https://…/costi.json', path: 'data.items' }
 *   gsheet    { type: 'gsheet', sheetId: '1AbC…', sheet: 'costi_mensili' }  (foglio condiviso "chiunque abbia il link")
 *   api       { type: 'api', url: 'https://…/api/costi', path: 'rows' }
 * Mai chiavi o token in questo file: è pubblico.
 */
(function () {
  var tabelleDb = ['voci', 'costi_mensili', 'entrate_mensili', 'debito_mensile', 'finanziamenti', 'rate_finanziamenti', 'fidi',
    'erario_debito_2026', 'parametri', 'parametri_annui', 'strategia_piano', 'strategia_voci', 'tesoreria_giornaliera',
    'tesoreria_righe', 'tesoreria_previsione', 'fornitori', 'immobili'];
  var sources = {
    // le operazioni pianificate arrivano già dal database con la pagina Tesoreria (ifm.OperazioniPianificate)
    operazioni_pianificate: { type: 'inline', data: [] },
  };
  tabelleDb.forEach(function (t) { sources[t] = { type: 'ifm', url: '../admin/api/ifm/dati/' + t, fallback: false }; });

  window.IFM_CONFIG = {
    appTitle: 'Active Network',
    appSubtitle: 'Pianificazione strategico-finanziaria',
    basePath: '',
    sources: sources,
  };
})();
