/* IFM · Strato dati configurabile
 * Ogni tabella del modello ha uno schema documentato e una "sorgente" configurata in config.js.
 * Connettori: ifm (tabelle dello schema ifm del portale) · csv · json · gsheet (Google Sheets) · api (REST JSON) · supabase · inline.
 * Se una sorgente esterna non risponde si usa il seed (dati del file Excel) indicato in "fallback".
 */
(function (root) {
  'use strict';

  const T = (name, label, description, columns, opts) => Object.assign({ name, label, description, columns }, opts || {});
  const C = (name, type, description, required) => ({ name, type, description, required: required !== false });

  /** Schema delle tabelle esterne. type: date (AAAA-MM-GG) · month (AAAA-MM-01) · number · text · enum */
  const SCHEMA = [
    T('voci', 'Anagrafica voci', 'Catalogo delle voci di entrata e uscita con classificazione, IVA e regola di proiezione (Regole di ingaggio).', [
      C('voce', 'text', 'Nome univoco della voce (deve coincidere con costi_mensili / entrate_mensili)'),
      C('tipo', 'enum:uscita|entrata', 'Direzione del flusso'),
      C('macrocategoria', 'text', 'Raggruppamento per i grafici (es. Fornitori telecom, Finanza, Erario e oneri)'),
      C('core', 'enum:si|no', 'Concorre alle "uscite core" (fornitori telecom)'),
      C('in_valore_aggiunto', 'enum:si|no', 'Costo esterno operativo incluso nel valore aggiunto'),
      C('aliquota_iva', 'number', 'Aliquota IVA per lo scorporo (0,22 = 22%)'),
      C('quota_iva_recuperabile', 'number', 'Quota di IVA detraibile (1 = 100%, auto 0,4)'),
      C('personale', 'enum:si|no', 'Costo del personale (stipendi, compensi)', false),
      C('regola', 'enum:tabella|lineare|composto|fisso|perc_entrate', 'Regola di proiezione: tabella = solo dati; lineare = base + parametro × mesi; composto = base × (1+parametro)^mesi; perc_entrate = parametro × entrate del mese'),
      C('base_nov26', 'number', 'Valore base al mese di baseline', false),
      C('parametro', 'number', 'Incremento €/mese, tasso mensile o percentuale', false),
      C('minimo', 'number', 'Valore minimo mensile', false),
    ], { key: 'voce' }),
    T('costi_mensili', 'Uscite mensili per voce', 'Piano mensile delle uscite (foglio Dettaglio costi), formato lungo: una riga per mese e voce.', [
      C('mese', 'month', 'Primo giorno del mese, es. 2027-01-01'), C('voce', 'text', 'Voce di uscita'), C('importo', 'number', 'Importo IVA inclusa, positivo = uscita'),
    ]),
    T('entrate_mensili', 'Entrate mensili per categoria', 'Flussi in ingresso attesi per categoria (foglio trend Flussi in ingresso), formato lungo.', [
      C('mese', 'month', 'Primo giorno del mese'), C('voce', 'text', 'Categoria di incasso'), C('importo', 'number', 'Importo IVA inclusa'),
    ]),
    T('debito_mensile', 'Debito M/L e servizio del debito', 'Debito residuo M/L, utilizzo castelletti e servizio del debito per mese (colonne I, J, M dei fogli 2027-2030).', [
      C('mese', 'month', 'Primo giorno del mese'), C('debito_ml', 'number', 'Debito residuo M/L a fine mese'), C('utilizzo_castelletti', 'number', 'Utilizzo linee autoliquidanti'), C('servizio_debito', 'number', 'Rate pagate nel mese (capitale + interessi)'),
    ]),
    T('finanziamenti', 'Finanziamenti', 'Anagrafica dei contratti di finanziamento (foglio Evoluzione finanziamenti).', [
      C('id', 'text', 'Codice interno, es. Fin.4'), C('banca', 'text', 'Istituto'), C('contratto', 'text', 'Numero contratto'), C('data_stipula', 'date', 'Data stipula', false),
      C('importo', 'number', 'Importo erogato'), C('tasso_annuo', 'number', 'Tasso annuo applicato (0,05 = 5%)'), C('indicizzazione', 'text', 'Euribor 1M/6M o Fisso', false),
      C('tipo_tasso', 'enum:variabile|fisso/da contratto', 'Soggetto allo shock BCE se variabile'), C('n_rate', 'text', 'Numero rate', false), C('periodicita_rata_in_mesi', 'number', 'Periodicità della rata in mesi (1 mensile, 3 trimestrale, 6 semestrale)', false), C('scadenza_rata', 'text', 'Giorno di addebito', false),
      C('natura', 'text', 'Chirografario, ipotecario, agevolato…', false), C('debito_residuo', 'number', 'Debito residuo alla data_residuo'), C('data_residuo', 'date', 'Data di riferimento del residuo'), C('fine_mutuo', 'text', 'Scadenza finale', false),
    ], { key: 'id' }),
    T('rate_finanziamenti', 'Piano rate finanziamenti', 'Rate mensili programmate per contratto.', [
      C('mese', 'month', 'Mese della rata'), C('id_finanziamento', 'text', 'Riferimento a finanziamenti.id'), C('rata', 'number', 'Importo della rata'),
      C('quota_interessi', 'number', 'Quota interessi della rata (piano della banca); vuota = stimata dal residuo e dal tasso', false), C('quota_capitale', 'number', 'Quota capitale della rata (piano della banca); vuota = rata − interessi stimati', false),
    ]),
    T('fidi', 'Linee di credito (fidi)', 'Affidamenti autoliquidanti, a revoca e crediti di firma (foglio Situazione FIDI).', [
      C('categoria', 'text', 'Autoliquidante · A revoca · Crediti di firma'), C('forma_tecnica', 'text', 'Anticipo SBF, scoperto di c/c…'), C('banca', 'text', 'Istituto'),
      C('accordato', 'number', 'Importo accordato'), C('utilizzato', 'number', 'Importo utilizzato'), C('garanzia', 'text', 'Tipo garanzia', false), C('importo_garanzia', 'number', 'Importo garanzia', false),
    ]),
    T('erario_debito_2026', 'Debito erariale 2026', 'Debito erariale non ancora rateizzato (avviso bonario 72 rate).', [
      C('componente', 'text', 'IVA, IRES + IRAP'), C('periodo', 'text', 'Trimestre o anno'), C('importo', 'number', 'Importo'), C('stato', 'text', 'Stato', false),
    ]),
    T('parametri', 'Parametri del modello', 'Soglie, aliquote, pesi della scorecard e ipotesi generali.', [
      C('chiave', 'text', 'Nome del parametro'), C('valore', 'text', 'Valore (numero o data)'), C('descrizione', 'text', 'Significato', false),
    ], { key: 'chiave' }),
    T('parametri_annui', 'Parametri fiscali annui', 'Aliquote, crediti R&S, interessi e quote per anno.', [
      C('anno', 'number', 'Anno'), C('aliquota_fiscale', 'number', 'IRES+IRAP complessiva'), C('credito_rs', 'number', 'Credito d’imposta R&S'), C('f24_figurativo_personale', 'number', 'Oneri F24 figurativi del personale'),
      C('interessi_mutui', 'number', 'Interessi su mutui'), C('interessi_leasing', 'number', 'Interessi leasing'), C('interessi_deducibili_extra', 'number', 'Altri interessi dedotti dalla base imponibile'), C('quota_saldo_corrente_iva', 'number', 'Quota IVA coperta da ERARIO SALDO CORRENTE'),
    ], { key: 'anno' }),
    T('strategia_piano', 'Strategia di riduzione del debito', 'Cuscinetto minimo e rimborsi anticipati per anno (foglio strategia finanziaria).', [
      C('anno', 'number', 'Anno'), C('liquidita_esercizio', 'number', 'Liquidità generata nell’esercizio'), C('cuscinetto_minimo', 'number', 'Liquidità minima da preservare'),
      C('rimborso_tributario', 'number', 'Rimborso tributario anticipato'), C('rimborso_bancario', 'number', 'Rimborso bancario anticipato'), C('rateizzazioni_incluse', 'number', 'Rateizzazioni/proroghe già nei flussi'),
      C('rate_ml_ordinarie', 'number', 'Rate M/L ordinarie'), C('azione', 'text', 'Azione raccomandata', false),
    ], { key: 'anno' }),
    T('strategia_voci', 'Fonti e impieghi annui', 'Quadro sintetico fonti/impieghi per anno (foglio strategia finanziaria).', [
      C('anno', 'number', 'Anno'), C('voce', 'text', 'Voce'), C('importo', 'number', 'Positivo = fonte, negativo = impiego'), C('natura', 'enum:fonte|impiego', 'Natura'),
    ]),
    T('operazioni_pianificate', 'Operazioni pianificate', 'Operazioni che si intende compiere (pagamenti, incassi, finanziamenti, rimborsi) da confrontare con le previsioni. Si inseriscono anche dalla pagina Tesoreria; questa tabella serve a condividerle.', [
      C('id', 'text', 'Codice univoco dell’operazione', false), C('data', 'date', 'Giorno previsto'), C('descrizione', 'text', 'Descrizione libera'),
      C('tipo', 'enum:uscita|entrata|finanziamento|rimborso', 'uscita/entrata = pagamento o incasso; finanziamento = nuovo debito incassato; rimborso = rimborso anticipato di debito'),
      C('importo', 'number', 'Importo positivo, IVA inclusa'), C('voce', 'text', 'Voce del piano collegata (facoltativa, come in voci.voce)', false),
      C('natura', 'enum:aggiuntiva|rettifica', 'aggiuntiva = in più rispetto alle previsioni; rettifica = sostituisce l’importo previsto della voce in quel mese', false),
      C('ripetizioni', 'number', 'Numero di mesi consecutivi (1 = una tantum)', false), C('note', 'text', 'Note', false),
    ], { optional: true }),
    T('tesoreria_giornaliera', 'Tesoreria giornaliera', 'Movimenti giornalieri pianificati (foglio Pianificazione AFC Evolution).', [
      C('data', 'date', 'Giorno'), C('sezione', 'enum:Uscite|Entrate|Saldo|Utilizzo castelletto|Castelletto|Scarichi castelletto', 'Sezione del prospetto'), C('voce', 'text', 'Voce o banca'), C('importo', 'number', 'Importo'),
    ]),
    T('tesoreria_righe', 'Righe della griglia di tesoreria', 'Righe della tesoreria giornaliera modificabile, sul modello del mese di dicembre 2026 del foglio Pianificazione AFC Evolution. Le righe con anticipo = si passano dal castelletto.', [
      C('codice', 'text', 'Codice univoco della riga (minuscole, cifre e _)'), C('etichetta', 'text', 'Nome mostrato nella griglia'),
      C('sezione', 'enum:uscite_core|uscite_altre|entrate|scarichi|utilizzo|rettifica', 'uscite_core/uscite_altre/entrate = flussi di cassa; scarichi = castelletto liberato; utilizzo = anticipi presentati sulla banca; rettifica = allineamento di saldo o castelletto'),
      C('banca', 'text', 'Banca per scarichi, utilizzi e rettifiche (CASSA, ATTESA = non attribuito)', false), C('anticipo', 'enum:si|no', 'si = l’entrata è un anticipo e usa il castelletto', false), C('ordine', 'number', 'Ordine di visualizzazione', false),
    ], { optional: true, key: 'codice' }),
    T('tesoreria_previsione', 'Previsione giornaliera per riga', 'Importi previsti giorno per riga della griglia (Pianificazione AFC Evolution). I codici apertura_cassa e apertura_<banca> danno saldo e castelletti prima del primo giorno. I giorni dopo l’ultimo previsto usano dicembre 2026 come modello.', [
      C('data', 'date', 'Giorno'), C('codice', 'text', 'Codice riga (tesoreria_righe.codice) o apertura_*'), C('importo', 'number', 'Importo previsto'),
    ], { optional: true }),
    T('fornitori', 'Situazione fornitori', 'Esposizione verso i fornitori (foglio situazione fornitori).', [
      C('ragione_sociale', 'text', 'Fornitore'), C('codice', 'text', 'Codice conto', false), C('saldo', 'number', 'Saldo contabile (negativo = debito)'), C('saldo_rettificato', 'number', 'Saldo rettificato'),
      C('saldo_prospettico', 'number', 'Saldo prospettico'), C('pagamenti_non_registrati', 'number', 'Pagamenti non registrati'), C('pagamenti_da_effettuare', 'number', 'Pagamenti ancora da effettuare'),
      C('note_credito_da_ricevere', 'number', 'Note di credito attese'), C('fatture_in_arrivo', 'number', 'Fatture che arriveranno'), C('note', 'text', 'Note', false),
    ]),
    T('immobili', 'Patrimonio immobiliare', 'Immobili in proprietà o leasing (foglio SITUAZIONE IMMOBILI).', [
      C('tipo', 'text', 'Tipologia'), C('indirizzo', 'text', 'Indirizzo'), C('comune', 'text', 'Comune'), C('mq', 'number', 'Superficie'), C('valore_commerciale', 'number', 'Valore commerciale'), C('titolo', 'text', 'Proprietà o leasing'), C('gravami', 'text', 'Gravami', false),
    ]),
  ];

  // ---------------------------------------------------------------- CSV
  function parseCSV(text) {
    text = String(text || '').replace(/^﻿/, '');
    const first = text.split(/\r?\n/)[0] || '';
    const delim = (first.match(/;/g) || []).length > (first.match(/,/g) || []).length ? ';' : (first.includes('\t') ? '\t' : ',');
    const rows = []; let row = [], cell = '', q = false;
    for (let i = 0; i < text.length; i++) {
      const ch = text[i];
      if (q) { if (ch === '"') { if (text[i + 1] === '"') { cell += '"'; i++; } else q = false; } else cell += ch; continue; }
      if (ch === '"') q = true; else if (ch === delim) { row.push(cell); cell = ''; }
      else if (ch === '\n' || ch === '\r') { if (ch === '\r' && text[i + 1] === '\n') i++; row.push(cell); rows.push(row); row = []; cell = ''; }
      else cell += ch;
    }
    if (cell !== '' || row.length) { row.push(cell); rows.push(row); }
    const clean = rows.filter((r) => r.some((c) => c.trim() !== ''));
    if (!clean.length) return [];
    const head = clean[0].map((h) => h.trim().toLowerCase().replace(/\s+/g, '_'));
    return clean.slice(1).map((r) => { const o = {}; head.forEach((h, i) => (o[h] = (r[i] ?? '').trim())); return o; });
  }
  function toCSV(rows, columns) {
    const cols = columns || Object.keys(rows[0] || {});
    const esc = (v) => { const s = v == null ? '' : String(v); return /[",\n]/.test(s) ? '"' + s.replace(/"/g, '""') + '"' : s; };
    return [cols.join(','), ...rows.map((r) => cols.map((c) => esc(r[c])).join(','))].join('\n');
  }

  // Normalizzazione: numeri con virgola decimale italiana, date gg/mm/aaaa → ISO
  function normalize(table, rows) {
    const sch = SCHEMA.find((s) => s.name === table); if (!sch) return rows;
    return rows.map((r) => {
      const o = {};
      sch.columns.forEach((c) => {
        let v = r[c.name]; if (v === undefined) v = r[c.name.toLowerCase()];
        if (c.type === 'number' && typeof v === 'string') { const s = v.replace(/[€\s]/g, ''); v = /,\d{1,2}$/.test(s) || (s.includes('.') && s.includes(',')) ? s.replace(/\./g, '').replace(',', '.') : s; }
        if ((c.type === 'date' || c.type === 'month') && typeof v === 'string') { const m = v.match(/^(\d{1,2})[\/.-](\d{1,2})[\/.-](\d{4})$/); if (m) v = `${m[3]}-${m[2].padStart(2, '0')}-${m[1].padStart(2, '0')}`; if (c.type === 'month' && /^\d{4}-\d{2}/.test(v)) v = v.slice(0, 7) + '-01'; }
        o[c.name] = v ?? '';
      });
      for (const k in r) if (!(k in o)) o[k] = r[k];
      return o;
    });
  }
  function validate(table, rows) {
    const sch = SCHEMA.find((s) => s.name === table); const issues = [];
    if (!sch) return issues;
    if (!rows.length) issues.push('Tabella vuota');
    const present = new Set(Object.keys(rows[0] || {}));
    sch.columns.filter((c) => c.required && !present.has(c.name)).forEach((c) => issues.push(`Colonna mancante: ${c.name}`));
    let bad = 0;
    rows.slice(0, 5000).forEach((r) => sch.columns.forEach((c) => {
      const v = r[c.name]; if (v === '' || v == null) return;
      if (c.type === 'number' && !isFinite(+v)) bad++;
      if ((c.type === 'date' || c.type === 'month') && !/^\d{4}-\d{2}-\d{2}/.test(v)) bad++;
    }));
    if (bad) issues.push(`${bad} valori non conformi al tipo atteso`);
    return issues;
  }

  // ---------------------------------------------------------------- connettori
  const pick = (obj, path) => (path ? String(path).split('.').reduce((o, k) => (o == null ? o : o[k]), obj) : obj);
  function applyMap(rows, map) { if (!map) return rows; return rows.map((r) => { const o = {}; for (const k in map) o[k] = pick(r, map[k]); return o; }); }
  const resolve = (base, url) => (/^(https?:)?\/\//.test(url) || url.startsWith('/') ? url : (base || '') + url);

  const CONNECTORS = {
    async csv(src, ctx) { const r = await fetch(resolve(ctx.base, src.url), { cache: 'no-store' }); if (!r.ok) throw new Error(`HTTP ${r.status}`); return applyMap(parseCSV(await r.text()), src.map); },
    async json(src, ctx) { const r = await fetch(resolve(ctx.base, src.url), { cache: 'no-store', headers: src.headers || {} }); if (!r.ok) throw new Error(`HTTP ${r.status}`); return applyMap(pick(await r.json(), src.path) || [], src.map); },
    async gsheet(src) {
      const url = src.url || `https://docs.google.com/spreadsheets/d/${src.sheetId}/gviz/tq?tqx=out:csv&${src.gid != null ? 'gid=' + src.gid : 'sheet=' + encodeURIComponent(src.sheet || '')}`;
      const r = await fetch(url, { cache: 'no-store' }); if (!r.ok) throw new Error(`Google Sheets HTTP ${r.status} (il foglio deve essere condiviso "chiunque abbia il link" o pubblicato sul web)`);
      return applyMap(parseCSV(await r.text()), src.map);
    },
    async api(src) {
      const r = await fetch(src.url, { method: src.method || 'GET', headers: Object.assign({ Accept: 'application/json' }, src.headers || {}), body: src.body ? JSON.stringify(src.body) : undefined });
      if (!r.ok) throw new Error(`API HTTP ${r.status}`);
      const ct = r.headers.get('content-type') || '';
      return applyMap(ct.includes('csv') ? parseCSV(await r.text()) : pick(await r.json(), src.path) || [], src.map);
    },
    async supabase(src) {
      const r = await fetch(`${src.url.replace(/\/$/, '')}/rest/v1/${src.table}?select=${src.select || '*'}${src.query ? '&' + src.query : ''}`, { headers: { apikey: src.key, Authorization: `Bearer ${src.key}`, Range: '0-99999' } });
      if (!r.ok) throw new Error(`Supabase HTTP ${r.status}`); return applyMap(await r.json(), src.map);
    },
    async inline(src) { return typeof src.data === 'string' ? parseCSV(src.data) : src.data || []; },
    // tabelle dello schema ifm nel database del portale: servono l'accesso al back office (cookie su /admin)
    async ifm(src, ctx) {
      const r = await fetch(resolve(ctx.base, src.url), { credentials: 'same-origin', redirect: 'manual', cache: 'no-store', headers: { Accept: 'application/json' } });
      if (r.type === 'opaqueredirect' || r.status === 401 || r.status === 403 || (r.status >= 300 && r.status < 400)) { const e = new Error('serve l’accesso al back office'); e.accesso = true; throw e; }
      if (!r.ok) throw new Error(`HTTP ${r.status}`);
      return applyMap(pick(await r.json(), src.path || 'righe') || [], src.map);
    },
  };

  // override locali (CSV caricati dall'utente nel Data Hub)
  const LS = 'ifm.override.';
  const store = {
    get(t) { try { const v = localStorage.getItem(LS + t); return v ? JSON.parse(v) : null; } catch (e) { return null; } },
    set(t, rows, nome) { try { localStorage.setItem(LS + t, JSON.stringify({ rows, nome, quando: new Date().toISOString() })); return true; } catch (e) { return false; } },
    clear(t) { try { localStorage.removeItem(LS + t); } catch (e) { /* */ } },
  };

  async function loadAll(config, onProgress) {
    const base = config.basePath || '';
    const tables = {}, status = {}; let accesso = false;
    await Promise.all(SCHEMA.map(async (sch) => {
      const src = (config.sources || {})[sch.name] || { type: 'csv', url: `data/${sch.name}.csv` };
      const t0 = performance.now();
      const st = (status[sch.name] = { tabella: sch.name, sorgente: src.type, url: src.url || src.sheetId || src.table || '', righe: 0, stato: 'ok', messaggi: [], fallback: false, override: false });
      let rows;
      const ov = store.get(sch.name);
      if (ov) { rows = ov.rows; st.override = true; st.sorgente = 'file locale'; st.url = ov.nome; }
      else {
        try { rows = await (CONNECTORS[src.type] || CONNECTORS.csv)(src, { base }); }
        catch (e) {
          st.messaggi.push(`Sorgente non raggiungibile: ${e.message}`);
          if (e.accesso) accesso = true;
          // fallback: false = nessun file di riserva (i dati stanno solo nel database)
          const fb = src.fallback === false ? null : src.fallback || (src.type !== 'csv' ? `data/${sch.name}.csv` : null);
          if (fb) { try { rows = await CONNECTORS.csv({ url: fb }, { base }); st.fallback = true; st.messaggi.push('Usati i dati seed del file Excel'); } catch (e2) { rows = []; } }
          else rows = [];
        }
      }
      rows = normalize(sch.name, rows);
      const issues = sch.optional && !rows.length ? [] : validate(sch.name, rows);
      st.messaggi.push(...issues); st.righe = rows.length; st.ms = Math.round(performance.now() - t0);
      st.stato = !rows.length && !sch.optional ? 'errore' : st.fallback || issues.length ? 'avviso' : 'ok';
      tables[sch.name] = rows;
      onProgress && onProgress(st);
    }));
    return { tables, status, caricatoIl: new Date(), accesso };
  }

  root.IFMData = { SCHEMA, parseCSV, toCSV, normalize, validate, loadAll, store, CONNECTORS };
})(typeof window !== 'undefined' ? window : globalThis);
