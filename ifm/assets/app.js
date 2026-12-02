/* IFM · Cruscotto Active Network — interfaccia */
(function () {
  'use strict';
  const E = window.IFMEngine, D = window.IFMData, CFG = window.IFM_CONFIG || {};
  const U = E.util;
  const $ = (s, el) => (el || document).querySelector(s);
  const $$ = (s, el) => Array.from((el || document).querySelectorAll(s));
  const esc = (s) => String(s ?? '').replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

  // ------------------------------------------------------------------ formattazione
  const nf0 = new Intl.NumberFormat('it-IT', { maximumFractionDigits: 0 });
  const nf2 = new Intl.NumberFormat('it-IT', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  const eur = (v) => (v == null || !isFinite(v) ? '—' : '€ ' + nf0.format(Math.round(v)));
  const eurK = (v) => { if (v == null || !isFinite(v)) return '—'; const a = Math.abs(v); const s = v < 0 ? '−' : ''; if (a >= 1e6) return s + '€ ' + nf2.format(a / 1e6) + ' M'; if (a >= 1e3) return s + '€ ' + nf0.format(a / 1e3) + ' k'; return s + '€ ' + nf0.format(a); };
  const axisK = (v) => { const a = Math.abs(v); if (a >= 1e6) return (v / 1e6).toLocaleString('it-IT', { maximumFractionDigits: 1 }) + ' M'; if (a >= 1e3) return Math.round(v / 1e3) + ' k'; return String(Math.round(v)); };
  const pct = (v, d = 1) => (v == null || !isFinite(v) ? '—' : (v * 100).toLocaleString('it-IT', { minimumFractionDigits: d, maximumFractionDigits: d }) + '%');
  const xx = (v) => (v == null || !isFinite(v) ? '—' : v.toLocaleString('it-IT', { minimumFractionDigits: 2, maximumFractionDigits: 2 }) + 'x');
  const meseLbl = (m) => E.MESI_IT[U.monthOf(m) - 1].slice(0, 3) + ' ' + String(U.yearOf(m)).slice(2);
  const meseLong = (m) => E.MESI_IT[U.monthOf(m) - 1] + ' ' + U.yearOf(m);
  const dayLbl = (d) => new Date(d + 'T12:00:00').toLocaleDateString('it-IT', { weekday: 'short', day: '2-digit', month: 'short' });
  const cls = (v) => (v < 0 ? 'neg' : '');
  const cv = (n) => getComputedStyle(document.documentElement).getPropertyValue(n).trim();
  const ratingCls = (r) => (/^A/.test(r) ? '' : /^BBB|^BB$/.test(r) ? 'mid' : 'low');

  // ------------------------------------------------------------------ stato
  const LS_SCEN = 'ifm.scenario', LS_THEME = 'ifm.theme';
  const lsGet = (k) => { try { return localStorage.getItem(k); } catch (e) { return null; } };
  const lsSet = (k, v) => { try { v == null ? localStorage.removeItem(k) : localStorage.setItem(k, v); } catch (e) { /* */ } };
  const state = { tables: null, status: null, base: null, model: null, scenario: E.defaultScenario(), year: 2027, route: 'panoramica', tYear: {}, sub: {} };
  try { const s = JSON.parse(lsGet(LS_SCEN) || 'null'); if (s) state.scenario = Object.assign(E.defaultScenario(), s); } catch (e) { /* */ }
  const scenarioAttivo = () => { const s = state.scenario; return !!(s.shockEntrate || s.shockUscite || s.shockTassi || Object.keys(s.regole || {}).length || Object.keys(s.parametri || {}).length || Object.keys(s.strategia || {}).length || Object.keys(s.bond || {}).length); };

  // ------------------------------------------------------------------ grafici
  let charts = [];
  function disposeCharts() { charts.forEach((c) => c.dispose()); charts = []; }
  function series(i) { return cv('--s' + ((i % 8) + 1)); }
  function baseOpt(extra) {
    const fg = cv('--fg'), fg2 = cv('--fg-2'), fg3 = cv('--fg-3'), line = cv('--line-soft');
    return Object.assign({
      animationDuration: 500, textStyle: { fontFamily: getComputedStyle(document.body).fontFamily, color: fg2 },
      grid: { left: 6, right: 14, top: 40, bottom: 6, containLabel: true },
      legend: { top: 0, left: 0, textStyle: { color: fg2, fontSize: 12 }, icon: 'roundRect', itemWidth: 10, itemHeight: 10, itemGap: 14 },
      tooltip: { trigger: 'axis', backgroundColor: cv('--panel-2'), borderColor: cv('--line'), textStyle: { color: fg, fontSize: 12 }, valueFormatter: (v) => eur(v), axisPointer: { type: 'line', lineStyle: { color: fg3, type: 'dashed' } }, confine: true },
      xAxis: { type: 'category', axisLine: { lineStyle: { color: line } }, axisTick: { show: false }, axisLabel: { color: fg3, fontSize: 11 } },
      yAxis: { type: 'value', axisLabel: { color: fg3, fontSize: 11, formatter: axisK }, splitLine: { lineStyle: { color: line } } },
    }, extra || {});
  }
  function mount(id, opt) { const el = document.getElementById(id); if (!el || !window.echarts) return null; const c = echarts.init(el, null, { renderer: 'canvas' }); c.setOption(opt); charts.push(c); return c; }
  window.addEventListener('resize', () => charts.forEach((c) => c.resize()));
  const bar = (name, data, i, more) => Object.assign({ name, type: 'bar', data, itemStyle: { color: series(i), borderRadius: [4, 4, 0, 0] }, barMaxWidth: 26 }, more || {});
  const lineS = (name, data, i, more) => Object.assign({ name, type: 'line', data, smooth: 0.25, symbol: 'circle', symbolSize: 6, showSymbol: false, lineStyle: { width: 2, color: series(i) }, itemStyle: { color: series(i) } }, more || {});
  const area = (c) => ({ color: { type: 'linear', x: 0, y: 0, x2: 0, y2: 1, colorStops: [{ offset: 0, color: c + '55' }, { offset: 1, color: c + '00' }] } });

  // ------------------------------------------------------------------ icone
  const I = {
    home: 'M3 11l9-7 9 7v9a1 1 0 0 1-1 1h-5v-6H9v6H4a1 1 0 0 1-1-1z', flow: 'M4 17l5-5 4 4 7-8M15 8h5v5', star: 'M12 3l2.6 5.6 6.1.7-4.5 4.2 1.2 6L12 16.6 6.6 19.5l1.2-6L3.3 9.3l6.1-.7z',
    sliders: 'M4 7h10M18 7h2M4 17h4M12 17h8M14 4v6M8 14v6', pl: 'M5 20V10M10 20V4M15 20v-7M20 20v-12', cost: 'M12 3v18M17 7H9.5a3 3 0 0 0 0 6h5a3 3 0 0 1 0 6H6', inflow: 'M12 4v12m0 0l-5-5m5 5l5-5M4 20h16',
    bank: 'M3 10l9-6 9 6M5 10v8m4-8v8m6-8v8m4-8v8M3 20h18', tax: 'M7 3h10l3 3v15H4V3zM8 9h8M8 13h8M8 17h5', target: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zm0-5a4 4 0 1 0 0-8 4 4 0 0 0 0 8z',
    cal: 'M4 6h16v14H4zM4 10h16M9 3v4M15 3v4', truck: 'M3 6h11v10H3zM14 10h4l3 3v3h-7M7 19a2 2 0 1 0 0-4 2 2 0 0 0 0 4zm10 0a2 2 0 1 0 0-4 2 2 0 0 0 0 4z', build: 'M4 21V8l8-5 8 5v13M9 21v-6h6v6', db: 'M12 3c4.4 0 8 1.3 8 3s-3.6 3-8 3-8-1.3-8-3 3.6-3 8-3zM4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3',
    menu: 'M4 7h16M4 12h16M4 17h16', sun: 'M12 4V2m0 20v-2m8-8h2M2 12h2m13.7-5.7 1.4-1.4M4.9 19.1l1.4-1.4m0-11.4L4.9 4.9m14.2 14.2-1.4-1.4M12 17a5 5 0 1 0 0-10 5 5 0 0 0 0 10z', reset: 'M4 4v6h6M20 20v-6h-6M5 15a7 7 0 0 0 12 3M19 9A7 7 0 0 0 7 6', down: 'M12 4v12m0 0l-5-5m5 5l5-5M4 20h16', copy: 'M8 8h12v12H8zM4 16V4h12', up: 'M12 20V8m0 0l-5 5m5-5l5 5M4 4h16',
  };
  const icon = (k) => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${I[k]}"/></svg>`;

  const ROUTES = [
    { g: 'Sintesi', id: 'panoramica', t: 'Panoramica', i: 'home', sub: 'Business Plan 2027–2030 · liquidità, PFN, rating' },
    { g: 'Sintesi', id: 'cashflow', t: 'Cash flow mensile', i: 'flow', sub: 'Piano di liquidità mese per mese' },
    { g: 'Sintesi', id: 'rating', t: 'Rating e scorecard', i: 'star', sub: 'Scorecard creditizia interna e sensitivity' },
    { g: 'Sintesi', id: 'scenari', t: 'Scenari e regole', i: 'sliders', sub: 'Simulatore what-if sulle Regole di ingaggio' },
    { g: 'Economico', id: 'conto-economico', t: 'Conto economico', i: 'pl', sub: 'Valore aggiunto, EBITDA, EBIT, utile netto' },
    { g: 'Economico', id: 'costi', t: 'Costi', i: 'cost', sub: 'Dettaglio costi per voce e macrocategoria' },
    { g: 'Economico', id: 'entrate', t: 'Flussi in ingresso', i: 'inflow', sub: 'Incassi per categoria e canale' },
    { g: 'Finanza', id: 'debito', t: 'Debito e banche', i: 'bank', sub: 'Finanziamenti, fidi, bond e shock BCE' },
    { g: 'Finanza', id: 'finanziamenti', t: 'Finanziamenti', i: 'bank', sub: 'Piano di ogni finanziamento con interessi e quota capitale · aggiornamento da Excel' },
    { g: 'Finanza', id: 'fiscale', t: 'Fiscale', i: 'tax', sub: 'Debito erariale e piani di rateizzazione' },
    { g: 'Finanza', id: 'strategia', t: 'Strategia finanziaria', i: 'target', sub: 'Riduzione del debito 2027–2031' },
    { g: 'Operativo', id: 'tesoreria', t: 'Tesoreria giornaliera', i: 'cal', sub: 'Griglia modificabile da oggi a +3 mesi · le modifiche si salvano nel database' },
    { g: 'Operativo', id: 'operazioni', t: 'Operazioni e analisi di cassa', i: 'flow', sub: 'Pianificazione AFC per mese · operazioni pianificate' },
    { g: 'Operativo', id: 'prospettiva', t: 'Analisi prospettica', i: 'flow', sub: 'Effetto delle operazioni pianificate rispetto alle previsioni' },
    { g: 'Operativo', id: 'fornitori', t: 'Fornitori', i: 'truck', sub: 'Esposizione e pagamenti pianificati' },
    { g: 'Operativo', id: 'patrimonio', t: 'Patrimonio', i: 'build', sub: 'Immobili e garanzie' },
    { g: 'Dati', id: 'dati', t: 'Fonti dati', i: 'db', sub: 'Connettori, schema tabelle e quadratura' },
  ];

  // ------------------------------------------------------------------ helpers UI
  const yearSeg = (key, years) => `<div class="seg" role="group" aria-label="Anno">${(years || state.model.years).map((y) => `<button data-yseg="${key}" data-y="${y}" aria-pressed="${(state.tYear[key] || state.model.years[0]) == y}">${y}</button>`).join('')}</div>`;
  const ysel = (key) => +(state.tYear[key] || state.model.years[0]);
  const table = (cols, rows, opts = {}) => `<div class="tbl-wrap ${opts.scroll ? 'tbl-scroll' : ''}"><table><thead><tr>${cols.map((c) => `<th class="${c.n ? 'n' : ''}">${esc(c.t)}</th>`).join('')}</tr></thead><tbody>${rows.map((r) => `<tr class="${r._cls || ''}">${cols.map((c) => { const v = typeof c.v === 'function' ? c.v(r) : r[c.k]; const raw = typeof c.raw === 'function' ? c.raw(r) : null; return `<td class="${c.n ? 'n' : ''} ${c.n && typeof raw === 'number' && raw < 0 ? 'neg' : ''}">${v ?? ''}</td>`; }).join('')}</tr>`).join('')}</tbody></table></div>`;
  const panel = (title, hint, body, span = 'c12', right = '') => `<section class="panel ${span} fade-in"><div class="panel-h"><h2>${title}</h2>${hint ? `<span class="hint">${hint}</span>` : ''}${right ? `<div class="right">${right}</div>` : ''}</div>${body}</section>`;
  const kpi = (label, value, detail, sparkId, extraCls = '') => `<div class="kpi fade-in ${extraCls}"><span class="eyebrow">${label}</span><span class="v">${value}</span><span class="d">${detail || ''}</span>${sparkId ? `<div class="spark" id="${sparkId}"></div>` : ''}</div>`;
  const statusPill = (f) => (f.margine >= 0 ? '<span class="pill good">Sopra soglia</span>' : f.liqFinale >= 0 ? '<span class="pill warn">Sotto soglia</span>' : '<span class="pill bad">Negativa</span>');
  function toast(msg) { const t = document.createElement('div'); t.className = 'toast'; t.textContent = msg; document.body.appendChild(t); setTimeout(() => t.remove(), 2600); }
  function download(name, text, type = 'text/csv') {
    try { const a = document.createElement('a'); a.href = URL.createObjectURL(new Blob([text], { type: type + ';charset=utf-8' })); a.download = name; document.body.appendChild(a); a.click(); setTimeout(() => { URL.revokeObjectURL(a.href); a.remove(); }, 500); toast(`Download di ${name} avviato`); } catch (e) { toast('Download non disponibile: usa Copia'); }
  }
  async function copy(text) { try { await navigator.clipboard.writeText(text); toast('Copiato negli appunti'); } catch (e) { toast('Copia non consentita da questo browser'); } }
  function spark(id, data, color) {
    mount(id, { animation: false, grid: { left: 0, right: 0, top: 4, bottom: 0 }, xAxis: { type: 'category', show: false, data: data.map((_, i) => i) }, yAxis: { type: 'value', show: false, scale: true }, tooltip: { show: false },
      series: [{ type: 'line', data, smooth: 0.3, symbol: 'none', lineStyle: { width: 2, color }, areaStyle: area(color), markPoint: { symbol: 'circle', symbolSize: 7, itemStyle: { color }, label: { show: false }, data: [{ coord: [data.length - 1, data[data.length - 1]] }] } }] });
  }

  // ================================================================== VISTE
  const V = {};

  // ---------------------------------------------------------------- Panoramica
  V.panoramica = () => {
    const m = state.model, s = m.sintesi, ys = m.years, b = state.base;
    const first = m.anni[ys[0]], last = m.anni[ys[ys.length - 1]];
    const sottoSoglia = m.modello.filter((f) => f.margine < 0);
    const story = `Il piano copre <b>${m.modello.length} mesi</b>, da ${meseLong(m.modello[0].mese).toLowerCase()} a ${meseLong(m.modello[m.modello.length - 1].mese).toLowerCase()}. Le entrate crescono da <b>${eurK(first.entrate)}</b> nel ${first.anno} a <b>${eurK(last.entrate)}</b> nel ${last.anno}, mentre le uscite passano da ${eurK(first.usciteTotali)} a ${eurK(last.usciteTotali)}. Il cash flow netto è positivo in tutti gli anni e cumula <b>${eurK(s.cfCumulato)}</b>. ${sottoSoglia.length ? `La liquidità resta sotto il riferimento di ${eurK(m.P.soglia_liquidita)} per <b>${sottoSoglia.length} mesi</b> e lo supera stabilmente da <b>${meseLong(s.primoMeseSopraSoglia || m.modello[0].mese).toLowerCase()}</b>.` : 'La liquidità resta sempre sopra il riferimento.'} Il debito M/L scende da ${eurK(first.mesi[0].debito)} a <b>${eurK(last.debito)}</b>: la PFN passa da debito netto a <b>${last.pfn < 0 ? 'cassa netta di ' + eurK(-last.pfn) : eurK(last.pfn)}</b> e il rating interno indicativo sale da <b>${first.rating}</b> a <b>${last.rating}</b>.`;
    const delta = (k) => { if (!scenarioAttivo()) return ''; const d = m.sintesi[k] - b.sintesi[k]; return ` · <b class="${d >= 0 ? 'up' : 'down'}">${d >= 0 ? '+' : '−'}${eurK(Math.abs(d)).replace('−', '')}</b> vs base`; };
    const html = `
      <div class="kpis">
        ${kpi(`Liquidità finale ${s.annoFinale}`, eurK(s.liqFinale), `da ${eurK(first.liqFinale)} a fine ${first.anno}${delta('liqFinale')}`, 'sp1')}
        ${kpi(`Cash flow cumulato ${String(s.annoIniziale).slice(2)}–${String(s.annoFinale).slice(2)}`, eurK(s.cfCumulato), `${m.modello.filter((f) => f.cf > 0).length} mesi positivi su ${m.modello.length}${delta('cfCumulato')}`, 'sp2')}
        ${kpi(`PFN dicembre ${s.annoFinale}`, eurK(s.pfn), s.pfn < 0 ? 'cassa netta: liquidità oltre il debito' : 'debito netto', 'sp3')}
        ${kpi(`PFN / EBITDA ${s.annoFinale}`, xx(s.leva), `era ${xx(first.leva)} a fine ${first.anno}`, 'sp4')}
        <div class="kpi fade-in"><span class="eyebrow">Rating indicativo ${s.annoFinale}</span><span><span class="rating-badge ${ratingCls(s.rating)}">${s.rating}</span></span><span class="d">${ys.map((y) => `${y}: <b>${m.anni[y].rating}</b>`).join(' · ')}</span><span class="d">Interno, non ufficiale</span></div>
      </div>
      <div class="grid">
        ${panel('Lettura del piano', scenarioAttivo() ? `<span class="chip on">Scenario: ${esc(state.scenario.nome || 'personalizzato')}</span>` : '', `<p class="story" style="margin:0">${story}</p>`)}
        ${panel('Liquidità e posizione finanziaria netta', 'mensile · linea tratteggiata = soglia di liquidità', '<div id="ch-liq" class="chart tall"></div>', 'c8')}
        ${panel('Rating per anno', 'più alta = più solida', `<div id="ch-rat" class="chart tall"></div>`, 'c4')}
        ${panel('Entrate, uscite e cash flow netto', 'annuale', '<div id="ch-annual" class="chart"></div>', 'c6')}
        ${panel('Composizione delle uscite', 'per macrocategoria, annuale', '<div id="ch-mix" class="chart"></div>', 'c6')}
        ${panel('Sintesi economico-finanziaria annuale', 'Business Plan 2027–2030', table(
          [{ t: 'Indicatore', k: 'k' }, ...ys.map((y) => ({ t: String(y), n: 1, v: (r) => r.f(r[y]), raw: (r) => r[y] })), { t: `Δ ${String(ys[0]).slice(2)}–${String(ys[ys.length - 1]).slice(2)}`, n: 1, v: (r) => (r.noDelta ? '' : r.f(r[ys[ys.length - 1]] - r[ys[0]])) }],
          [['Entrate', 'entrate', eur], ['Uscite core', 'usciteCore', eur], ['Altre uscite', 'altreUscite', eur], ['Uscite totali', 'usciteTotali', eur], ['Cash flow netto', 'cf', eur], ['Liquidità finale', 'liqFinale', eur], ['Debito M/L finale', 'debito', eur], ['PFN finale', 'pfn', eur], ['PFN / EBITDA', 'leva', xx], ['Servizio del debito', 'servizio', eur]]
            .map(([k, key, f]) => Object.assign({ k, f }, Object.fromEntries(ys.map((y) => [y, m.anni[y][key]]))))
            .concat([Object.assign({ k: 'Rating indicativo', f: (v) => v, noDelta: true }, Object.fromEntries(ys.map((y) => [y, m.anni[y].rating])))])
        ))}
      </div>`;
    const after = () => {
      const mo = m.modello, x = mo.map((f) => meseLbl(f.mese));
      spark('sp1', mo.map((f) => f.liqFinale), series(0)); spark('sp2', mo.map((f, i) => U.sum(mo.slice(0, i + 1), (g) => g.cf)), series(2));
      spark('sp3', mo.map((f) => f.pfn), series(6)); spark('sp4', mo.map((f) => f.leva), series(1));
      const soglia = +m.P.soglia_liquidita;
      const ser = [lineS('Liquidità finale', mo.map((f) => f.liqFinale), 0, { areaStyle: area(series(0)), markLine: { silent: true, symbol: 'none', label: { formatter: 'Soglia ' + eurK(soglia), color: cv('--fg-3'), position: 'insideStartTop' }, lineStyle: { color: cv('--warn'), type: 'dashed' }, data: [{ yAxis: soglia }] } }),
        lineS('PFN', mo.map((f) => f.pfn), 6), lineS('Debito M/L', mo.map((f) => f.debito), 1, { lineStyle: { width: 2, color: series(1), type: [4, 3] } })];
      if (scenarioAttivo()) ser.push(lineS('Liquidità · base Excel', state.base.modello.map((f) => f.liqFinale), 3, { lineStyle: { width: 1.5, color: cv('--fg-3'), type: 'dotted' }, itemStyle: { color: cv('--fg-3') } }));
      mount('ch-liq', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: x }), series: ser }));
      mount('ch-rat', baseOpt({ legend: { show: false }, tooltip: Object.assign(baseOpt().tooltip, { valueFormatter: (v) => 'score ' + (6 - v).toLocaleString('it-IT', { maximumFractionDigits: 2 }) + ' (1 = migliore)' }), xAxis: Object.assign(baseOpt().xAxis, { data: ys }), yAxis: Object.assign(baseOpt().yAxis, { min: 0, max: 5, interval: 1, axisLabel: { color: cv('--fg-3'), formatter: (v) => ({ 5: 'AAA', 4: 'A', 3: 'BB', 2: 'B', 1: 'CCC', 0: '' }[v] ?? v) } }),
        series: [{ type: 'bar', name: 'Score', data: ys.map((y) => +(6 - m.anni[y].scoreNorm).toFixed(2)), barMaxWidth: 46, itemStyle: { borderRadius: [4, 4, 0, 0], color: (p) => (p.value >= 3.75 ? cv('--good') : p.value >= 2.75 ? cv('--warn') : cv('--bad')) }, label: { show: true, position: 'insideTop', color: cv('--accent-ink'), fontWeight: 700, fontSize: 15, formatter: (p) => m.anni[ys[p.dataIndex]].rating } }] }));
      mount('ch-annual', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: ys }), series: [bar('Entrate', ys.map((y) => m.anni[y].entrate), 2), bar('Uscite totali', ys.map((y) => m.anni[y].usciteTotali), 1), bar('Cash flow netto', ys.map((y) => m.anni[y].cf), 0)] }));
      const macros = Array.from(new Set(m.vociUscita.map((v) => m.voci[v]?.macrocategoria || 'Altro')));
      const byMacro = (y, mac) => U.sum(m.anni[y].mesi, (f) => U.sum(Object.entries(f.usc), ([v, val]) => ((m.voci[v]?.macrocategoria || 'Altro') === mac ? val : 0)));
      const ranked = macros.map((mac) => ({ mac, t: U.sum(ys, (y) => byMacro(y, mac)) })).sort((a, b) => b.t - a.t);
      const top = ranked.slice(0, 7).map((r) => r.mac), rest = ranked.slice(7).map((r) => r.mac);
      const sers = top.map((mac, i) => ({ name: mac, type: 'bar', stack: 't', data: ys.map((y) => byMacro(y, mac)), itemStyle: { color: series(i), borderColor: cv('--panel'), borderWidth: 1 }, barMaxWidth: 54 }));
      if (rest.length) sers.push({ name: 'Altro', type: 'bar', stack: 't', data: ys.map((y) => U.sum(rest, (mac) => byMacro(y, mac))), itemStyle: { color: cv('--fg-3'), borderColor: cv('--panel'), borderWidth: 1 }, barMaxWidth: 54 });
      mount('ch-mix', baseOpt({ legend: Object.assign(baseOpt().legend, { type: 'scroll' }), grid: { left: 6, right: 14, top: 56, bottom: 6, containLabel: true }, xAxis: Object.assign(baseOpt().xAxis, { data: ys }), series: sers }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Cash flow
  V.cashflow = () => {
    const m = state.model, y = ysel('cf'), a = m.anni[y];
    const html = `
      <div class="grid">
        ${panel(`Analisi mensile ${y}`, 'entrate, uscite e cash flow netto', '<div id="ch-cfm" class="chart tall"></div>', 'c8', yearSeg('cf'))}
        ${panel('Margine di liquidità vs soglia', `soglia ${eurK(m.P.soglia_liquidita)}`, '<div id="ch-marg" class="chart tall"></div>', 'c4')}
        ${panel(`Dettaglio mensile ${y}`, 'come nei fogli annuali del file', table([
          { t: 'Mese', v: (f) => (f.mm === 13 ? 'Totale anno' : E.MESI_IT[f.mm - 1]) }, { t: 'Liquidità iniziale', n: 1, v: (f) => eur(f.liqIniziale), raw: (f) => f.liqIniziale }, { t: 'Entrate', n: 1, v: (f) => eur(f.entrate) }, { t: 'Uscite core', n: 1, v: (f) => eur(f.usciteCore) }, { t: 'Altre uscite', n: 1, v: (f) => eur(f.altreUscite) },
          { t: 'Uscite totali', n: 1, v: (f) => eur(f.usciteTotali) }, { t: 'CF netto', n: 1, v: (f) => eur(f.cf), raw: (f) => f.cf }, { t: 'Liquidità finale', n: 1, v: (f) => eur(f.liqFinale), raw: (f) => f.liqFinale }, { t: 'Debito M/L', n: 1, v: (f) => eur(f.debito) },
          { t: 'Castelletti', n: 1, v: (f) => eur(f.castelletti) }, { t: 'PFN', n: 1, v: (f) => eur(f.pfn), raw: (f) => f.pfn }, { t: 'PFN/EBITDA', n: 1, v: (f) => xx(f.leva) }, { t: 'Servizio debito', n: 1, v: (f) => eur(f.servizio) }, { t: 'Margine vs soglia', n: 1, v: (f) => eur(f.margine), raw: (f) => f.margine }, { t: 'Stato', v: statusPill },
        ], a.mesi.concat([{ _cls: 'tot', mm: 0, liqIniziale: a.mesi[0].liqIniziale, entrate: a.entrate, usciteCore: a.usciteCore, altreUscite: a.altreUscite, usciteTotali: a.usciteTotali, cf: a.cf, liqFinale: a.liqFinale, debito: a.debito, castelletti: a.castelletti, pfn: a.pfn, leva: a.leva, servizio: a.servizio, margine: a.liqFinale - m.P.soglia_liquidita }]).map((f) => (f.mm === 0 ? Object.assign({}, f, { mm: 13 }) : f)).map((f) => f), {}))}
        ${panel('Analisi trimestrale', `${m.years[0]}–${m.years[m.years.length - 1]}`, table([
          { t: 'Periodo', k: 'periodo' }, { t: 'Entrate', n: 1, v: (r) => eur(r.entrate) }, { t: 'Uscite totali', n: 1, v: (r) => eur(r.usciteTotali) }, { t: 'CF netto', n: 1, v: (r) => eur(r.cf), raw: (r) => r.cf }, { t: 'Liquidità finale', n: 1, v: (r) => eur(r.liqFinale), raw: (r) => r.liqFinale },
          { t: 'Debito M/L', n: 1, v: (r) => eur(r.debito) }, { t: 'PFN', n: 1, v: (r) => eur(r.pfn), raw: (r) => r.pfn }, { t: 'PFN/EBITDA', n: 1, v: (r) => xx(r.leva) }, { t: 'Servizio debito', n: 1, v: (r) => eur(r.servizio) }, { t: 'Margine vs soglia', n: 1, v: (r) => eur(r.margine), raw: (r) => r.margine },
          { t: 'Valutazione', v: (r) => (r.margine >= 0 ? '<span class="pill good">Adeguata</span>' : '<span class="pill warn">Da presidiare</span>') },
        ], m.years.flatMap((yy) => m.anni[yy].trimestri), { scroll: true }))}
      </div>`;
    const after = () => {
      const x = a.mesi.map((f) => E.MESI_IT[f.mm - 1].slice(0, 3));
      mount('ch-cfm', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: x }), series: [
        { name: 'Uscite core', type: 'bar', stack: 'u', data: a.mesi.map((f) => f.usciteCore), itemStyle: { color: series(1), borderColor: cv('--panel'), borderWidth: 1 }, barMaxWidth: 28 },
        { name: 'Altre uscite', type: 'bar', stack: 'u', data: a.mesi.map((f) => f.altreUscite), itemStyle: { color: series(3), borderColor: cv('--panel'), borderWidth: 1, borderRadius: [4, 4, 0, 0] }, barMaxWidth: 28 },
        lineS('Entrate', a.mesi.map((f) => f.entrate), 2, { showSymbol: true }), lineS('Liquidità finale', a.mesi.map((f) => f.liqFinale), 0, { showSymbol: true, lineStyle: { width: 2, color: series(0), type: [5, 3] } })] }));
      mount('ch-marg', baseOpt({ legend: { show: false }, xAxis: Object.assign(baseOpt().xAxis, { data: x }), series: [{ name: 'Margine vs soglia', type: 'bar', data: a.mesi.map((f) => f.margine), barMaxWidth: 22, itemStyle: { color: (p) => (p.value >= 0 ? cv('--good') : cv('--bad')), borderRadius: 3 } }] }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Rating
  V.rating = () => {
    const m = state.model, y = ysel('rat'), a = m.anni[y];
    const sc = (s) => `<span class="pill ${s <= 2 ? 'good' : s <= 3 ? 'warn' : 'bad'}">${s}</span>`;
    const fv = (f) => (f.fmt === '%' ? pct(f.valore) : xx(f.valore));
    const commenti = [
      `La liquidità chiude il ${y} a <b>${eur(a.liqFinale)}</b>, con un margine di <b>${eur(a.liqFinale - m.P.soglia_liquidita)}</b> rispetto al riferimento di ${eurK(m.P.soglia_liquidita)}.`,
      `La PFN di dicembre è <b>${eur(a.pfn)}</b> e il rapporto PFN/EBITDA è <b>${xx(a.leva)}</b>.`,
      `Il cash flow netto dell’anno è <b>${eur(a.cf)}</b>; i mesi positivi sono <b>${a.mesiPositivi} su 12</b>.`,
      `Il debito M/L si riduce del <b>${pct(a.fattori[2].valore)}</b>; l’utilizzo dei castelletti a dicembre è ${eur(a.castelletti)}.`,
      `Rating indicativo interno: <b>${a.rating}</b> (score ${a.scoreNorm.toLocaleString('it-IT', { maximumFractionDigits: 2 })}). La valutazione riflette liquidità, leverage, generazione di cassa, deleveraging e utilizzo delle linee.`,
    ];
    const html = `
      <div class="grid">
        <section class="panel c4 fade-in"><div class="panel-h"><h2>Rating ${y}</h2><div class="right">${yearSeg('rat')}</div></div>
          <div class="row" style="gap:16px"><span class="rating-badge ${ratingCls(a.rating)}" style="font-size:40px;padding:8px 18px">${a.rating}</span><div class="list"><span class="eyebrow">Score complessivo</span><span class="num" style="font-size:22px">${a.score.toLocaleString('it-IT', { maximumFractionDigits: 2 })}</span><span class="note">AAA ≤ 1,25 · AA ≤ 1,75 · A ≤ 2,25 · BBB ≤ 2,75 · BB ≤ 3,25 · B ≤ 4</span></div></div>
          <div id="ch-radar" class="chart"></div></section>
        ${panel('Scorecard creditizia', 'punteggio 1 (migliore) – 5 (peggiore)', table([
          { t: 'Fattore', k: 'fattore' }, { t: 'Indicatore', k: 'indicatore' }, { t: 'Valore', n: 1, v: fv }, { t: 'Score', n: 1, v: (f) => sc(f.punteggio) }, { t: 'Peso', n: 1, v: (f) => pct(f.peso, 0) }, { t: 'Ponderato', n: 1, v: (f) => f.ponderato.toLocaleString('it-IT', { maximumFractionDigits: 2 }) }, { t: 'Soglia chiave', k: 'soglia' },
          { t: `Trend ${m.years[0]}→${m.years[m.years.length - 1]}`, v: (f) => { const v0 = m.anni[m.years[0]].fattori.find((g) => g.k === f.k).valore, v1 = m.anni[m.years[m.years.length - 1]].fattori.find((g) => g.k === f.k).valore; const better = f.meglio === 'alto' ? v1 > v0 : v1 < v0; return v1 === v0 ? '<span class="pill neutral">Stabile</span>' : better ? '<span class="pill good">Migliora</span>' : '<span class="pill bad">Peggiora</span>'; } },
        ], a.fattori) + `<ol class="story" style="margin:4px 0 0;padding-left:18px">${commenti.map((c) => `<li>${c}</li>`).join('')}</ol>`, 'c8')}
        ${panel(`Sensitivity e rischi di rating ${y}`, 'shock applicati ai flussi dell’anno', table([
          { t: 'Scenario', k: 'scenario' }, { t: 'Shock entrate', n: 1, v: (s) => pct(s.e, 0) }, { t: 'Shock uscite', n: 1, v: (s) => pct(s.u, 0) }, { t: 'Shock tassi', n: 1, v: (s) => pct(s.t, 1) }, { t: 'Liquidità finale stimata', n: 1, v: (s) => eur(s.liquidita), raw: (s) => s.liquidita }, { t: 'PFN/EBITDA stimata', n: 1, v: (s) => xx(s.leva) },
          { t: 'Implicazione', v: (s) => ({ Base: 'Traiettoria corrente', 'Incassi −6%': 'Pressione su cassa e leverage', 'Uscite +6%': 'Erosione del buffer', 'Stress combinato': 'Possibile revisione del rating', 'Tassi +1%': 'Maggiore costo sul debito M/L medio' }[s.scenario]) },
        ], a.sensitivity), 'c7')}
        ${panel('Evoluzione dei fattori', 'score per anno', '<div id="ch-fatt" class="chart"></div>', 'c5')}
      </div>`;
    const after = () => {
      const fg3 = cv('--fg-3');
      mount('ch-radar', { tooltip: { confine: true }, radar: { indicator: a.fattori.map((f) => ({ name: f.fattore, max: 5, min: 0 })), radius: '62%', splitNumber: 5, axisName: { color: fg3, fontSize: 11 }, splitLine: { lineStyle: { color: cv('--line-soft') } }, splitArea: { show: false }, axisLine: { lineStyle: { color: cv('--line-soft') } } },
        series: [{ type: 'radar', data: [{ value: a.fattori.map((f) => 6 - f.punteggio), name: 'Solidità (5 = massima)' }], areaStyle: { color: series(0) + '40' }, lineStyle: { color: series(0), width: 2 }, itemStyle: { color: series(0) }, symbolSize: 6 }] });
      mount('ch-fatt', baseOpt({ tooltip: Object.assign(baseOpt().tooltip, { valueFormatter: (v) => v }), legend: Object.assign(baseOpt().legend, { type: 'scroll' }), xAxis: Object.assign(baseOpt().xAxis, { data: m.years }), yAxis: Object.assign(baseOpt().yAxis, { inverse: true, min: 1, max: 5, interval: 1, axisLabel: { color: fg3 } }),
        series: a.fattori.map((f, i) => lineS(f.fattore, m.years.map((yy) => m.anni[yy].fattori[i].punteggio), i, { showSymbol: true, smooth: false })) }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Scenari
  V.scenari = () => {
    const m = state.model, b = state.base, s = state.scenario;
    const rulesV = Object.values(m.voci).filter((v) => v.regola && v.regola !== 'tabella');
    const ov = (v, k) => (s.regole[v.voce] && s.regole[v.voce][k] != null ? s.regole[v.voce][k] : v[k]);
    const ruleRow = (v) => `<tr><td>${esc(v.voce)}</td><td>${v.tipo === 'entrata' ? '<span class="pill good">Entrata</span>' : '<span class="pill neutral">Uscita</span>'}</td><td>${esc(v.regola)}</td>
      <td class="n">${v.regola === 'perc_entrate' ? '—' : `<input type="number" step="any" data-rule="${esc(v.voce)}" data-k="base_nov26" value="${ov(v, 'base_nov26')}" aria-label="Base ${esc(v.voce)}">`}</td>
      <td class="n"><input type="number" step="any" data-rule="${esc(v.voce)}" data-k="parametro" value="${ov(v, 'parametro')}" aria-label="Parametro ${esc(v.voce)}"></td>
      <td class="n">${v.regola === 'lineare' ? `<input type="number" step="any" data-rule="${esc(v.voce)}" data-k="minimo" value="${ov(v, 'minimo')}" aria-label="Minimo ${esc(v.voce)}">` : '—'}</td>
      <td>${{ lineare: '€ al mese', composto: 'tasso mensile', fisso: '—', perc_entrate: 'quota delle entrate' }[v.regola]}</td><td>${s.regole[v.voce] ? '<span class="pill warn">Modificata</span>' : ''}</td></tr>`;
    const slider = (id, label, val, min, max, step, fmt) => `<div class="ctl"><label for="${id}">${label}<output id="${id}-o">${fmt(val)}</output></label><input type="range" id="${id}" min="${min}" max="${max}" step="${step}" value="${val}"></div>`;
    const html = `
      <div class="grid">
        ${panel('Shock globali', 'si applicano a tutti i mesi del piano', `<div class="controls">
          ${slider('sh-e', 'Shock entrate', s.shockEntrate, -0.2, 0.2, 0.005, (v) => pct(+v))}
          ${slider('sh-u', 'Shock uscite', s.shockUscite, -0.2, 0.2, 0.005, (v) => pct(+v))}
          ${slider('sh-t', 'Shock tassi sul debito M/L', s.shockTassi, 0, 0.04, 0.0025, (v) => pct(+v, 2))}
          <div class="ctl"><label for="p-soglia">Soglia di liquidità</label><input type="number" id="p-soglia" step="10000" value="${m.P.soglia_liquidita}"></div>
          <div class="ctl"><label for="p-liq0">Liquidità iniziale gen 2027</label><input type="number" id="p-liq0" step="10000" value="${m.P.liquidita_iniziale}"></div>
          <div class="ctl"><label for="sc-nome">Nome scenario</label><input type="text" id="sc-nome" value="${esc(s.nome || '')}"></div>
        </div><div class="row"><button class="btn" id="sc-reset">${icon('reset')} Torna allo scenario base</button><button class="btn" id="sc-export">${icon('down')} Esporta scenario JSON</button><label class="btn" for="sc-import">${icon('up')} Importa scenario</label><input type="file" id="sc-import" accept=".json,application/json" hidden><button class="btn ghost" id="sc-copy">${icon('copy')} Copia JSON</button></div>`, 'c12')}
        ${panel('Impatto dello scenario', 'scenario vs base Excel', '<div id="ch-scen" class="chart tall"></div>', 'c7')}
        ${panel('Confronto per anno', '', table([
          { t: 'Anno', k: 'anno' }, { t: 'Liquidità base', n: 1, v: (r) => eur(r.lb) }, { t: 'Liquidità scenario', n: 1, v: (r) => eur(r.ls), raw: (r) => r.ls }, { t: 'Δ', n: 1, v: (r) => eur(r.ls - r.lb), raw: (r) => r.ls - r.lb }, { t: 'PFN scenario', n: 1, v: (r) => eur(r.pfn), raw: (r) => r.pfn }, { t: 'Rating', v: (r) => `${r.rb} → <b>${r.rs}</b>` },
        ], m.years.map((y) => ({ anno: y, lb: b.anni[y].liqFinale, ls: m.anni[y].liqFinale, pfn: m.anni[y].pfn, rb: b.anni[y].rating, rs: m.anni[y].rating }))), 'c5')}
        ${panel('Regole di ingaggio', 'modifica base, incremento mensile e minimo di ogni voce con regola; il resto resta come da tabelle', `<div class="tbl-wrap tbl-scroll"><table><thead><tr><th>Voce</th><th>Tipo</th><th>Regola</th><th class="n">Base nov 2026</th><th class="n">Parametro</th><th class="n">Minimo</th><th>Unità</th><th></th></tr></thead><tbody>${rulesV.map(ruleRow).join('')}</tbody></table></div>
          <p class="note">Il valore mensile di una voce diventa: dato della tabella + (regola con i nuovi parametri − regola originale). Con i parametri originali il risultato coincide con il file Excel.</p>`, 'c12')}
      </div>`;
    const after = () => {
      const set = (fn) => { fn(state.scenario); if (!state.scenario.nome || state.scenario.nome === 'Base (Excel)') state.scenario.nome = 'Scenario personalizzato'; persistScenario(); recompute(); };
      [['sh-e', 'shockEntrate', (v) => pct(+v)], ['sh-u', 'shockUscite', (v) => pct(+v)], ['sh-t', 'shockTassi', (v) => pct(+v, 2)]].forEach(([id, k, f]) => {
        const el = $('#' + id); el.addEventListener('input', () => { $('#' + id + '-o').textContent = f(el.value); }); el.addEventListener('change', () => set((sc) => (sc[k] = +el.value)));
      });
      $('#p-soglia').addEventListener('change', (e) => set((sc) => (sc.parametri.soglia_liquidita = +e.target.value)));
      $('#p-liq0').addEventListener('change', (e) => set((sc) => (sc.parametri.liquidita_iniziale = +e.target.value)));
      $('#sc-nome').addEventListener('change', (e) => { state.scenario.nome = e.target.value; persistScenario(); renderTop(); });
      $$('[data-rule]').forEach((el) => el.addEventListener('change', () => set((sc) => { const v = el.dataset.rule; sc.regole[v] = sc.regole[v] || {}; sc.regole[v][el.dataset.k] = el.value === '' ? null : +el.value; })));
      $('#sc-reset').addEventListener('click', () => { state.scenario = E.defaultScenario(); persistScenario(); recompute(); toast('Scenario base ripristinato'); });
      const json = () => JSON.stringify(state.scenario, null, 2);
      $('#sc-export').addEventListener('click', () => download('scenario-ifm.json', json(), 'application/json'));
      $('#sc-copy').addEventListener('click', () => copy(json()));
      $('#sc-import').addEventListener('change', async (e) => { const f = e.target.files[0]; if (!f) return; try { state.scenario = Object.assign(E.defaultScenario(), JSON.parse(await f.text())); persistScenario(); recompute(); toast('Scenario importato'); } catch (err) { toast('File non valido: serve un JSON esportato da questa pagina'); } });
      const x = m.modello.map((f) => meseLbl(f.mese));
      mount('ch-scen', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: x }), series: [lineS('Liquidità · scenario', m.modello.map((f) => f.liqFinale), 0, { areaStyle: area(series(0)) }), lineS('Liquidità · base Excel', b.modello.map((f) => f.liqFinale), 3, { lineStyle: { width: 2, color: series(3), type: [5, 3] } }), lineS('PFN · scenario', m.modello.map((f) => f.pfn), 6)] }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Conto economico
  V['conto-economico'] = () => {
    const m = state.model, y = ysel('ce'), c = m.ce[y], ys = m.years;
    const rows = [['Ricavi netti IVA', 'ricaviNetti'], ['Costi esterni netti', 'costiNetti'], ['Valore aggiunto', 'va'], ['Costi del personale', 'personale'], ['EBITDA gestionale', 'ebitda'], ['Ammortamenti', 'amm'], ['EBIT', 'ebit'], ['Interessi passivi', 'interessi'], ['Utile ante imposte', 'uai'], ['Imposte nette stimate', 'imposte'], ['Utile netto stimato', 'utile']];
    const html = `
      <div class="kpis">
        ${kpi(`Ricavi netti ${ys[ys.length - 1]}`, eurK(m.ce[ys[ys.length - 1]].ricaviNetti), `${ys[0]}: ${eurK(m.ce[ys[0]].ricaviNetti)}`)}
        ${kpi(`Valore aggiunto ${ys[ys.length - 1]}`, eurK(m.ce[ys[ys.length - 1]].va), `margine ${pct(m.ce[ys[ys.length - 1]].margini.va)}`)}
        ${kpi(`EBITDA ${ys[ys.length - 1]}`, eurK(m.ce[ys[ys.length - 1]].ebitda), `margine ${pct(m.ce[ys[ys.length - 1]].margini.ebitda)}`)}
        ${kpi(`Utile netto ${ys[ys.length - 1]}`, eurK(m.ce[ys[ys.length - 1]].utile), `net margin ${pct(m.ce[ys[ys.length - 1]].margini.netto)}`)}
        ${kpi(`Copertura interessi ${ys[ys.length - 1]}`, xx(m.ce[ys[ys.length - 1]].margini.copInteressi), 'EBIT / interessi')}
      </div>
      <div class="grid">
        ${panel(`Dai ricavi all’utile ${y}`, 'cascata del conto economico gestionale', '<div id="ch-wf" class="chart tall"></div>', 'c7', yearSeg('ce'))}
        ${panel('Margini', 'su ricavi netti IVA', '<div id="ch-marg2" class="chart tall"></div>', 'c5')}
        ${panel('Conto economico gestionale e stima imposte', `${ys[0]}–${ys[ys.length - 1]}`, table([{ t: 'Voce', k: 'k' }, ...ys.map((yy) => ({ t: String(yy), n: 1, v: (r) => eur(r[yy]), raw: (r) => r[yy] })), { t: 'Δ', n: 1, v: (r) => eur(r[ys[ys.length - 1]] - r[ys[0]]) }],
          rows.map(([k, key]) => Object.assign({ k, _cls: ['va', 'ebitda', 'utile'].includes(key) ? 'tot' : '' }, Object.fromEntries(ys.map((yy) => [yy, m.ce[yy][key]])))).concat([
            Object.assign({ k: 'Credito d’imposta R&S utilizzato' }, Object.fromEntries(ys.map((yy) => [yy, m.ce[yy].creditoRS]))),
          ])) + `<p class="note">Interessi passivi = mutui + leasing (parametri annui) + interessi e competenze + quota interessi dei nuovi piani fiscali. Imposte = (EBIT − interessi e competenze − interessi deducibili extra) × aliquota − credito R&S.</p>`, 'c12')}
        ${panel(`Classificazione delle uscite ${y}`, 'inclusione nel valore aggiunto e scorporo IVA', table([
          { t: 'Voce', k: 'voce' }, { t: 'Macrocategoria', k: 'macro' }, { t: 'Nel VA', v: (r) => (r.inVA ? '<span class="pill good">Sì</span>' : '<span class="pill neutral">No</span>') }, { t: 'IVA', n: 1, v: (r) => pct(r.aliquota, 0) }, { t: 'Uscite lorde', n: 1, v: (r) => eur(r.lordo) }, { t: 'IVA stimata', n: 1, v: (r) => eur(r.iva) }, { t: 'Costo netto', n: 1, v: (r) => eur(r.netto) },
        ], c.classificazione.filter((r) => Math.abs(r.lordo) > 0.5), { scroll: true }), 'c12')}
      </div>`;
    const after = () => {
      const steps = [['Ricavi netti', c.ricaviNetti, 't'], ['Costi esterni', -c.costiNetti], ['Valore aggiunto', c.va, 't'], ['Personale', -c.personale], ['EBITDA', c.ebitda, 't'], ['Ammortamenti', -c.amm], ['EBIT', c.ebit, 't'], ['Interessi', -c.interessi], ['Imposte', -c.imposte], ['Utile netto', c.utile, 't']];
      let run = 0; const helper = [], vals = [];
      steps.forEach(([, v, t]) => { if (t) { helper.push(0); vals.push(v); run = v; } else { run += v; helper.push(run); vals.push(-v); } });
      mount('ch-wf', baseOpt({ legend: { show: false }, tooltip: Object.assign(baseOpt().tooltip, { formatter: (ps) => { const p = ps.find((q) => q.seriesName === 'v'); return `${p.name}<br><b>${eur(steps[p.dataIndex][1])}</b>`; } }), xAxis: Object.assign(baseOpt().xAxis, { data: steps.map((s0) => s0[0]), axisLabel: { color: cv('--fg-3'), fontSize: 10.5, interval: 0, rotate: 30 } }),
        series: [{ name: 'h', type: 'bar', stack: 'w', data: helper, itemStyle: { color: 'transparent' }, emphasis: { disabled: true } }, { name: 'v', type: 'bar', stack: 'w', data: vals, barMaxWidth: 40, itemStyle: { borderRadius: 4, color: (p) => (steps[p.dataIndex][2] ? series(0) : cv('--bad')) }, label: { show: true, position: 'top', color: cv('--fg-2'), fontSize: 10.5, formatter: (p) => axisK(steps[p.dataIndex][1]) } }] }));
      mount('ch-marg2', baseOpt({ tooltip: Object.assign(baseOpt().tooltip, { valueFormatter: (v) => pct(v) }), xAxis: Object.assign(baseOpt().xAxis, { data: ys }), yAxis: Object.assign(baseOpt().yAxis, { axisLabel: { color: cv('--fg-3'), formatter: (v) => Math.round(v * 100) + '%' } }),
        series: [['Margine VA', 'va'], ['EBITDA margin', 'ebitda'], ['EBIT margin', 'ebit'], ['Net margin', 'netto']].map(([nme, k], i) => lineS(nme, ys.map((yy) => m.ce[yy].margini[k]), i, { showSymbol: true })) }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Costi
  V.costi = () => {
    const m = state.model, ys = m.years, y = ysel('co');
    const macros = Array.from(new Set(m.vociUscita.map((v) => m.voci[v]?.macrocategoria || 'Altro')));
    const filtro = state.sub.costiMacro || 'Tutte';
    const voci = m.vociUscita.filter((v) => filtro === 'Tutte' || (m.voci[v]?.macrocategoria || 'Altro') === filtro);
    const tot = (v, yy) => U.sum(m.flussi.filter((f) => f.anno === yy), (f) => f.usc[v] || 0);
    const rows = voci.map((v) => Object.assign({ voce: v, macro: m.voci[v]?.macrocategoria, regola: m.voci[v]?.regola }, Object.fromEntries(ys.map((yy) => [yy, tot(v, yy)])))).filter((r) => ys.some((yy) => Math.abs(r[yy]) > 0.5)).sort((a, b) => b[ys[0]] - a[ys[0]]);
    const html = `
      <div class="grid">
        ${panel('Andamento mensile dei costi', `${meseLbl(m.flussi[0].mese)} – ${meseLbl(m.flussi[m.flussi.length - 1].mese)} · per macrocategoria`, '<div id="ch-cost" class="chart tall"></div>', 'c12')}
        ${panel(`Mappa dei costi ${y}`, 'area proporzionale alla spesa annua', '<div id="ch-tree" class="chart xl"></div>', 'c7', yearSeg('co'))}
        ${panel('Peso delle macrocategorie', `${y}`, '<div id="ch-pie" class="chart xl"></div>', 'c5')}
        ${panel('Dettaglio costi per voce', 'totali annui, IVA inclusa', `<div class="row"><label for="co-f" class="note">Macrocategoria</label><select id="co-f" style="max-width:280px">${['Tutte', ...macros].map((x) => `<option ${x === filtro ? 'selected' : ''}>${esc(x)}</option>`).join('')}</select></div>` + table([
          { t: 'Voce', k: 'voce' }, { t: 'Macrocategoria', k: 'macro' }, { t: 'Regola', v: (r) => (r.regola && r.regola !== 'tabella' ? `<span class="pill warn">${r.regola}</span>` : '<span class="pill neutral">tabella</span>') },
          ...ys.map((yy) => ({ t: String(yy), n: 1, v: (r) => eur(r[yy]) })), { t: `Var. ${String(ys[0]).slice(2)}–${String(ys[ys.length - 1]).slice(2)}`, n: 1, v: (r) => (r[ys[0]] ? pct(r[ys[ys.length - 1]] / r[ys[0]] - 1, 0) : '—') },
        ], rows.concat([Object.assign({ voce: '<b>Totale</b>', _cls: 'tot' }, Object.fromEntries(ys.map((yy) => [yy, U.sum(rows, (r) => r[yy])])))]), { scroll: true }), 'c12')}
      </div>`;
    const after = () => {
      $('#co-f').addEventListener('change', (e) => { state.sub.costiMacro = e.target.value; render(); });
      const x = m.flussi.map((f) => meseLbl(f.mese));
      const mt = macros.map((mac) => ({ mac, d: m.flussi.map((f) => U.sum(Object.entries(f.usc), ([v, val]) => ((m.voci[v]?.macrocategoria || 'Altro') === mac ? val : 0))) })).sort((a, b) => U.sum(b.d) - U.sum(a.d));
      const top = mt.slice(0, 7), rest = mt.slice(7);
      const sers = top.map((t, i) => ({ name: t.mac, type: 'line', stack: 'c', data: t.d, smooth: 0.2, symbol: 'none', lineStyle: { width: 1, color: series(i) }, areaStyle: { color: series(i), opacity: 0.75 }, itemStyle: { color: series(i) } }));
      if (rest.length) sers.push({ name: 'Altro', type: 'line', stack: 'c', data: m.flussi.map((_, k) => U.sum(rest, (r) => r.d[k])), symbol: 'none', lineStyle: { width: 1, color: cv('--fg-3') }, areaStyle: { color: cv('--fg-3'), opacity: 0.6 }, itemStyle: { color: cv('--fg-3') } });
      mount('ch-cost', baseOpt({ legend: Object.assign(baseOpt().legend, { type: 'scroll' }), xAxis: Object.assign(baseOpt().xAxis, { data: x, boundaryGap: false }), series: sers }));
      const macroIdx = Object.fromEntries(mt.map((t, i) => [t.mac, i]));
      const data = macros.map((mac) => ({ name: mac, itemStyle: { color: macroIdx[mac] < 7 ? series(macroIdx[mac]) : cv('--fg-3') }, children: m.vociUscita.filter((v) => (m.voci[v]?.macrocategoria || 'Altro') === mac).map((v) => ({ name: v, value: Math.max(0, tot(v, y)) })).filter((d) => d.value > 0) })).filter((d) => d.children.length);
      mount('ch-tree', { tooltip: { confine: true, backgroundColor: cv('--panel-2'), borderColor: cv('--line'), textStyle: { color: cv('--fg') }, formatter: (p) => `${esc(p.name)}<br><b>${eur(p.value)}</b>` },
        series: [{ type: 'treemap', data, roam: false, nodeClick: false, breadcrumb: { show: false }, width: '100%', height: '100%', top: 0, left: 0, label: { show: true, formatter: (p) => `${p.name}\n${axisK(p.value)}`, fontSize: 11, color: '#fff' }, upperLabel: { show: false }, levels: [{ itemStyle: { borderColor: cv('--panel'), borderWidth: 3, gapWidth: 3 } }, { itemStyle: { borderColor: cv('--panel'), borderWidth: 1, gapWidth: 1 }, colorSaturation: [0.35, 0.6] }] }] });
      const pd = macros.map((mac) => ({ name: mac, value: Math.round(U.sum(m.vociUscita.filter((v) => (m.voci[v]?.macrocategoria || 'Altro') === mac), (v) => tot(v, y))), itemStyle: { color: macroIdx[mac] < 7 ? series(macroIdx[mac]) : cv('--fg-3'), borderColor: cv('--panel'), borderWidth: 2 } })).filter((d) => d.value > 0).sort((a, b) => b.value - a.value);
      mount('ch-pie', { tooltip: { confine: true, backgroundColor: cv('--panel-2'), borderColor: cv('--line'), textStyle: { color: cv('--fg') }, formatter: (p) => `${esc(p.name)}<br><b>${eur(p.value)}</b> · ${p.percent}%` }, legend: { bottom: 0, type: 'scroll', textStyle: { color: cv('--fg-2') }, icon: 'roundRect', itemWidth: 10, itemHeight: 10 },
        series: [{ type: 'pie', radius: ['48%', '74%'], center: ['50%', '44%'], data: pd, label: { color: cv('--fg-2'), formatter: '{d}%', fontSize: 11 }, labelLine: { lineStyle: { color: cv('--line') } } }] });
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Entrate
  V.entrate = () => {
    const m = state.model, ys = m.years;
    const tot = (v, yy) => U.sum(m.flussi.filter((f) => f.anno === yy), (f) => f.ent[v] || 0);
    const rows = m.vociEntrata.map((v) => Object.assign({ voce: v, macro: m.voci[v]?.macrocategoria, meta: m.voci[v] }, Object.fromEntries(ys.map((yy) => [yy, tot(v, yy)])))).sort((a, b) => b[ys[ys.length - 1]] - a[ys[ys.length - 1]]);
    const macros = Array.from(new Set(m.vociEntrata.map((v) => m.voci[v]?.macrocategoria || 'Altro')));
    const regolaTxt = (meta) => { if (!meta || meta.regola === 'tabella') return 'da tabella'; const p = +meta.parametro; if (meta.regola === 'lineare') return `${p >= 0 ? '+' : '−'}€ ${nf0.format(Math.abs(p))}/mese${+meta.minimo ? ', min ' + eurK(+meta.minimo) : ''}`; if (meta.regola === 'composto') return `${p >= 0 ? '+' : '−'}${(Math.abs(p) * 100).toLocaleString('it-IT', { maximumFractionDigits: 2 })}% /mese`; return 'fisso'; };
    const first = m.flussi[0], last = m.flussi[m.flussi.length - 1];
    const html = `
      <div class="kpis">
        ${kpi('Totale flussi del periodo', eurK(U.sum(m.flussi, (f) => f.entrate)), `${m.flussi.length} mensilità`)}
        ${kpi('Media mensile', eurK(U.avg(m.flussi.map((f) => f.entrate))), 'IVA inclusa')}
        ${kpi(`Crescita ${meseLbl(first.mese)} → ${meseLbl(last.mese)}`, pct(last.entrate / first.entrate - 1, 0), `${eurK(first.entrate)} → ${eurK(last.entrate)}`)}
        ${kpi('Categorie', String(m.vociEntrata.length), `${macros.length} canali`)}
        ${kpi(`Wholesale ${ys[ys.length - 1]}`, eurK(U.sum(rows.filter((r) => r.macro === 'Wholesale'), (r) => r[ys[ys.length - 1]])), 'incassi e anticipi WHS')}
      </div>
      <div class="grid">
        ${panel('Flussi in ingresso per canale', 'mensile', '<div id="ch-in" class="chart tall"></div>', 'c8')}
        ${panel('Mix per canale', String(ys[ys.length - 1]), '<div id="ch-inpie" class="chart tall"></div>', 'c4')}
        ${panel('Matrice per categoria', 'totali annui e regola di proiezione', table([{ t: 'Categoria', k: 'voce' }, { t: 'Canale', k: 'macro' }, { t: 'Regola', v: (r) => regolaTxt(r.meta) }, ...ys.map((yy) => ({ t: String(yy), n: 1, v: (r) => eur(r[yy]), raw: (r) => r[yy] })), { t: 'CAGR', n: 1, v: (r) => (r[ys[0]] > 0 && r[ys[ys.length - 1]] > 0 ? pct(Math.pow(r[ys[ys.length - 1]] / r[ys[0]], 1 / (ys.length - 1)) - 1) : '—') }],
          rows.concat([Object.assign({ voce: '<b>Totale</b>', _cls: 'tot' }, Object.fromEntries(ys.map((yy) => [yy, U.sum(rows, (r) => r[yy])])))]), { scroll: true }), 'c12')}
      </div>`;
    const after = () => {
      const x = m.flussi.map((f) => meseLbl(f.mese));
      mount('ch-in', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: x, boundaryGap: false }), series: macros.map((mac, i) => ({ name: mac, type: 'line', stack: 'e', data: m.flussi.map((f) => U.sum(Object.entries(f.ent), ([v, val]) => ((m.voci[v]?.macrocategoria || 'Altro') === mac ? val : 0))), symbol: 'none', smooth: 0.2, lineStyle: { width: 1, color: series(i + 2) }, areaStyle: { color: series(i + 2), opacity: 0.75 }, itemStyle: { color: series(i + 2) } })) }));
      const yy = ys[ys.length - 1];
      mount('ch-inpie', { tooltip: { confine: true, backgroundColor: cv('--panel-2'), borderColor: cv('--line'), textStyle: { color: cv('--fg') }, formatter: (p) => `${esc(p.name)}<br><b>${eur(p.value)}</b> · ${p.percent}%` }, legend: { bottom: 0, textStyle: { color: cv('--fg-2') }, icon: 'roundRect', itemWidth: 10, itemHeight: 10 },
        series: [{ type: 'pie', radius: ['48%', '74%'], center: ['50%', '45%'], data: macros.map((mac, i) => ({ name: mac, value: Math.round(U.sum(rows.filter((r) => r.macro === mac), (r) => r[yy])), itemStyle: { color: series(i + 2), borderColor: cv('--panel'), borderWidth: 2 } })).filter((d) => d.value > 0), label: { color: cv('--fg-2'), formatter: '{d}%' } }] });
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Debito
  V.debito = () => {
    const m = state.model, F = m.finanziamenti.filter((f) => f.debito_residuo > 0 || f.rateResidue > 0), bond = m.bond;
    const totRes = U.sum(F, (f) => f.debito_residuo);
    const extraBce = U.sum(m.years, (y) => U.sum(m.finanziamenti, (f) => f.extraBce[y] || 0));
    const intY = (y) => U.sum(m.finanziamenti, (f) => f.interessiAnno[y] || 0);
    const fidiCat = Object.entries(m.fidiTot);
    const html = `
      <div class="kpis">
        ${kpi('Debito residuo finanziamenti', eurK(totRes), `al ${new Date((F[0]?.data_residuo || '2026-07-31') + 'T12:00').toLocaleDateString('it-IT')} · ${F.length} contratti attivi`)}
        ${kpi('Rata media mensile', eurK(bond.rataMediaPrima), 'nov 2026 – ott 2027')}
        ${kpi('Interessi su mutui stimati', eurK(U.sum(m.years, intY)), `${m.years[0]}–${m.years[m.years.length - 1]} · ammortamento per contratto`)}
        ${kpi(`Shock BCE +${pct(+m.P.shock_bce, 2)}`, eurK(extraBce), 'maggiori interessi sui contratti Euribor')}
        ${kpi('Utilizzo fidi autoliquidanti', pct((m.fidiTot['Autoliquidante']?.utilizzato || 0) / (m.fidiTot['Autoliquidante']?.accordato || 1), 0), `${eurK(m.fidiTot['Autoliquidante']?.utilizzato)} su ${eurK(m.fidiTot['Autoliquidante']?.accordato)}`)}
      </div>
      <div class="grid">
        ${panel('Rate mensili dei finanziamenti', 'per banca', '<div id="ch-rate" class="chart tall"></div>', 'c8')}
        ${panel('Debito residuo stimato', 'somma degli ammortamenti per contratto vs debito M/L del piano', '<div id="ch-res" class="chart tall"></div>', 'c4')}
        <section class="panel c12 fade-in"><div class="panel-h"><h2>Ottimizzazione estinzioni con bond</h2><span class="hint">selezione che massimizza la riduzione della rata media entro il budget</span></div>
          <div class="controls">
            <div class="ctl"><label for="bd-imp">Importo bond<output>${eur(bond.importo)}</output></label><input type="range" id="bd-imp" min="0" max="3000000" step="50000" value="${bond.importo}"></div>
            <div class="ctl"><label for="bd-tr">Liquidità trattenuta<output>${eur(bond.trattenuta)}</output></label><input type="range" id="bd-tr" min="0" max="1000000" step="25000" value="${bond.trattenuta}"></div>
          </div>
          <div class="stat-row">
            <div class="stat"><span class="l">Budget estinzioni</span><span class="v">${eur(bond.budget)}</span></div>
            <div class="stat"><span class="l">Capitale utilizzato</span><span class="v">${eur(bond.capitaleUtilizzato)}</span></div>
            <div class="stat"><span class="l">Budget residuo</span><span class="v">${eur(bond.residuo)}</span></div>
            <div class="stat"><span class="l">Rata media prima</span><span class="v">${eur(bond.rataMediaPrima)}</span></div>
            <div class="stat"><span class="l">Riduzione media mensile</span><span class="v up">${eur(bond.riduzione)}</span></div>
            <div class="stat"><span class="l">Rata media dopo</span><span class="v">${eur(bond.rataMediaDopo)}</span></div>
          </div>
          ${table([{ t: 'Priorità', v: (f) => f._i }, { t: 'Finanziamento', k: 'id' }, { t: 'Banca', k: 'banca' }, { t: 'Contratto', k: 'contratto' }, { t: 'Ultima rata', v: (f) => (f.ultimaRata ? meseLbl(f.ultimaRata) : '—') }, { t: 'Capitale stimato 31/10', n: 1, v: (f) => eur(f.capitaleStimato) }, { t: 'Rata media eliminata', n: 1, v: (f) => eur(f.rataMedia) }, { t: '€/mese per €100k', n: 1, v: (f) => nf0.format(f.efficienza) }],
            bond.scelti.map((f, i) => Object.assign({}, f, { _i: i + 1 })).concat([{ _cls: 'tot', _i: '', id: 'Totale portafoglio', capitaleStimato: bond.capitaleUtilizzato, rataMedia: bond.riduzione, efficienza: bond.capitaleUtilizzato ? bond.riduzione / bond.capitaleUtilizzato * 1e5 : 0 }]))}
          <p class="note">Metodo del file: capitale al 31/10/2026 = residuo al 31/07/2026 meno ${pct(+m.P.quota_capitale_rate, 0)} delle rate ago–ott; beneficio = rata media nov 2026 – ott 2027. Escluse penali, dietimi e spese: chiedere i conteggi estintivi alle banche.</p></section>
        ${panel('Contratti di finanziamento', 'interessi stimati per anno con ammortamento francese sul residuo', table([
          { t: 'ID', k: 'id' }, { t: 'Banca', k: 'banca' }, { t: 'Contratto', k: 'contratto' }, { t: 'Natura', k: 'natura' }, { t: 'Tasso', n: 1, v: (f) => pct(f.tasso_annuo, 2) }, { t: 'Indicizzazione', v: (f) => (f.tipo_tasso === 'variabile' ? `<span class="pill warn">${esc(f.indicizzazione)}</span>` : '<span class="pill neutral">fisso/contratto</span>') },
          { t: 'Importo', n: 1, v: (f) => eur(f.importo) }, { t: 'Residuo', n: 1, v: (f) => eur(f.debito_residuo) }, { t: 'Rate residue', n: 1, v: (f) => f.rateResidue }, { t: 'Ultima rata', v: (f) => (f.ultimaRata ? meseLbl(f.ultimaRata) : '—') },
          ...m.years.map((y) => ({ t: 'Int. ' + y, n: 1, v: (f) => eur(f.interessiAnno[y] || 0) })), { t: 'Extra BCE', n: 1, v: (f) => eur(U.sum(m.years, (y) => f.extraBce[y] || 0)) },
        ], F, { scroll: true }), 'c12')}
        ${panel('Linee di credito', 'accordato vs utilizzato', '<div id="ch-fidi" class="chart"></div>', 'c7')}
        ${panel('Riepilogo fidi', '', table([{ t: 'Categoria', v: (r) => r[0] }, { t: 'Accordato', n: 1, v: (r) => eur(r[1].accordato) }, { t: 'Utilizzato', n: 1, v: (r) => eur(r[1].utilizzato) }, { t: 'Disponibile', n: 1, v: (r) => eur(r[1].accordato - r[1].utilizzato) }, { t: 'Utilizzo', v: (r) => { const u = r[1].accordato ? r[1].utilizzato / r[1].accordato : 0; return `<div class="bar-cell"><i style="width:${Math.min(100, u * 100)}px;background:${u > 0.9 ? 'var(--bad)' : u > 0.75 ? 'var(--warn)' : 'var(--good)'}"></i><span>${pct(u, 0)}</span></div>`; } }], fidiCat), 'c5')}
      </div>`;
    const after = () => {
      const setB = (k, v) => { state.scenario.bond[k] = v; persistScenario(); recompute(); };
      $('#bd-imp').addEventListener('change', (e) => setB('importo', +e.target.value));
      $('#bd-tr').addEventListener('change', (e) => setB('trattenuta', +e.target.value));
      const rm = m.rateMensili.filter((r) => r.mese >= '2026-01-01' && r.mese <= '2031-12-01');
      const banche = Array.from(new Set(m.finanziamenti.map((f) => f.banca)));
      const bt = banche.map((b) => ({ b, t: U.sum(rm, (r) => r.perBanca[b] || 0) })).sort((a, b) => b.t - a.t).map((x) => x.b);
      const top = bt.slice(0, 7), rest = bt.slice(7);
      const sers = top.map((b, i) => ({ name: b, type: 'bar', stack: 'r', data: rm.map((r) => r.perBanca[b] || 0), itemStyle: { color: series(i), borderColor: cv('--panel'), borderWidth: 0.5 }, barMaxWidth: 14 }));
      if (rest.length) sers.push({ name: 'Altre banche', type: 'bar', stack: 'r', data: rm.map((r) => U.sum(rest, (b) => r.perBanca[b] || 0)), itemStyle: { color: cv('--fg-3') }, barMaxWidth: 14 });
      mount('ch-rate', baseOpt({ legend: Object.assign(baseOpt().legend, { type: 'scroll' }), xAxis: Object.assign(baseOpt().xAxis, { data: rm.map((r) => meseLbl(r.mese)) }), series: sers }));
      const ms = Array.from(new Set(m.finanziamenti.flatMap((f) => f.schedule.map((s) => s.mese)))).sort();
      const resBy = ms.map((mm) => U.sum(m.finanziamenti, (f) => { const s = f.schedule.filter((x) => x.mese <= mm); return s.length ? s[s.length - 1].residuo : f.debito_residuo; }));
      const plan = ms.map((mm) => { const f = m.modello.find((x) => x.mese === mm); return f ? f.debito : null; });
      mount('ch-res', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: ms.map(meseLbl) }), series: [lineS('Residuo finanziamenti', resBy, 0, { areaStyle: area(series(0)) }), lineS('Debito M/L del piano', plan, 1, { connectNulls: false })] }));
      const fidi = m.fidi.filter((r) => r.accordato > 0);
      mount('ch-fidi', baseOpt({ grid: { left: 6, right: 20, top: 36, bottom: 6, containLabel: true }, xAxis: { type: 'value', axisLabel: { color: cv('--fg-3'), formatter: axisK }, splitLine: { lineStyle: { color: cv('--line-soft') } } }, yAxis: { type: 'category', data: fidi.map((r) => `${r.banca} · ${r.forma_tecnica}`), axisLabel: { color: cv('--fg-3'), fontSize: 10.5 }, axisTick: { show: false }, axisLine: { lineStyle: { color: cv('--line-soft') } } },
        series: [{ name: 'Accordato', type: 'bar', data: fidi.map((r) => r.accordato), barGap: '-100%', itemStyle: { color: cv('--line'), borderRadius: [0, 4, 4, 0] }, barMaxWidth: 14 }, { name: 'Utilizzato', type: 'bar', data: fidi.map((r) => r.utilizzato), itemStyle: { color: (p) => (fidi[p.dataIndex].utilizzato / fidi[p.dataIndex].accordato > 0.9 ? cv('--bad') : series(0)), borderRadius: [0, 4, 4, 0] }, barMaxWidth: 14 }] }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Finanziamenti (piano per contratto + Excel)
  const URL_FIN = CFG.archivioFinanziamenti === undefined ? '../admin/api/ifm/finanziamenti' : CFG.archivioFinanziamenti;
  V.finanziamenti = () => {
    const m = state.model;
    const F = m.finanziamenti.filter((f) => f.schedule.some((s) => s.rata > 0) || f.debito_residuo > 0);
    const sel = F.find((f) => f.id === state.sub.fin) || F[0];
    const righe = sel ? sel.schedule.filter((s) => s.rata > 0 || s.interessi > 0) : [];
    const anni = Array.from(new Set(righe.map((s) => U.yearOf(s.mese)))).sort();
    const perAnno = anni.map((y) => { const r = righe.filter((s) => U.yearOf(s.mese) === y); return { anno: y, rate: r.length, rata: U.sum(r, (s) => s.rata), interessi: U.sum(r, (s) => s.interessi), quota: U.sum(r, (s) => s.quota), residuo: r[r.length - 1].residuo, reali: r.filter((s) => s.reale).length }; });
    const conPiano = (f) => f.schedule.filter((s) => s.reale).length;
    const fonte = (s) => (s.reale ? '<span class="pill good">Piano banca</span>' : '<span class="pill neutral">Stima</span>');
    const html = `
      <div class="kpis">
        ${kpi('Contratti', F.length, `${F.filter((f) => conPiano(f) > 0).length} con il piano della banca`)}
        ${kpi('Debito residuo', eurK(U.sum(F, (f) => f.debito_residuo)), `al ${new Date((F[0]?.data_residuo || '2026-07-31') + 'T12:00').toLocaleDateString('it-IT')}`)}
        ${kpi('Interessi futuri', eurK(U.sum(F, (f) => U.sum(f.schedule, (s) => s.interessi))), 'tutti i contratti, dalle rate successive al residuo')}
        ${kpi('Quota capitale futura', eurK(U.sum(F, (f) => U.sum(f.schedule, (s) => s.quota))), 'rimborso del debito con le rate')}
      </div>
      <div class="grid">
        ${panel('Aggiorna da Excel', 'contratti e rate con interessi e quota capitale', `
          <div class="row" style="gap:8px;flex-wrap:wrap">
            <a class="btn" href="${esc(URL_FIN + '/modello')}">${icon('down')} Scarica il modello Excel</a>
            <label class="btn primary" for="fin-file">${icon('up')} Carica l’Excel compilato</label>
            <input type="file" id="fin-file" accept=".xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" hidden>
          </div>
          <p class="note">Il modello contiene già i dati attuali. Una riga per contratto nel foglio <b>Finanziamenti</b> e una per rata nel foglio <b>Rate</b> (mese, rata, quota interessi, quota capitale). I contratti del file si aggiornano o si aggiungono, gli altri restano come sono; prima di salvare vedi le differenze.</p>
          <div id="fin-esito"></div>`, 'c12')}
        ${panel('Piano del finanziamento', sel ? `${esc(sel.banca)} · contratto ${esc(sel.contratto || '—')} · tasso ${pct(sel.tasso_annuo, 2)} ${sel.tipo_tasso === 'variabile' ? '(variabile)' : ''}` : '', `
          <div class="row"><label for="fin-sel" class="note">Finanziamento</label><select id="fin-sel" style="max-width:360px">${F.map((f) => `<option value="${esc(f.id)}" ${f === sel ? 'selected' : ''}>${esc(f.id)} · ${esc(f.banca)} · residuo ${eur(f.debito_residuo)}${conPiano(f) ? ' · piano banca' : ''}</option>`).join('')}</select></div>` +
          (sel ? table([{ t: 'Anno', k: 'anno' }, { t: 'Rate', n: 1, k: 'rate' }, { t: 'Totale rate', n: 1, v: (r) => eur(r.rata) }, { t: 'Interessi', n: 1, v: (r) => eur(r.interessi) }, { t: 'Quota capitale', n: 1, v: (r) => eur(r.quota) }, { t: 'Residuo a fine anno', n: 1, v: (r) => eur(r.residuo) }, { t: 'Dal piano banca', n: 1, v: (r) => `${r.reali} / ${r.rate}` }],
            perAnno.concat(perAnno.length ? [{ _cls: 'tot', anno: 'Totale', rate: U.sum(perAnno, (r) => r.rate), rata: U.sum(perAnno, (r) => r.rata), interessi: U.sum(perAnno, (r) => r.interessi), quota: U.sum(perAnno, (r) => r.quota), residuo: righe.length ? righe[righe.length - 1].residuo : 0, reali: U.sum(perAnno, (r) => r.reali) }] : [])) +
            table([{ t: 'Mese', v: (s) => meseLbl(s.mese) }, { t: 'Rata', n: 1, v: (s) => eur(s.rata) }, { t: 'Interessi', n: 1, v: (s) => eur(s.interessi) }, { t: 'Quota capitale', n: 1, v: (s) => eur(s.quota) }, { t: 'Debito residuo', n: 1, v: (s) => eur(s.residuo) }, { t: 'Fonte', v: fonte }], righe, { scroll: true }) : '<p class="note">Nessun finanziamento.</p>') +
          `<p class="note">Le rate partono dal mese successivo alla data del debito residuo. <b>Piano banca</b> = interessi e quota capitale caricati dall’Excel; <b>Stima</b> = interessi calcolati sul debito residuo × tasso / 12 e quota capitale = rata − interessi.</p>`, 'c12')}
      </div>`;
    const after = () => {
      $('#fin-sel')?.addEventListener('change', (e) => { state.sub.fin = e.target.value; render(); });
      const box = $('#fin-esito');
      const invia = async (file, conferma) => {
        const r = await fetch(`${URL_FIN}/excel?conferma=${conferma ? 'true' : 'false'}&nome=${encodeURIComponent(file.name)}`, { method: 'POST', credentials: 'same-origin', redirect: 'manual', headers: { 'Content-Type': 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', Accept: 'application/json' }, body: file });
        if (r.type === 'opaqueredirect' || r.status === 401 || (r.status >= 300 && r.status < 400)) throw new Error('Sessione del back office scaduta: accedi di nuovo');
        if (r.status === 403) throw new Error('Richiesta rifiutata (403): ricarica la pagina e riprova');
        let j = null; try { j = await r.json(); } catch (e) { /* risposta non JSON */ }
        if (!r.ok) { const e = new Error((j && j.errori) ? '' : `Il server ha risposto ${r.status}${j && (j.detail || j.title) ? ': ' + (j.detail || j.title) : ''}`); e.errori = j && j.errori; e.altri = j && j.altri; throw e; }
        return j;
      };
      const mostraErrori = (e) => { box.innerHTML = `<div><p><span class="pill bad">Il file non è stato salvato</span></p>${e.errori ? `<ul class="note">${e.errori.map((x) => `<li>${esc(x)}</li>`).join('')}</ul>${e.altri ? `<p class="note">… e altri ${e.altri} errori.</p>` : ''}` : `<p class="note">${esc(e.message)}</p>`}</div>`; };
      const statoPill = (s) => (s === 'nuovo' ? '<span class="pill good">Nuovo</span>' : s === 'modificato' ? '<span class="pill warn">Modificato</span>' : '<span class="pill neutral">Invariato</span>');
      $('#fin-file')?.addEventListener('change', async (ev) => {
        const file = ev.target.files && ev.target.files[0]; ev.target.value = '';
        if (!file) return;
        box.innerHTML = '<p class="note">Lettura del file…</p>';
        try {
          const j = await invia(file, false);
          box.innerHTML = `<h3 style="margin:14px 0 6px">Differenze rispetto ai dati attuali · ${esc(file.name)}</h3>` +
            table([{ t: 'ID', k: 'id' }, { t: 'Banca', v: (c) => esc(c.banca || '') }, { t: 'Stato', v: (c) => statoPill(c.stato) },
              { t: 'Campi cambiati', v: (c) => (c.campi || []).map((x) => `${esc(x.colonna)}: ${esc(x.prima ?? '—')} → <b>${esc(x.dopo ?? '—')}</b>`).join('<br>') || '—' },
              { t: 'Rate prima → dopo', n: 1, v: (c) => (c.rateNelFile ? `${c.ratePrima} → ${c.rateDopo}` : `${c.ratePrima} (non nel file)`) },
              { t: 'Rate cambiate', n: 1, v: (c) => (c.rateNelFile ? c.rateCambiate : '—') }, { t: 'Con interessi e capitale', n: 1, v: (c) => (c.rateNelFile ? c.rateConPiano : '—') }], j.contratti, { scroll: true }) +
            `<p class="note">${j.nonNelFile.length ? `Contratti non presenti nel file, che restano come sono: ${j.nonNelFile.map(esc).join(', ')}.` : ''}</p>` +
            `<div class="row" style="gap:8px">${j.modifiche ? `<button class="btn primary" id="fin-ok">${icon('up')} Conferma e salva nel database</button>` : '<span class="pill neutral">Nessuna differenza: non c’è niente da salvare</span>'}<button class="btn ghost" id="fin-no">Annulla</button></div>`;
          $('#fin-no').addEventListener('click', () => { box.innerHTML = ''; });
          $('#fin-ok')?.addEventListener('click', async (e2) => {
            e2.target.disabled = true;
            try { const k = await invia(file, true); if (k.salvato) { toast('Finanziamenti aggiornati nel database'); boot(); } else box.innerHTML = '<p class="note">Nessuna modifica salvata.</p>'; }
            catch (err) { mostraErrori(err); }
          });
        } catch (err) { mostraErrori(err); }
      });
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Fiscale
  V.fiscale = () => {
    const m = state.model, fz = m.fiscale;
    const allPlans = [{ nome: 'Avviso bonario 2026', piano: fz.pianoAvviso2026 }].concat(fz.anni.map((a) => ({ nome: `Rateizzazione ${a.anno}`, piano: a.piano })));
    const html = `
      <div class="kpis">
        ${kpi('Debito erariale 2026 da rateizzare', eurK(fz.debito2026), `+${pct(+m.P.erario_sanzione_2026, 0)} sanzione · ${m.P.erario_numero_rate} rate al ${pct(+m.P.erario_tasso_2026, 0)}`)}
        ${kpi('Rata avviso bonario 2026', eurK(fz.pianoAvviso2026[0]?.rata), 'da gennaio 2027')}
        ${fz.anni.slice(0, 3).map((a) => kpi(`Debito erariale stimato ${a.anno}`, eurK(a.debito), `residuo dopo saldo corrente ${eurK(a.residuo)}`)).join('')}
      </div>
      <div class="grid">
        ${panel('Debito erariale stimato per anno', 'IVA netta trimestrale + IRES/IRAP nette del credito R&S', table([
          { t: 'Anno', k: 'anno' }, { t: 'IVA netta Q1', n: 1, v: (a) => eur(a.trimestri[0].ivaNetta) }, { t: 'Q2', n: 1, v: (a) => eur(a.trimestri[1].ivaNetta) }, { t: 'Q3', n: 1, v: (a) => eur(a.trimestri[2].ivaNetta) }, { t: 'Q4', n: 1, v: (a) => eur(a.trimestri[3].ivaNetta) },
          { t: 'IRES + IRAP', n: 1, v: (a) => eur(a.imposte) }, { t: 'Debito totale', n: 1, v: (a) => `<b>${eur(a.debito)}</b>` }, { t: 'Saldo corrente', n: 1, v: (a) => eur(a.saldoCorrente) }, { t: 'Residuo da rateizzare', n: 1, v: (a) => eur(a.residuo) }, { t: `Rata (${m.P.erario_numero_rate} mesi da set.)`, n: 1, v: (a) => eur(a.rata) },
        ], fz.anni), 'c12')}
        ${panel('Esborso mensile dei piani fiscali', 'rata totale dei piani calcolati (francese)', '<div id="ch-fp" class="chart tall"></div>', 'c8')}
        ${panel('Copertura del debito tributario', 'pagamenti nell’anno / nuovo debito maturato', '<div id="ch-cov" class="chart tall"></div>', 'c4')}
        ${panel('Pagamenti tributari pianificati', 'dalle uscite mensili', table([
          { t: 'Anno', k: 'anno' }, { t: 'Saldo corrente', n: 1, v: (a) => eur(a.pagamenti.saldoCorrente) }, { t: 'Rottamazione', n: 1, v: (a) => eur(a.pagamenti.rottamazione) }, { t: 'Rateizzazione preesistente', n: 1, v: (a) => eur(a.pagamenti.rateizzazione) }, { t: 'Nuovi piani · capitale', n: 1, v: (a) => eur(a.pagamenti.nuoviPiani) }, { t: 'F24', n: 1, v: (a) => eur(a.pagamenti.f24) },
          { t: 'Totale saldato', n: 1, v: (a) => `<b>${eur(a.pagati)}</b>` }, { t: 'Nuovo debito', n: 1, v: (a) => eur(a.debito) }, { t: 'Copertura', n: 1, v: (a) => `<span class="pill ${a.copertura >= 1 ? 'good' : a.copertura >= 0.7 ? 'warn' : 'bad'}">${pct(a.copertura, 0)}</span>` }, { t: 'Residuo', n: 1, v: (a) => eur(a.debito - a.pagati), raw: (a) => a.debito - a.pagati },
        ], fz.anni), 'c12')}
        ${panel('Debito erariale 2026', 'valori forniti, non ancora in piani rateali', table([{ t: 'Componente', k: 'componente' }, { t: 'Periodo', k: 'periodo' }, { t: 'Importo', n: 1, v: (r) => eur(+r.importo) }, { t: 'Quota', n: 1, v: (r) => pct(+r.importo / fz.debito2026, 0) }, { t: 'Stato', k: 'stato' }], fz.voci2026.concat([{ _cls: 'tot', componente: 'Totale', importo: fz.debito2026 }])), 'c5')}
        ${panel('Piano di ammortamento', 'prime 24 rate di ogni piano', `<div class="row"><select id="fz-p" style="max-width:280px">${allPlans.map((p, i) => `<option value="${i}" ${(state.sub.fzp || 0) == i ? 'selected' : ''}>${p.nome}</option>`).join('')}</select></div>` + table([{ t: 'N.', k: 'n' }, { t: 'Mese', v: (r) => meseLbl(r.mese) }, { t: 'Debito iniziale', n: 1, v: (r) => eur(r.debitoIniziale) }, { t: 'Rata', n: 1, v: (r) => eur(r.rata) }, { t: 'Interessi', n: 1, v: (r) => eur(r.interessi) }, { t: 'Quota capitale', n: 1, v: (r) => eur(r.quotaCapitale) }, { t: 'Residuo', n: 1, v: (r) => eur(r.debitoResiduo) }], (allPlans[state.sub.fzp || 0]?.piano || []).slice(0, 24), { scroll: true }), 'c7')}
      </div>`;
    const after = () => {
      $('#fz-p').addEventListener('change', (e) => { state.sub.fzp = +e.target.value; render(); });
      const months = []; for (let mm = '2027-01-01'; mm <= '2036-12-01'; mm = U.addMonths(mm, 1)) months.push(mm);
      mount('ch-fp', baseOpt({ legend: Object.assign(baseOpt().legend, { type: 'scroll' }), xAxis: Object.assign(baseOpt().xAxis, { data: months.map(meseLbl) }), series: allPlans.map((p, i) => { const idx = Object.fromEntries(p.piano.map((r) => [r.mese, r.rata])); return { name: p.nome, type: 'bar', stack: 'p', data: months.map((mm) => idx[mm] || 0), itemStyle: { color: series(i) }, barMaxWidth: 8 }; }) }));
      mount('ch-cov', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: fz.anni.map((a) => a.anno) }), series: [bar('Pagamenti tributari', fz.anni.map((a) => a.pagati), 2), bar('Nuovo debito maturato', fz.anni.map((a) => a.debito), 7)] }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Strategia
  V.strategia = () => {
    const m = state.model, S = m.strategia, y = ysel('st');
    const sel = S.find((s) => +s.anno === y) || S[0];
    const totRimb = U.sum(S, (s) => s.rimborso_tributario + s.rimborso_bancario);
    const inp = (s, k) => `<input type="number" step="50000" data-st="${s.anno}" data-k="${k}" value="${s[k]}" aria-label="${k} ${s.anno}">`;
    const html = `
      <div class="kpis">
        ${kpi('Rimborsi anticipati complessivi', eurK(totRimb), `tributari ${eurK(U.sum(S, (s) => s.rimborso_tributario))} · bancari ${eurK(U.sum(S, (s) => s.rimborso_bancario))}`)}
        ${kpi('Liquidità post-strategia fine 2029', eurK((S.find((s) => +s.anno === 2029) || {}).liquiditaPost), 'dopo i rimborsi cumulati')}
        ${kpi('Anno stop nuove proroghe', String((S.find((s) => /cessa/i.test(s.azione || '')) || {}).anno || '—'), 'dalla colonna azione')}
        ${kpi('Anni sopra cuscinetto', `${S.filter((s) => s.margine >= 0).length} su ${S.length}`, 'liquidità post-strategia ≥ cuscinetto')}
        ${kpi('Rateizzazioni già incluse', eurK(U.sum(S, (s) => s.rateizzazioni_incluse)), 'proroghe tributarie nei flussi')}
      </div>
      <div class="grid">
        ${panel('Strategia di riduzione del debito', 'liquidità baseline, cuscinetto minimo e liquidità dopo i rimborsi', '<div id="ch-st" class="chart tall"></div>', 'c7')}
        ${panel(`Fonti e impieghi ${y}`, 'quadro sintetico annuo', '<div id="ch-fi" class="chart tall"></div>', 'c5', yearSeg('st', S.map((s) => +s.anno)))}
        ${panel('Piano per anno', 'modifica cuscinetto e rimborsi: il calcolo si aggiorna', `<div class="tbl-wrap"><table><thead><tr><th>Anno</th><th class="n">Liquidità esercizio</th><th class="n">Liquidità baseline</th><th class="n">Cuscinetto minimo</th><th class="n">Rimborso tributario</th><th class="n">Rimborso bancario</th><th class="n">Liquidità post</th><th class="n">Margine</th><th class="n">Rateizz. incluse</th><th class="n">Rate M/L</th><th>Azione</th></tr></thead><tbody>
          ${S.map((s) => `<tr><td>${s.anno}</td><td class="n">${eur(s.liquidita_esercizio)}</td><td class="n">${eur(s.liquiditaBaseline)}</td><td class="n">${inp(s, 'cuscinetto_minimo')}</td><td class="n">${inp(s, 'rimborso_tributario')}</td><td class="n">${inp(s, 'rimborso_bancario')}</td><td class="n"><b>${eur(s.liquiditaPost)}</b></td><td class="n ${s.margine < 0 ? 'neg' : 'pos'}">${eur(s.margine)}</td><td class="n">${eur(s.rateizzazioni_incluse)}</td><td class="n">${eur(s.rate_ml_ordinarie)}</td><td style="white-space:normal;min-width:260px">${esc(s.azione || '')}</td></tr>`).join('')}
          </tbody></table></div>`, 'c12')}
        ${panel('Raccomandazione operativa', '', `<div class="list">${S.map((s) => `<div class="callout ${s.margine >= 0 ? 'good' : 'warn'}"><b>${s.anno}</b> · ${esc(s.azione || '')} Liquidità post-strategia ${eur(s.liquiditaPost)}, ${s.margine >= 0 ? 'sopra' : 'sotto'} il cuscinetto di ${eur(s.cuscinetto_minimo)}.</div>`).join('')}</div>`, 'c12')}
      </div>`;
    const after = () => {
      $$('[data-st]').forEach((el) => el.addEventListener('change', () => { const a = el.dataset.st; state.scenario.strategia[a] = state.scenario.strategia[a] || {}; state.scenario.strategia[a][el.dataset.k] = +el.value; persistScenario(); recompute(); }));
      const x = S.map((s) => String(s.anno));
      mount('ch-st', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: x }), series: [bar('Liquidità baseline', S.map((s) => s.liquiditaBaseline), 0), bar('Liquidità post-strategia', S.map((s) => s.liquiditaPost), 2), lineS('Cuscinetto minimo', S.map((s) => s.cuscinetto_minimo), 3, { showSymbol: true, smooth: false, lineStyle: { width: 2, color: series(3), type: [5, 3] } }), bar('Rimborsi anticipati', S.map((s) => s.rimborso_tributario + s.rimborso_bancario), 7)] }));
      const vv = (sel.voci || []).slice().sort((a, b) => a.importo - b.importo);
      mount('ch-fi', baseOpt({ legend: { show: false }, grid: { left: 6, right: 24, top: 10, bottom: 6, containLabel: true }, xAxis: { type: 'value', axisLabel: { color: cv('--fg-3'), formatter: axisK }, splitLine: { lineStyle: { color: cv('--line-soft') } } }, yAxis: { type: 'category', data: vv.map((v) => v.voce), axisLabel: { color: cv('--fg-3'), fontSize: 10.5 }, axisTick: { show: false }, axisLine: { lineStyle: { color: cv('--line-soft') } } }, tooltip: Object.assign(baseOpt().tooltip, { trigger: 'item' }),
        series: [{ type: 'bar', name: 'Importo', data: vv.map((v) => v.importo), barMaxWidth: 12, itemStyle: { borderRadius: 3, color: (p) => (p.value >= 0 ? cv('--good') : series(1)) } }] }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Tesoreria
  V.operazioni = () => {
    const m = state.model, T = m.tesoreria;
    const mesi = Array.from(new Set(T.map((g) => g.data.slice(0, 7))));
    const mm = state.sub.tm && mesi.includes(state.sub.tm) ? state.sub.tm : mesi[0];
    const G = T.filter((g) => g.data.startsWith(mm));
    const voci = {}; G.forEach((g) => g.voci.forEach((v) => { const k = v.sezione + '|' + v.voce; voci[k] = (voci[k] || 0) + +v.importo; }));
    const top = (sez) => Object.entries(voci).filter(([k]) => k.startsWith(sez)).map(([k, v]) => ({ voce: k.split('|')[1], v })).sort((a, b) => b.v - a.v);
    const ent = top('Entrate'), usc = top('Uscite');
    const minG = G.reduce((a, g) => (g.saldo != null && (a == null || g.saldo < a.saldo) ? g : a), null);
    const banche = Array.from(new Set(G.flatMap((g) => Object.keys(g.castelletti))));
    const html = `
      <div class="callout good" style="margin-bottom:16px">Per cambiare gli importi giorno per giorno usa la <b>Tesoreria giornaliera</b>: una griglia come in Excel, da oggi a +3 mesi, le celle che modifichi si salvano nel database e ricalcolano saldo e castelletti. <a class="btn primary" href="#tesoreria">Apri la griglia</a></div>
      <div class="grid" style="margin-bottom:16px">${opsPanel()}</div>
      <div class="row"><div class="seg" role="group" aria-label="Mese">${mesi.map((x) => `<button data-tm="${x}" aria-pressed="${x === mm}">${meseLbl(x + '-01')}</button>`).join('')}</div><span class="note">Pianificazione AFC Evolution · ${T.length} giorni lavorativi pianificati</span></div>
      <div class="kpis">
        ${kpi('Entrate del mese', eurK(U.sum(G, (g) => g.entrate)), `${ent.length} canali di incasso`)}
        ${kpi('Uscite del mese', eurK(U.sum(G, (g) => g.uscite)), `${usc.length} voci di pagamento`)}
        ${kpi('Saldo di cassa a fine mese', eurK([...G].reverse().find((g) => g.saldo != null)?.saldo), `apertura ${eurK(G.find((g) => g.saldo != null)?.saldo)}`)}
        ${kpi('Saldo minimo', eurK(minG?.saldo), minG ? dayLbl(minG.data) : '')}
        ${kpi('Utilizzo castelletto', eurK(U.sum(G, (g) => g.utilizzo)), 'anticipi presentati nel mese')}
      </div>
      <div class="grid">
        ${panel('Cassa giorno per giorno', 'entrate e uscite giornaliere, saldo di cassa', '<div id="ch-tg" class="chart tall"></div>', 'c8')}
        ${panel('Castelletti per banca', 'disponibilità a fine giornata', '<div id="ch-cast" class="chart tall"></div>', 'c4')}
        ${panel('Principali incassi del mese', '', table([{ t: 'Canale', k: 'voce' }, { t: 'Importo', n: 1, v: (r) => eur(r.v) }, { t: 'Quota', v: (r) => `<div class="bar-cell"><i style="width:${Math.round(r.v / (ent[0]?.v || 1) * 110)}px;background:var(--good)"></i><span>${pct(r.v / U.sum(ent, (e) => e.v), 0)}</span></div>` }], ent.slice(0, 12)), 'c6')}
        ${panel('Principali pagamenti del mese', '', table([{ t: 'Voce', k: 'voce' }, { t: 'Importo', n: 1, v: (r) => eur(r.v) }, { t: 'Quota', v: (r) => `<div class="bar-cell"><i style="width:${Math.round(r.v / (usc[0]?.v || 1) * 110)}px;background:var(--s2)"></i><span>${pct(r.v / U.sum(usc, (e) => e.v), 0)}</span></div>` }], usc.slice(0, 12)), 'c6')}
        ${panel('Giornale di tesoreria', 'una riga per giorno', table([{ t: 'Giorno', v: (g) => dayLbl(g.data) }, { t: 'Entrate', n: 1, v: (g) => eur(g.entrate) }, { t: 'Uscite', n: 1, v: (g) => eur(g.uscite) }, { t: 'Netto', n: 1, v: (g) => eur(g.entrate - g.uscite), raw: (g) => g.entrate - g.uscite }, { t: 'Saldo cassa', n: 1, v: (g) => eur(g.saldo), raw: (g) => g.saldo }, { t: 'Utilizzo castelletto', n: 1, v: (g) => eur(g.utilizzo) }, ...banche.map((b) => ({ t: b, n: 1, v: (g) => eur(g.castelletti[b]) }))], G, { scroll: true }), 'c12')}
      </div>`;
    const after = () => {
      $$('[data-tm]').forEach((b) => b.addEventListener('click', () => { state.sub.tm = b.dataset.tm; render(); }));
      bindOpsPanel();
      const x = G.map((g) => dayLbl(g.data));
      const PR = prospettiva(), conMap = {}; PR.serie.forEach((z) => (conMap[z.data] = z.con)); const extra = PR.ops.length ? [lineS('Saldo con operazioni', G.map((g) => conMap[g.data] ?? null), 6, { showSymbol: true, lineStyle: { width: 2, color: series(6), type: [5, 3] }, itemStyle: { color: series(6) } })] : [];
      mount('ch-tg', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: x }), series: [bar('Entrate', G.map((g) => g.entrate), 2, { barMaxWidth: 12 }), bar('Uscite', G.map((g) => -g.uscite), 1, { barMaxWidth: 12, itemStyle: { color: series(1), borderRadius: [0, 0, 4, 4] } }), lineS('Saldo cassa', G.map((g) => g.saldo), 0, { showSymbol: true, areaStyle: area(series(0)) }), ...extra] }));
      mount('ch-cast', baseOpt({ legend: Object.assign(baseOpt().legend, { type: 'scroll' }), xAxis: Object.assign(baseOpt().xAxis, { data: x, boundaryGap: false }), series: banche.map((b, i) => ({ name: b, type: 'line', stack: 'c', data: G.map((g) => g.castelletti[b] ?? null), symbol: 'none', lineStyle: { width: 1, color: series(i) }, areaStyle: { color: series(i), opacity: 0.7 }, itemStyle: { color: series(i) } })) }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Fornitori
  V.fornitori = () => {
    const m = state.model, q = (state.sub.fq || '').toLowerCase();
    const F = m.fornitori.filter((f) => !q || f.ragione_sociale.toLowerCase().includes(q)).sort((a, b) => a.saldo - b.saldo);
    const debito = U.sum(m.fornitori.filter((f) => f.saldo < 0), (f) => -f.saldo);
    const top = m.fornitori.filter((f) => f.saldo < 0).sort((a, b) => a.saldo - b.saldo);
    const top5 = U.sum(top.slice(0, 5), (f) => -f.saldo);
    const html = `
      <div class="kpis">
        ${kpi('Debito verso fornitori', eurK(debito), `${top.length} fornitori con saldo a debito`)}
        ${kpi('Concentrazione top 5', pct(top5 / debito, 0), top.slice(0, 3).map((f) => esc(f.ragione_sociale.split(' ')[0])).join(', '))}
        ${kpi('Pagamenti da effettuare', eurK(U.sum(m.fornitori, (f) => f.pagamenti_da_effettuare)), 'già programmati')}
        ${kpi('Fatture in arrivo', eurK(U.sum(m.fornitori, (f) => f.fatture_in_arrivo)), 'stimate')}
        ${kpi('Note di credito attese', eurK(U.sum(m.fornitori, (f) => f.note_credito_da_ricevere)), 'da ricevere')}
      </div>
      <div class="grid">
        ${panel('Principali esposizioni', 'saldo contabile, rettificato e prospettico · top 12', '<div id="ch-forn" class="chart xl"></div>', 'c12')}
        ${panel('Situazione fornitori', `${F.length} righe`, `<div class="row"><input type="text" id="fq" placeholder="Cerca fornitore…" value="${esc(state.sub.fq || '')}" style="max-width:320px"></div>` + table([
          { t: 'Fornitore', k: 'ragione_sociale' }, { t: 'Saldo', n: 1, v: (f) => eur(f.saldo), raw: (f) => f.saldo }, { t: 'Rettificato', n: 1, v: (f) => eur(f.saldo_rettificato), raw: (f) => f.saldo_rettificato }, { t: 'Prospettico', n: 1, v: (f) => eur(f.saldo_prospettico), raw: (f) => f.saldo_prospettico },
          { t: 'Non registrati', n: 1, v: (f) => eur(f.pagamenti_non_registrati) }, { t: 'Da effettuare', n: 1, v: (f) => eur(f.pagamenti_da_effettuare) }, { t: 'NC attese', n: 1, v: (f) => eur(f.note_credito_da_ricevere) }, { t: 'Fatture in arrivo', n: 1, v: (f) => eur(f.fatture_in_arrivo) }, { t: 'Note', v: (f) => esc(f.note) },
        ], F, { scroll: true }), 'c12')}
      </div>`;
    const after = () => {
      const el = $('#fq'); el.addEventListener('input', () => { state.sub.fq = el.value; clearTimeout(el._t); el._t = setTimeout(() => { render(); const n2 = $('#fq'); n2.focus(); n2.setSelectionRange(n2.value.length, n2.value.length); }, 250); });
      const t = top.slice(0, 12).reverse();
      mount('ch-forn', baseOpt({ grid: { left: 6, right: 24, top: 36, bottom: 6, containLabel: true }, xAxis: { type: 'value', axisLabel: { color: cv('--fg-3'), formatter: axisK }, splitLine: { lineStyle: { color: cv('--line-soft') } } }, yAxis: { type: 'category', data: t.map((f) => f.ragione_sociale.slice(0, 28)), axisLabel: { color: cv('--fg-3'), fontSize: 11 }, axisTick: { show: false }, axisLine: { lineStyle: { color: cv('--line-soft') } } },
        series: [bar('Saldo contabile', t.map((f) => -f.saldo), 0, { itemStyle: { color: series(0), borderRadius: [0, 4, 4, 0] }, barMaxWidth: 10 }), bar('Saldo rettificato', t.map((f) => -f.saldo_rettificato), 2, { itemStyle: { color: series(2), borderRadius: [0, 4, 4, 0] }, barMaxWidth: 10 }), bar('Saldo prospettico', t.map((f) => -f.saldo_prospettico), 1, { itemStyle: { color: series(1), borderRadius: [0, 4, 4, 0] }, barMaxWidth: 10 })] }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Patrimonio
  V.patrimonio = () => {
    const m = state.model, IM = m.immobili;
    const byT = {}; IM.forEach((i) => { const k = /propr/i.test(i.titolo) ? 'Proprietà' : 'Leasing'; byT[k] = (byT[k] || 0) + i.valore_commerciale; });
    const html = `
      <div class="kpis">
        ${kpi('Valore commerciale complessivo', eurK(U.sum(IM, (i) => i.valore_commerciale)), `${IM.length} immobili`)}
        ${kpi('In proprietà', eurK(byT['Proprietà'] || 0), `${IM.filter((i) => /propr/i.test(i.titolo)).length} immobili`)}
        ${kpi('In leasing', eurK(byT['Leasing'] || 0), `${IM.filter((i) => !/propr/i.test(i.titolo)).length} immobili`)}
        ${kpi('Superficie totale', nf0.format(U.sum(IM, (i) => i.mq)) + ' m²', `valore medio € ${nf0.format(U.sum(IM, (i) => i.valore_commerciale) / (U.sum(IM, (i) => i.mq) || 1))}/m²`)}
        ${kpi('Immobili liberi da gravami', String(IM.filter((i) => /libero/i.test(i.gravami || '')).length), 'utilizzabili a garanzia')}
      </div>
      <div class="grid">
        ${panel('Valore per immobile', 'colore = titolo di possesso', '<div id="ch-imm" class="chart xl"></div>', 'c7')}
        ${panel('Immobili', '', table([{ t: 'Tipo', k: 'tipo' }, { t: 'Indirizzo', k: 'indirizzo' }, { t: 'Comune', k: 'comune' }, { t: 'm²', n: 1, v: (i) => nf0.format(i.mq) }, { t: 'Valore', n: 1, v: (i) => eur(i.valore_commerciale) }, { t: 'Titolo', v: (i) => `<span class="pill ${/propr/i.test(i.titolo) ? 'good' : 'neutral'}">${esc(i.titolo)}</span>` }, { t: 'Gravami', k: 'gravami' }], IM, { scroll: true }), 'c5')}
      </div>`;
    const after = () => {
      const s = IM.slice().sort((a, b) => a.valore_commerciale - b.valore_commerciale);
      mount('ch-imm', baseOpt({ legend: { show: false }, grid: { left: 6, right: 30, top: 10, bottom: 6, containLabel: true }, tooltip: Object.assign(baseOpt().tooltip, { trigger: 'item' }), xAxis: { type: 'value', axisLabel: { color: cv('--fg-3'), formatter: axisK }, splitLine: { lineStyle: { color: cv('--line-soft') } } }, yAxis: { type: 'category', data: s.map((i) => `${i.tipo} · ${i.indirizzo}`.slice(0, 40)), axisLabel: { color: cv('--fg-3'), fontSize: 10.5 }, axisTick: { show: false }, axisLine: { lineStyle: { color: cv('--line-soft') } } },
        series: [{ type: 'bar', name: 'Valore', data: s.map((i) => ({ value: i.valore_commerciale, itemStyle: { color: /propr/i.test(i.titolo) ? series(2) : series(0), borderRadius: [0, 4, 4, 0] } })), barMaxWidth: 14 }] }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Dati
  V.dati = () => {
    const m = state.model, st = state.status;
    const ref = E.EXCEL_REF;
    const qrows = [];
    m.years.forEach((y) => { const a = m.anni[y], c = m.ce[y], r = ref.anni[y]; if (!r) return;
      [['Entrate', a.entrate, r.entrate, eur], ['Uscite totali', a.usciteTotali, r.usciteTotali, eur], ['Cash flow netto', a.cf, r.cf, eur], ['Liquidità finale', a.liqFinale, r.liqFinale, eur], ['PFN dicembre', a.pfn, r.pfn, eur], ['PFN / EBITDA', a.leva, r.leva, xx], ['Rating', a.rating, r.rating, (v) => v], ['Valore aggiunto', c.va, r.va, eur], ['EBITDA', c.ebitda, r.ebitda, eur], ['Utile netto', c.utile, r.utile, eur]]
        .forEach(([k, v, rv, f]) => qrows.push({ anno: y, k, v, rv, f })); });
    qrows.push({ anno: 'Bond', k: 'Capitale utilizzato', v: state.base.bond.capitaleUtilizzato, rv: ref.bond.capitaleUtilizzato, f: eur }, { anno: 'Bond', k: 'Riduzione rata media', v: state.base.bond.riduzione, rv: ref.bond.riduzione, f: eur });
    const qOk = (r) => (typeof r.v === 'string' ? r.v === r.rv : Math.abs(r.v - r.rv) <= Math.max(1, Math.abs(r.rv) * 0.0005));
    const baseQ = state.base; // la quadratura usa sempre lo scenario base
    const qrowsBase = qrows.map((r) => r);
    const srcSnippet = (t) => JSON.stringify({ [t]: { type: 'gsheet', sheetId: 'ID_DEL_FOGLIO', sheet: t, fallback: false } }, null, 2);
    const html = `
      <div class="grid">
        ${panel('Fonti dati', `caricate il ${state.loadedAt.toLocaleString('it-IT')}`, table([
          { t: 'Tabella', v: (r) => `<b>${esc(r.tabella)}</b>` }, { t: 'Sorgente', v: (r) => `<span class="pill neutral">${esc(r.sorgente)}</span>` }, { t: 'Indirizzo', v: (r) => `<code>${esc(String(r.url).slice(0, 60))}</code>` }, { t: 'Righe', n: 1, v: (r) => nf0.format(r.righe) }, { t: 'Tempo', n: 1, v: (r) => (r.ms != null ? r.ms + ' ms' : '') },
          { t: 'Stato', v: (r) => `<span class="pill ${r.stato === 'ok' ? 'good' : r.stato === 'avviso' ? 'warn' : 'bad'}">${r.stato}</span>${r.override ? ' <span class="pill warn">file locale</span>' : ''}` }, { t: 'Messaggi', v: (r) => `<span class="note">${esc(r.messaggi.join(' · '))}</span>` },
        ], D.SCHEMA.map((s) => st[s.name]).filter(Boolean)) + `<p class="note">Le sorgenti si configurano in <code>config.js</code>. Connettori disponibili: <b>csv</b>, <b>json</b>, <b>gsheet</b> (Google Sheets condiviso), <b>api</b> (REST JSON), <b>supabase</b>, <b>inline</b>. I dati di base stanno nelle tabelle dello schema <code>ifm</code> del database del portale e si aggiornano con <code>TariffeIt.Importer ifm-dati --cartella …</code>. «Carica CSV» qui sotto cambia i dati solo in questo browser.</p>`)}
        ${panel('Quadratura con il file Excel', 'scenario base del cruscotto vs valori del file', table([
          { t: 'Anno', k: 'anno' }, { t: 'Indicatore', k: 'k' }, { t: 'Cruscotto', n: 1, v: (r) => r.f(r.v) }, { t: 'Excel', n: 1, v: (r) => r.f(r.rv) }, { t: 'Differenza', n: 1, v: (r) => (typeof r.v === 'string' ? '' : r.f === xx ? xx(r.v - r.rv) : eur(r.v - r.rv)) }, { t: 'Esito', v: (r) => (qOk(r) ? '<span class="pill good">Quadra</span>' : '<span class="pill warn">Scostamento</span>') },
        ], qrowsBase.map((r) => { if (r.anno === 'Bond') return r; const a = baseQ.anni[r.anno], c = baseQ.ce[r.anno]; const map = { Entrate: a.entrate, 'Uscite totali': a.usciteTotali, 'Cash flow netto': a.cf, 'Liquidità finale': a.liqFinale, 'PFN dicembre': a.pfn, 'PFN / EBITDA': a.leva, Rating: a.rating, 'Valore aggiunto': c.va, EBITDA: c.ebitda, 'Utile netto': c.utile }; return Object.assign({}, r, { v: map[r.k] }); }), { scroll: true }) + `<div class="callout warn" style="margin-top:4px"><b>Perché il conto economico si scosta leggermente.</b> Nel file, il foglio Calcolo Valore aggiunto usa importi annui per fornitore inseriti a mano e non più allineati al Dettaglio costi (per esempio Futsal Orvieto 108.000 € contro 0 € nel piano di cassa, Always On 0 € contro 204.000 €). Il cruscotto calcola valore aggiunto, EBITDA e imposte dagli stessi flussi del piano di cassa, quindi resta coerente. Anche PFN/EBITDA usa il valore aggiunto annuo come denominatore, come nel file. Cash flow, liquidità, PFN, rating e bond quadrano al centesimo.</div>`, 'c12')}
        ${panel('Schema delle tabelle', 'una tabella esterna per ogni blocco del modello', `<div class="list">${D.SCHEMA.map((s) => `<details><summary><b>${esc(s.label)}</b> · <code>${s.name}</code> · ${nf0.format(st[s.name]?.righe || 0)} righe</summary><p class="note">${esc(s.description)}</p>${table([{ t: 'Colonna', v: (c) => `<code>${c.name}</code>` }, { t: 'Tipo', v: (c) => `<code>${esc(c.type)}</code>` }, { t: 'Obbligatoria', v: (c) => (c.required ? 'sì' : 'no') }, { t: 'Descrizione', v: (c) => `<span style="white-space:normal">${esc(c.description)}</span>` }], s.columns)}
          <div class="row" style="margin-top:8px"><button class="btn" data-dl="${s.name}">${icon('down')} Scarica dati attuali (CSV)</button><button class="btn ghost" data-cp="${s.name}">${icon('copy')} Copia CSV</button><label class="btn" for="up-${s.name}">${icon('up')} Carica CSV</label><input type="file" id="up-${s.name}" data-up="${s.name}" accept=".csv,text/csv" hidden>${st[s.name]?.override ? `<button class="btn ghost" data-clr="${s.name}">${icon('reset')} Ripristina sorgente</button>` : ''}</div>
          <pre style="margin-top:8px">// config.js · esempio di sorgente Google Sheets\n${esc(srcSnippet(s.name))}</pre></details>`).join('')}</div>`, 'c12')}
      </div>`;
    const after = () => {
      const rowsOf = (t) => state.tables[t] || [];
      const colsOf = (t) => D.SCHEMA.find((s) => s.name === t).columns.map((c) => c.name);
      $$('[data-dl]').forEach((b) => b.addEventListener('click', () => download(`${b.dataset.dl}.csv`, D.toCSV(rowsOf(b.dataset.dl), colsOf(b.dataset.dl)))));
      $$('[data-cp]').forEach((b) => b.addEventListener('click', () => copy(D.toCSV(rowsOf(b.dataset.cp), colsOf(b.dataset.cp)))));
      $$('[data-clr]').forEach((b) => b.addEventListener('click', () => { D.store.clear(b.dataset.clr); boot(); }));
      $$('[data-up]').forEach((inp) => inp.addEventListener('change', async () => {
        const f = inp.files[0]; if (!f) return; const t = inp.dataset.up;
        const rows = D.normalize(t, D.parseCSV(await f.text())); const issues = D.validate(t, rows);
        if (issues.some((i) => /mancante|vuota/.test(i))) { toast(`File non caricato: ${issues.join(', ')}`); return; }
        if (!D.store.set(t, rows, f.name)) toast('Il browser non consente di salvare il file: verrà usato solo in questa sessione');
        state.tables[t] = rows; state.status[t] = Object.assign({}, state.status[t], { sorgente: 'file locale', url: f.name, righe: rows.length, override: true, stato: issues.length ? 'avviso' : 'ok', messaggi: issues });
        recompute(); toast(`${f.name}: ${rows.length} righe caricate in ${t}`);
      }));
    };
    return { html, after };
  };

  // ================================================================== render
  function persistScenario() { lsSet(LS_SCEN, scenarioAttivo() ? JSON.stringify(state.scenario) : null); }
  function recompute() { state.model = E.compute(state.tables, state.scenario); state._mo = null; render(); }
  function renderNav() {
    let g = '', html = '';
    ROUTES.forEach((r) => { if (r.g !== g) { if (g) html += '</div>'; html += `<div class="nav-group"><span class="nav-label">${r.g}</span>`; g = r.g; } html += `<a href="#${r.id}" aria-current="${state.route === r.id ? 'page' : 'false'}">${icon(r.i)}<span>${r.t}</span></a>`; });
    $('#nav').innerHTML = html + '</div>';
  }
  function renderTop() {
    const r = ROUTES.find((x) => x.id === state.route) || ROUTES[0];
    $('#page-title').textContent = r.t; $('#page-sub').textContent = r.sub;
    const st = Object.values(state.status || {}); const warn = st.filter((s) => s.stato !== 'ok').length;
    $('#scen-chip').innerHTML = scenarioAttivo() ? `<span class="chip on" title="Scenario attivo">● ${esc(state.scenario.nome || 'Scenario')}</span>` : '<span class="chip good">Scenario base · Excel</span>';
    $('#data-status').innerHTML = `<span class="dot ${warn ? 'warn' : ''}"></span>${st.length} tabelle · ${warn ? warn + ' con avvisi' : 'tutte ok'}`;
  }

  // ================================================================== OPERAZIONI PIANIFICATE
  const LS_OPS = 'ifm.operazioni';
  const TIPI_OP = { uscita: 'Pagamento (uscita)', entrata: 'Incasso (entrata)', finanziamento: 'Nuovo finanziamento', rimborso: 'Rimborso anticipato debito' };
  const opsLocali = () => { try { const v = JSON.parse(lsGet(LS_OPS) || '[]'); return Array.isArray(v) ? v : []; } catch (e) { return []; } };
  const salvaOps = (arr) => { lsSet(LS_OPS, arr.length ? JSON.stringify(arr) : null); state._mo = null; };
  // archivio nel database del portale (schema ifm): serve l'accesso al back office; senza, le operazioni restano nel browser
  const URL_ARCHIVIO = CFG.archivioOperazioni === undefined ? '../admin/api/ifm/operazioni' : CFG.archivioOperazioni;
  const URL_ACCESSO = CFG.accessoArchivio || '../admin/ifm';
  state.archivio = { stato: URL_ARCHIVIO ? 'verifica' : 'locale', ops: [], utente: null };
  async function caricaArchivio() {
    if (!URL_ARCHIVIO) { state.archivio = { stato: 'locale', ops: [], utente: null }; return; }
    try {
      const ctl = new AbortController(); const t = setTimeout(() => ctl.abort(), 8000);
      const r = await fetch(URL_ARCHIVIO, { credentials: 'same-origin', redirect: 'manual', headers: { Accept: 'application/json' }, cache: 'no-store', signal: ctl.signal });
      clearTimeout(t);
      if (r.type === 'opaqueredirect' || r.status === 401 || r.status === 403 || (r.status >= 300 && r.status < 400)) { state.archivio = { stato: 'accesso', ops: [], utente: null }; return; }
      if (r.status === 404) { state.archivio = { stato: 'locale', ops: [], utente: null }; return; }
      if (!r.ok) throw new Error('HTTP ' + r.status);
      const j = await r.json();
      state.archivio = { stato: 'db', utente: j.utente, ops: (j.operazioni || []).map((o) => ({ id: String(o.id), data: String(o.data).slice(0, 10), descrizione: o.descrizione, tipo: o.tipo, importo: +o.importo, voce: o.voce || '', natura: o.natura || 'aggiuntiva', ripetizioni: o.ripetizioni || 1, note: o.note || '', autore: o.modificataDa || o.creataDa })) };
    } catch (e) { state.archivio = { stato: 'errore', ops: [], utente: null, messaggio: e.message }; }
    state._mo = null;
  }
  async function apiArchivio(metodo, corpo, id) {
    const r = await fetch(URL_ARCHIVIO + (id ? '/' + encodeURIComponent(id) : ''), { method: metodo, credentials: 'same-origin', redirect: 'manual', headers: { 'Content-Type': 'application/json', Accept: 'application/json' }, body: corpo ? JSON.stringify(corpo) : undefined });
    if (r.type === 'opaqueredirect' || r.status === 401) throw new Error('Sessione del back office scaduta: accedi di nuovo');
    if (!r.ok) { let m = 'HTTP ' + r.status; try { m = (await r.json()).errore || m; } catch (e) { /* */ } throw new Error(m); }
    return r.status === 204 ? null : r.json();
  }
  const inDb = () => state.archivio.stato === 'db';
  const corpoApi = (o) => ({ id: inDb() && /^\d+$/.test(String(o.id || '')) ? +o.id : 0, data: o.data, descrizione: o.descrizione, tipo: o.tipo, importo: +o.importo, voce: o.voce || null, natura: o.natura || 'aggiuntiva', ripetizioni: +o.ripetizioni || 1, note: o.note || null });
  const opsModificabili = () => (inDb() ? state.archivio.ops : opsLocali());
  const allOps = () => [
    ...(state.tables?.operazioni_pianificate || []).map((r, i) => Object.assign({}, r, { id: r.id || 'tab-' + i, origine: 'tabella' })),
    ...(inDb() ? state.archivio.ops.map((r) => Object.assign({}, r, { origine: 'db' })) : opsLocali().map((r) => Object.assign({}, r, { origine: 'locale' }))),
  ];
  const isoOggi = () => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };
  const isoPiuMesi = (iso, k) => { const [y, m, d] = iso.split('-').map(Number); const t = new Date(y, m - 1 + k, 1); const last = new Date(t.getFullYear(), t.getMonth() + 1, 0).getDate(); return `${t.getFullYear()}-${String(t.getMonth() + 1).padStart(2, '0')}-${String(Math.min(d, last)).padStart(2, '0')}`; };
  const dataLbl = (iso) => new Date(iso + 'T12:00:00').toLocaleDateString('it-IT', { day: '2-digit', month: 'short', year: 'numeric' });
  function modelOps() { if (!state._mo) state._mo = E.compute(state.tables, Object.assign({}, state.scenario, { operazioni: allOps() })); return state._mo; }

  /** Proiezione: effetto di cassa di ogni occorrenza e saldo giornaliero previsto vs con operazioni. */
  function prospettiva() {
    const base = state.model, ops = allOps(), occ = E.expandOps(ops);
    // rettifiche: differenza rispetto all'importo previsto della voce nel mese, ripartita tra le occorrenze
    const gruppi = {};
    occ.forEach((o) => { if (o.op.natura === 'rettifica' && o.op.voce && (o.op.tipo === 'uscita' || o.op.tipo === 'entrata')) { const k = o.op.tipo + '|' + o.op.voce + '|' + o.mese; (gruppi[k] = gruppi[k] || []).push(o); } });
    occ.forEach((o) => { o.effetto = o.segno * o.importo; o.previsto = null; });
    Object.entries(gruppi).forEach(([k, arr]) => {
      const [tipo, voce, mese] = k.split('|'); const f = base.flussi.find((x) => x.mese === mese);
      const prev = f ? ((tipo === 'entrata' ? f.ent : f.usc)[voce] || 0) : 0; const tot = U.sum(arr, (o) => o.importo);
      arr.forEach((o) => { o.previsto = prev * (o.importo / (tot || 1)); o.effetto = (tipo === 'entrata' ? 1 : -1) * (o.importo - o.previsto); });
    });
    const oggi = isoOggi(), fine = isoPiuMesi(oggi, 2);
    const T = base.tesoreria.filter((g) => g.saldo != null);
    const giorni = T.filter((g) => g.data >= oggi && g.data <= fine);
    let cum = 0, j = 0;
    const occOrd = [...occ];
    const serie = T.map((g) => { while (j < occOrd.length && occOrd[j].data <= g.data) { cum += occOrd[j].effetto; j++; } return { data: g.data, base: g.saldo, con: g.saldo + cum }; });
    const finestra = serie.filter((s) => s.data >= oggi && s.data <= fine);
    return { ops, occ, oggi, fine, serie, finestra, giorniDisponibili: giorni.length, ultimoGiorno: T.length ? T[T.length - 1].data : null, occFinestra: occ.filter((o) => o.data >= oggi && o.data <= fine) };
  }

  function opsPanel() {
    const P = prospettiva(), m = state.model;
    const vociU = m.vociUscita.filter((v) => !/^Operazioni pianificate|^Maggiori interessi/.test(v)), vociE = m.vociEntrata;
    const ed = state.sub.opEdit ? opsModificabili().find((o) => String(o.id) === state.sub.opEdit) : null;
    const v = ed || { data: P.oggi, tipo: 'uscita', descrizione: '', importo: '', voce: '', natura: 'aggiuntiva', ripetizioni: 1, note: '' };
    const netto = U.sum(P.occFinestra, (o) => o.effetto);
    const minB = P.finestra.reduce((a, s) => (a == null || s.base < a.base ? s : a), null), minC = P.finestra.reduce((a, s) => (a == null || s.con < a.con ? s : a), null);
    const righe = P.ops.map((o) => { const oc = P.occ.filter((x) => x.op === o || (x.op.id && x.op.id === o.id)); return Object.assign({}, o, { effetto: U.sum(oc, (x) => x.effetto) }); }).sort((a, b) => (a.data < b.data ? -1 : 1));
    const opt = (list, sel) => ['<option value="">— nessuna (operazione generica) —</option>', ...list.map((x) => `<option ${x === sel ? 'selected' : ''}>${esc(x)}</option>`)].join('');
    return panel('Operazioni pianificate', `cosa intendi fare dal ${dataLbl(P.oggi)} al ${dataLbl(P.fine)}`, `
      <form id="op-form" class="controls" autocomplete="off">
        <div class="ctl"><label for="op-data">Data</label><input type="date" id="op-data" required value="${esc(v.data)}"></div>
        <div class="ctl"><label for="op-tipo">Tipo</label><select id="op-tipo">${Object.entries(TIPI_OP).map(([k, t]) => `<option value="${k}" ${k === v.tipo ? 'selected' : ''}>${t}</option>`).join('')}</select></div>
        <div class="ctl"><label for="op-imp">Importo (€, IVA inclusa)</label><input type="number" id="op-imp" min="0" step="100" required value="${esc(v.importo)}" placeholder="es. 25000"></div>
        <div class="ctl"><label for="op-desc">Descrizione</label><input type="text" id="op-desc" required value="${esc(v.descrizione)}" placeholder="es. Acconto fornitore apparati"></div>
        <div class="ctl"><label for="op-voce">Voce del piano collegata</label><select id="op-voce" data-u="${esc(JSON.stringify(vociU))}" data-e="${esc(JSON.stringify(vociE))}">${opt(v.tipo === 'entrata' ? vociE : vociU, v.voce)}</select></div>
        <div class="ctl"><label for="op-nat">Rispetto alle previsioni</label><select id="op-nat"><option value="aggiuntiva" ${v.natura !== 'rettifica' ? 'selected' : ''}>In più rispetto al previsto</option><option value="rettifica" ${v.natura === 'rettifica' ? 'selected' : ''}>Sostituisce il previsto della voce nel mese</option></select></div>
        <div class="ctl"><label for="op-rip">Ripeti per (mesi)</label><input type="number" id="op-rip" min="1" max="24" step="1" value="${esc(v.ripetizioni || 1)}"></div>
        <div class="ctl"><label for="op-note">Note</label><input type="text" id="op-note" value="${esc(v.note || '')}"></div>
      </form>
      <div class="row" style="margin-top:12px"><button class="btn primary" id="op-add" type="submit" form="op-form">${ed ? 'Salva modifiche' : '+ Aggiungi operazione'}</button>${ed ? '<button class="btn ghost" id="op-cancel">Annulla</button>' : ''}<span class="note" id="op-hint">${v.natura === 'rettifica' ? '' : 'La "voce collegata" serve per confrontare con la previsione di quella voce; se scegli "Sostituisce", l’importo prende il posto del previsto per quel mese.'}</span></div>
      ${righe.length ? `<div class="row" style="margin:14px 0 4px"><span class="pill ${netto >= 0 ? 'good' : 'bad'}">Effetto netto nei 2 mesi ${netto >= 0 ? '+' : '−'}${eurK(Math.abs(netto)).replace('−', '')}</span>${minB && minC ? `<span class="note">Saldo minimo di cassa: previsto ${eurK(minB.base)} (${dayLbl(minB.data)}) → con operazioni <b>${eurK(minC.con)}</b> (${dayLbl(minC.data)})</span>` : ''}<span class="spacer" style="flex:1"></span><a class="btn primary" href="#prospettiva">Apri l'analisi prospettica →</a></div>
      ${table([{ t: 'Data', v: (r) => dataLbl(r.data) }, { t: 'Descrizione', v: (r) => esc(r.descrizione) + (r.note ? `<div class="note">${esc(r.note)}</div>` : '') }, { t: 'Tipo', v: (r) => `<span class="pill ${r.tipo === 'entrata' || r.tipo === 'finanziamento' ? 'good' : 'warn'}">${TIPI_OP[r.tipo] || esc(r.tipo)}</span>` },
        { t: 'Voce', v: (r) => (r.voce ? esc(r.voce) + (r.natura === 'rettifica' ? ' <span class="pill neutral">sostituisce</span>' : '') : '<span class="note">generica</span>') }, { t: 'Importo', n: 1, v: (r) => eur(+r.importo) }, { t: 'Mesi', n: 1, v: (r) => r.ripetizioni || 1 },
        { t: 'Effetto sulla cassa', n: 1, v: (r) => (r.effetto >= 0 ? '+' : '') + eur(r.effetto), raw: (r) => r.effetto },
        { t: '', v: (r) => (r.origine !== 'tabella' ? `<button class="btn ghost" data-op-ed="${esc(r.id)}">Modifica</button> <button class="btn ghost" data-op-del="${esc(r.id)}">Elimina</button>` : '<span class="pill neutral">da tabella</span>') }], righe, { scroll: true })}` : '<div class="callout" style="margin-top:14px">Nessuna operazione inserita. Aggiungi pagamenti, incassi, nuovi finanziamenti o rimborsi: l’analisi prospettica mostra subito saldo di cassa, liquidità, PFN e rating rispetto alle previsioni.</div>'}
      <div class="row" style="margin-top:12px"><button class="btn ghost" id="op-exp">${icon('down')} Esporta CSV</button><label class="btn ghost" for="op-imp-file">${icon('up')} Importa CSV</label><input type="file" id="op-imp-file" accept=".csv,text/csv" hidden>${!inDb() && opsLocali().length ? `<button class="btn ghost" id="op-clear">Svuota operazioni locali</button>` : ''}</div>${bannerArchivio()}`, 'c12');
  }
  function bannerArchivio() {
    const a = state.archivio, loc = opsLocali().length;
    if (a.stato === 'db') return `<div class="callout good" style="margin-top:12px">Le operazioni sono salvate nel <b>database del portale</b> (schema <code>ifm</code>) e le vedono tutti gli utenti del back office · accesso come ${esc(a.utente || '')}.${loc ? ` <br>In questo browser ci sono anche <b>${loc}</b> operazioni salvate solo localmente. <button class="btn" id="op-migra">Trasferiscile nel database</button>` : ''}</div>`;
    if (a.stato === 'accesso') return `<div class="callout warn" style="margin-top:12px"><b>Per salvare nel database accedi al back office.</b> Finché non accedi, le operazioni restano solo in questo browser. <a class="btn primary" href="${esc(URL_ACCESSO)}?vai=operazioni">Accedi e salva nel database</a></div>`;
    if (a.stato === 'errore') return `<div class="callout warn" style="margin-top:12px">Database del portale non raggiungibile (${esc(a.messaggio || '')}): le operazioni restano in questo browser. <button class="btn ghost" id="op-riprova">Riprova</button></div>`;
    return '<div class="note" style="margin-top:12px">Le operazioni inserite qui restano in questo browser. Per condividerle esporta il CSV e caricalo nella tabella <code>operazioni_pianificate</code>.</div>';
  }
  function bindOpsPanel() {
    const f = $('#op-form'); if (!f) return;
    const tipo = $('#op-tipo'), voce = $('#op-voce');
    tipo.addEventListener('change', () => { const list = JSON.parse(voce.dataset[tipo.value === 'entrata' ? 'e' : 'u']); const dis = tipo.value === 'finanziamento' || tipo.value === 'rimborso'; voce.innerHTML = ['<option value="">— nessuna (operazione generica) —</option>', ...list.map((x) => `<option>${esc(x)}</option>`)].join(''); voce.disabled = dis; $('#op-nat').disabled = dis; });
    if (tipo.value === 'finanziamento' || tipo.value === 'rimborso') { voce.disabled = true; $('#op-nat').disabled = true; }
    f.addEventListener('submit', (e) => {
      e.preventDefault();
      const imp = +$('#op-imp').value, data = $('#op-data').value, desc = $('#op-desc').value.trim();
      if (!data || !(imp > 0) || !desc) { toast('Servono data, importo maggiore di zero e descrizione'); return; }
      const nat = $('#op-nat').value;
      if (nat === 'rettifica' && !voce.value) { toast('Per sostituire una previsione scegli la voce del piano'); return; }
      const rec = { id: state.sub.opEdit || 'op-' + Date.now().toString(36), data, tipo: tipo.value, descrizione: desc, importo: imp, voce: voce.disabled ? '' : voce.value, natura: voce.disabled ? 'aggiuntiva' : nat, ripetizioni: Math.max(1, Math.min(24, +$('#op-rip').value || 1)), note: $('#op-note').value.trim() };
      const eraModifica = !!state.sub.opEdit;
      const fatto = () => { state.sub.opEdit = null; toast(eraModifica ? 'Operazione aggiornata' : 'Operazione aggiunta'); render(); };
      if (inDb()) { $('#op-add').disabled = true; apiArchivio('POST', corpoApi(rec)).then(caricaArchivio).then(fatto).catch((err) => { toast(err.message); $('#op-add').disabled = false; }); return; }
      const arr = opsLocali().filter((o) => o.id !== rec.id); arr.push(rec); salvaOps(arr); fatto();
    });
    $('#op-riprova')?.addEventListener('click', () => caricaArchivio().then(render));
    $('#op-migra')?.addEventListener('click', async (e) => {
      e.target.disabled = true; let ok = 0; const locali = opsLocali();
      for (const o of locali) { try { await apiArchivio('POST', Object.assign(corpoApi(o), { id: 0 })); ok++; } catch (err) { toast(err.message); break; } }
      salvaOps(locali.slice(ok));
      await caricaArchivio(); toast(`${ok} operazioni trasferite nel database`); render();
    });
    $('#op-cancel')?.addEventListener('click', () => { state.sub.opEdit = null; render(); });
    $$('[data-op-ed]').forEach((b) => b.addEventListener('click', () => { state.sub.opEdit = b.dataset.opEd; render(); $('#op-form')?.scrollIntoView({ behavior: 'smooth', block: 'center' }); }));
    $$('[data-op-del]').forEach((b) => b.addEventListener('click', () => {
      if (inDb()) { b.disabled = true; apiArchivio('DELETE', null, b.dataset.opDel).then(caricaArchivio).then(() => { toast('Operazione eliminata'); render(); }).catch((err) => { toast(err.message); b.disabled = false; }); return; }
      salvaOps(opsLocali().filter((o) => o.id !== b.dataset.opDel)); toast('Operazione eliminata'); render(); }));
    $('#op-clear')?.addEventListener('click', () => { salvaOps([]); toast('Operazioni locali eliminate'); render(); });
    const cols = D.SCHEMA.find((s) => s.name === 'operazioni_pianificate').columns.map((c) => c.name);
    $('#op-exp')?.addEventListener('click', () => download('operazioni_pianificate.csv', D.toCSV(allOps().map((o) => Object.fromEntries(cols.map((c) => [c, o[c] ?? ''])))), 'text/csv'));
    $('#op-imp-file')?.addEventListener('change', async (e) => {
      const file = e.target.files[0]; if (!file) return;
      try { const rows = D.normalize('operazioni_pianificate', D.parseCSV(await file.text())).filter((r) => r.data && +r.importo);
        const nuove = rows.map((r, i) => ({ id: 'op-' + Date.now().toString(36) + i, data: r.data, tipo: r.tipo || 'uscita', descrizione: r.descrizione || '', importo: +r.importo, voce: r.voce || '', natura: r.natura === 'rettifica' ? 'rettifica' : 'aggiuntiva', ripetizioni: +r.ripetizioni || 1, note: r.note || '' }));
        if (inDb()) { for (const o of nuove) await apiArchivio('POST', Object.assign(corpoApi(o), { id: 0 })); await caricaArchivio(); }
        else salvaOps(opsLocali().concat(nuove));
        toast(`${rows.length} operazioni importate`); render();
      } catch (err) { toast(err.message && !/JSON|CSV|undefined/.test(err.message) ? err.message : 'File non valido: serve un CSV con le colonne di operazioni_pianificate'); }
    });
  }

  // ------------------------------------------------------------------ analisi prospettica
  V.prospettiva = () => {
    const P = prospettiva(), b = state.model, c = modelOps();
    const has = P.ops.length > 0;
    const netto = U.sum(P.occFinestra, (o) => o.effetto);
    const fin = P.finestra;
    const minB = fin.reduce((a, s) => (a == null || s.base < a.base ? s : a), null), minC = fin.reduce((a, s) => (a == null || s.con < a.con ? s : a), null);
    const sottoZeroB = fin.filter((s) => s.base < 0).length, sottoZeroC = fin.filter((s) => s.con < 0).length;
    const y0 = b.years[0], aB = b.anni[y0], aC = c.anni[y0];
    const yN = b.years[b.years.length - 1];
    const meseOggi = P.oggi.slice(0, 8) + '01', meseFine = P.fine.slice(0, 8) + '01';
    // mesi di confronto: dal mese corrente a 12 mesi dopo l'ultimo con operazioni (almeno fino alla fine dell'orizzonte)
    const ultimoOp = P.occ.length ? P.occ[P.occ.length - 1].mese : meseFine;
    const limite = ultimoOp > meseFine ? ultimoOp : meseFine;
    const mesiCmp = b.flussi.filter((f) => f.mese >= meseOggi && f.mese <= limite).map((f) => f.mese);
    const liqB = {}, liqC = {}; b.modello.forEach((f) => (liqB[f.mese] = f.liqFinale)); c.modello.forEach((f) => (liqC[f.mese] = f.liqFinale));
    const cmp = mesiCmp.map((mese) => { const fb = b.flussi.find((f) => f.mese === mese), fc = c.flussi.find((f) => f.mese === mese);
      return { mese, entB: fb.entrate, entC: fc.entrate, uscB: fb.usciteTotali, uscC: fc.usciteTotali, cfB: fb.cf, cfC: fc.cf, liqB: liqB[mese], liqC: liqC[mese], debB: fb.debito, debC: fc.debito }; });
    // scostamento per voce nei mesi di confronto
    const perVoce = {};
    mesiCmp.forEach((mese) => { const fb = b.flussi.find((f) => f.mese === mese), fc = c.flussi.find((f) => f.mese === mese);
      [['Entrata', 'ent'], ['Uscita', 'usc']].forEach(([lab, k]) => { const keys = new Set([...Object.keys(fb[k]), ...Object.keys(fc[k])]);
        keys.forEach((v) => { const d = (fc[k][v] || 0) - (fb[k][v] || 0); if (Math.abs(d) < 0.5) return; const r = (perVoce[lab + '|' + v] = perVoce[lab + '|' + v] || { tipo: lab, voce: v, prev: 0, con: 0 }); r.prev += fb[k][v] || 0; r.con += fc[k][v] || 0; }); }); });
    const voceRows = Object.values(perVoce).map((r) => Object.assign(r, { delta: r.con - r.prev, cassa: (r.tipo === 'Entrata' ? 1 : -1) * (r.con - r.prev) })).sort((a, b2) => Math.abs(b2.cassa) - Math.abs(a.cassa));
    const dLiq = aC.liqFinale - aB.liqFinale;
    const sign = (v) => (v > 0 ? '+' : v < 0 ? '−' : '') + eurK(Math.abs(v)).replace('−', '');
    const html = `
      <div class="row"><span class="note">Orizzonte: dal <b>${dataLbl(P.oggi)}</b> al <b>${dataLbl(P.fine)}</b> · confronto con le previsioni dello ${scenarioAttivo() ? 'scenario «' + esc(state.scenario.nome) + '»' : 'scenario base'}</span><span style="flex:1"></span><a class="btn" href="#operazioni">Inserisci o modifica operazioni</a></div>
      ${has ? '' : '<div class="callout warn">Non ci sono ancora operazioni. Inseriscile nella pagina <a href="#operazioni">Operazioni e analisi di cassa</a>: qui vedrai l’effetto su cassa, liquidità, debito e rating.</div>'}
      <div class="kpis">
        ${kpi('Effetto netto nei 2 mesi', sign(netto), `${P.occFinestra.length} movimenti nell’orizzonte`)}
        ${kpi('Saldo di cassa minimo', minC ? eurK(minC.con) : '—', minB ? `${dayLbl(minC.data)} · previsto ${eurK(minB.base)} (${dayLbl(minB.data)})` : 'nessun giorno pianificato nell’orizzonte')}
        ${kpi('Giorni con saldo negativo', fin.length ? String(sottoZeroC) : '—', fin.length ? `previsti ${sottoZeroB} su ${fin.length} giorni lavorativi` : '')}
        ${kpi(`Liquidità fine ${y0}`, eurK(aC.liqFinale), `previsione ${eurK(aB.liqFinale)} · scostamento <b>${sign(dLiq)}</b>`)}
        ${kpi(`PFN e rating ${y0}`, `${eurK(aC.pfn)} · ${aC.rating}`, `previsione ${eurK(aB.pfn)} · ${aB.rating}`)}
      </div>
      <div class="grid">
        ${panel('Saldo di cassa giorno per giorno', fin.length ? 'previsto (Pianificazione AFC) e con le tue operazioni' : 'fuori dal periodo coperto dalla tesoreria giornaliera', fin.length ? '<div id="ch-pr-d" class="chart tall"></div>' : `<div class="callout">La tesoreria giornaliera copre fino al ${P.ultimoGiorno ? dataLbl(P.ultimoGiorno) : '—'}: carica giorni più recenti nella tabella <code>tesoreria_giornaliera</code> per vedere il dettaglio giornaliero. Il confronto mensile qui sotto resta valido.</div>`, 'c8')}
        ${panel('Scostamento per mese', 'effetto delle operazioni sul cash flow', '<div id="ch-pr-m" class="chart tall"></div>', 'c4')}
        ${panel('Liquidità di fine mese: previsione e con operazioni', `${b.years[0]}–${yN}`, '<div id="ch-pr-l" class="chart"></div>', 'c12')}
        ${panel('Confronto mese per mese', 'previsioni generali vs con operazioni', table([
          { t: 'Mese', v: (r) => meseLong(r.mese) }, { t: 'Entrate previste', n: 1, v: (r) => eur(r.entB) }, { t: 'Entrate con op.', n: 1, v: (r) => eur(r.entC) },
          { t: 'Uscite previste', n: 1, v: (r) => eur(r.uscB) }, { t: 'Uscite con op.', n: 1, v: (r) => eur(r.uscC) },
          { t: 'Cash flow previsto', n: 1, v: (r) => eur(r.cfB), raw: (r) => r.cfB }, { t: 'Cash flow con op.', n: 1, v: (r) => eur(r.cfC), raw: (r) => r.cfC }, { t: 'Scostamento', n: 1, v: (r) => sign(r.cfC - r.cfB), raw: (r) => r.cfC - r.cfB },
          { t: 'Liquidità prevista', n: 1, v: (r) => (r.liqB == null ? '<span class="note">prima del piano</span>' : eur(r.liqB)) }, { t: 'Liquidità con op.', n: 1, v: (r) => (r.liqC == null ? '' : eur(r.liqC)), raw: (r) => r.liqC }, { t: 'Debito M/L con op.', n: 1, v: (r) => eur(r.debC) },
        ], cmp, { scroll: true }), 'c12')}
        ${panel('Scostamento per voce', 'nei mesi interessati dalle operazioni', voceRows.length ? table([{ t: 'Voce', v: (r) => esc(r.voce) }, { t: 'Tipo', v: (r) => r.tipo }, { t: 'Previsto', n: 1, v: (r) => eur(r.prev) }, { t: 'Con operazioni', n: 1, v: (r) => eur(r.con) }, { t: 'Effetto sulla cassa', n: 1, v: (r) => sign(r.cassa), raw: (r) => r.cassa }], voceRows, { scroll: true }) : '<div class="note">Nessuno scostamento.</div>', 'c6')}
        ${panel('Effetto sugli indicatori annui', 'previsione → con operazioni', table([{ t: 'Anno', k: 'y' }, { t: 'Liquidità fine anno', n: 1, v: (r) => `${eurK(b.anni[r.y].liqFinale)} → <b>${eurK(c.anni[r.y].liqFinale)}</b>` }, { t: 'PFN', n: 1, v: (r) => `${eurK(b.anni[r.y].pfn)} → <b>${eurK(c.anni[r.y].pfn)}</b>` }, { t: 'PFN / EBITDA', n: 1, v: (r) => `${xx(b.anni[r.y].leva)} → <b>${xx(c.anni[r.y].leva)}</b>` }, { t: 'Rating', v: (r) => `${b.anni[r.y].rating} → <b>${c.anni[r.y].rating}</b>` }], b.years.map((y) => ({ y })), { scroll: true }), 'c6')}
        ${has ? panel('Operazioni considerate', `${P.occ.length} movimenti da ${P.ops.length} operazioni`, table([{ t: 'Data', v: (o) => dataLbl(o.data) }, { t: 'Descrizione', v: (o) => esc(o.op.descrizione) + (o.op.ripetizioni > 1 ? ` <span class="note">(${o.occorrenza}/${o.op.ripetizioni})</span>` : '') }, { t: 'Tipo', v: (o) => TIPI_OP[o.op.tipo] || esc(o.op.tipo) }, { t: 'Voce', v: (o) => esc(o.op.voce || '—') }, { t: 'Importo', n: 1, v: (o) => eur(o.importo) }, { t: 'Previsto sostituito', n: 1, v: (o) => (o.previsto == null ? '' : eur(o.previsto)) }, { t: 'Effetto sulla cassa', n: 1, v: (o) => sign(o.effetto), raw: (o) => o.effetto }], P.occ, { scroll: true }), 'c12') : ''}
      </div>
      <div class="note" style="margin-top:10px">Come si legge: le operazioni "in più" si sommano alle previsioni; quelle che "sostituiscono" prendono il posto dell’importo previsto per la voce nel mese, quindi conta solo la differenza. I nuovi finanziamenti aumentano cassa e debito, i rimborsi anticipati li riducono (le rate future del nuovo debito non sono stimate). Le operazioni di dicembre 2026 spostano la liquidità iniziale del piano 2027.</div>`;
    const after = () => {
      if (fin.length) {
        const x = fin.map((s) => dayLbl(s.data));
        const delta = (z) => (z ? z.con - z.base : 0);
        const opsGiorno = fin.map((s) => { const k = P.serie.findIndex((z) => z.data === s.data); return delta(s) - delta(P.serie[k - 1]); });
        mount('ch-pr-d', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: x }), series: [
          bar('Operazioni del giorno', opsGiorno.map((v) => (Math.abs(v) < 0.5 ? null : v)), 6, { barMaxWidth: 14, itemStyle: { color: series(6), borderRadius: 3 } }),
          lineS('Saldo previsto', fin.map((s) => s.base), 3, { lineStyle: { width: 2, color: cv('--fg-3'), type: 'dashed' }, itemStyle: { color: cv('--fg-3') } }),
          lineS('Saldo con operazioni', fin.map((s) => s.con), 0, { showSymbol: true, areaStyle: area(series(0)), markLine: { silent: true, symbol: 'none', lineStyle: { color: cv('--bad'), type: 'dotted' }, label: { formatter: 'zero', color: cv('--fg-3') }, data: [{ yAxis: 0 }] } })] }));
      }
      const mm = cmp.map((r) => meseLbl(r.mese));
      mount('ch-pr-m', baseOpt({ legend: { show: false }, xAxis: Object.assign(baseOpt().xAxis, { data: mm }), series: [bar('Scostamento cash flow', cmp.map((r) => ({ value: r.cfC - r.cfB, itemStyle: { color: r.cfC - r.cfB >= 0 ? cv('--good') : cv('--bad'), borderRadius: r.cfC - r.cfB >= 0 ? [4, 4, 0, 0] : [0, 0, 4, 4] } })), 0)] }));
      const xl = b.modello.map((f) => meseLbl(f.mese));
      mount('ch-pr-l', baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: xl }), series: [lineS('Liquidità prevista', b.modello.map((f) => f.liqFinale), 3, { lineStyle: { width: 2, color: cv('--fg-3'), type: 'dashed' }, itemStyle: { color: cv('--fg-3') } }), lineS('Liquidità con operazioni', c.modello.map((f) => f.liqFinale), 0, { areaStyle: area(series(0)) })] }));
    };
    return { html, after };
  };

  // ---------------------------------------------------------------- Tesoreria modificabile (griglia simil Excel)
  // Righe sul modello di dicembre 2026 del foglio "Pianificazione AFC Evolution". Le celle da oggi a +3 mesi si
  // modificano; le modifiche si salvano nel database del portale (schema ifm) e restano visibili a ogni accesso.
  const URL_TES = CFG.archivioTesoreria === undefined ? '../admin/api/ifm/tesoreria' : CFG.archivioTesoreria;
  const LS_TES = 'ifm.tesoreria.celle', LS_TES_BOZZA = 'ifm.tesoreria.bozza', LS_TES_UI = 'ifm.tesoreria.ui';
  const lsJson = (k, d) => { try { return JSON.parse(lsGet(k) || 'null') || d; } catch (e) { return d; } };
  const isoLocale = (dt) => `${dt.getFullYear()}-${String(dt.getMonth() + 1).padStart(2, '0')}-${String(dt.getDate()).padStart(2, '0')}`;
  state.tes = { stato: URL_TES ? 'verifica' : 'locale', salvate: {}, meta: {}, utente: null, oggi: isoLocale(new Date()), mesi: 3 };
  state.tesBozza = lsJson(LS_TES_BOZZA, {});
  state.tesUi = Object.assign({ vista: 'finestra', chiuse: [] }, lsJson(LS_TES_UI, {}));
  state.tesSel = null;
  async function caricaTesoreria() {
    const locali = () => { state.tes = Object.assign(state.tes, { stato: 'locale', salvate: lsJson(LS_TES, {}), meta: {} }); };
    if (!URL_TES) return locali();
    try {
      const ctl = new AbortController(); const t = setTimeout(() => ctl.abort(), 8000);
      const r = await fetch(URL_TES, { credentials: 'same-origin', redirect: 'manual', headers: { Accept: 'application/json' }, cache: 'no-store', signal: ctl.signal });
      clearTimeout(t);
      if (r.type === 'opaqueredirect' || r.status === 401 || r.status === 403 || (r.status >= 300 && r.status < 400)) { locali(); state.tes.stato = 'accesso'; return; }
      if (r.status === 404) return locali();
      if (!r.ok) throw new Error('HTTP ' + r.status);
      applicaRisposta(await r.json());
    } catch (e) { locali(); state.tes.stato = 'errore'; state.tes.messaggio = e.message; }
  }
  function applicaRisposta(j) {
    const salvate = {}, meta = {};
    (j.celle || []).forEach((c) => { const k = String(c.data).slice(0, 10) + '|' + c.codice; salvate[k] = +c.valore; meta[k] = { da: c.modificataDa, il: c.modificataIl }; });
    state.tes = Object.assign(state.tes, { stato: 'db', salvate, meta, utente: j.utente || state.tes.utente, oggi: j.oggi || state.tes.oggi, mesi: j.mesiModificabili || 3 });
  }
  const tesInDb = () => state.tes.stato === 'db';
  function celleEffettive() {
    const c = Object.assign({}, state.tes.salvate);
    Object.entries(state.tesBozza).forEach(([k, v]) => { if (v == null) delete c[k]; else c[k] = v; });
    return c;
  }
  const salvaBozza = () => lsSet(LS_TES_BOZZA, Object.keys(state.tesBozza).length ? JSON.stringify(state.tesBozza) : null);
  const salvaUi = () => lsSet(LS_TES_UI, JSON.stringify(state.tesUi));
  function grigliaModello() {
    return E.tesoreriaGriglia(state.tables, celleEffettive(), { oggi: state.tes.oggi, mesi: state.tes.mesi });
  }
  // numeri all'italiana (1.234,56), anche formule semplici come in Excel: =1200+350*2
  function leggiNumero(s) {
    s = String(s ?? '').replace(/[€\s ]/g, '');
    if (s === '' || s === '-') return 0;
    const num = (t) => { if (/,/.test(t)) t = t.replace(/\./g, '').replace(',', '.'); else if (/^-?\d{1,3}(\.\d{3})+$/.test(t)) t = t.replace(/\./g, ''); const v = Number(t); if (!isFinite(v)) throw new Error('numero'); return v; };
    if (s[0] !== '=') return num(s);
    const tk = s.slice(1).match(/\d[\d.,]*|[-+*/()]/g) || []; if (tk.join('') !== s.slice(1)) throw new Error('formula');
    let i = 0;
    const fattore = () => { const t = tk[i++]; if (t === '-') return -fattore(); if (t === '+') return fattore(); if (t === '(') { const v = somma(); if (tk[i++] !== ')') throw new Error('formula'); return v; } if (t == null) throw new Error('formula'); return num(t); };
    const prodotto = () => { let v = fattore(); while (tk[i] === '*' || tk[i] === '/') { const op = tk[i++], w = fattore(); v = op === '*' ? v * w : v / w; } return v; };
    const somma = () => { let v = prodotto(); while (tk[i] === '+' || tk[i] === '-') { const op = tk[i++], w = prodotto(); v = op === '+' ? v + w : v - w; } return v; };
    const v = somma(); if (i !== tk.length || !isFinite(v)) throw new Error('formula'); return Math.round(v * 100) / 100;
  }
  const SEZIONI_TES = [
    { id: 'uscite_core', t: 'Uscite fornitori core', tot: 'core', totT: 'Totale uscite fornitori core' },
    { id: 'uscite_altre', t: 'Altre uscite', tot: 'altre', totT: 'Totale altre uscite' },
    { id: 'entrate', t: 'Entrate', tot: 'entrate', totT: 'Totale entrate' },
    { id: 'saldo', t: 'Saldo di cassa' },
    { id: 'scarichi', t: 'Scarichi di castelletto (castelletto liberato)' },
    { id: 'utilizzo', t: 'Anticipi presentati per banca (castelletto usato)' },
    { id: 'castelletti', t: 'Castelletti disponibili a fine giornata' },
    { id: 'rettifica', t: 'Rettifiche (allineamento a saldo e castelletti reali)' },
  ];
  const fmtCella = (v, vuotoSeZero) => (vuotoSeZero && Math.abs(v) < 0.005 ? '' : nf0.format(Math.round(v)));
  const ggLbl = (d) => { const x = new Date(d + 'T12:00:00'); return `<span>${x.toLocaleDateString('it-IT', { weekday: 'short' })}</span>${x.toLocaleDateString('it-IT', { day: '2-digit', month: '2-digit' })}`; };
  function tabellaGriglia(G, giorni) {
    const chiuse = new Set(state.tesUi.chiuse), bozza = state.tesBozza, meta = state.tes.meta, sel = state.tesSel;
    const th = giorni.map((g) => `<th class="n ${g.data === state.tes.oggi ? 'oggi' : ''} ${g.stimato ? 'stimato' : ''} ${g.modificabile ? 'ed-col' : ''}" title="${g.stimato ? 'Giorno senza previsione nel foglio: valori stimati sul ' + dayLbl(g.modello || '') + ' (modello dicembre 2026)' : ''}">${ggLbl(g.data)}${g.stimato ? '<i>mod. dic</i>' : ''}</th>`).join('');
    const riga = (r) => `<tr class="in">${`<th class="lbl" title="${esc(r.etichetta)}">${esc(r.etichetta)}${r.anticipo ? ' <span class="tag" title="Anticipo: usa il castelletto">A</span>' : ''}</th>`}${giorni.map((g) => {
      const v = G.valori[g.data][r.codice], k = g.data + '|' + r.codice, inBozza = Object.prototype.hasOwnProperty.call(bozza, k);
      const salvata = Object.prototype.hasOwnProperty.call(state.tes.salvate, k);
      const c = ['c', g.modificabile ? 'ed' : 'ro', inBozza ? 'bozza' : v.mod ? 'mod' : '', v.eff < 0 ? 'neg' : '', g.data === state.tes.oggi ? 'oggi' : '', sel && sel.d === g.data && sel.c === r.codice ? 'sel' : ''].filter(Boolean).join(' ');
      const tip = [`Previsione: ${eur(v.base)}`, salvata && meta[k] ? `salvata da ${meta[k].da || '?'}${meta[k].il ? ' il ' + new Date(meta[k].il + (/Z|[+-]\d\d:?\d\d$/.test(meta[k].il) ? '' : 'Z')).toLocaleString('it-IT', { dateStyle: 'short', timeStyle: 'short' }) : ''}` : salvata ? 'modifica salvata in questo browser' : '', inBozza ? 'modifica da salvare' : ''].filter(Boolean).join(' · ');
      return `<td class="${c}" data-d="${g.data}" data-c="${r.codice}" title="${esc(tip)}">${fmtCella(v.eff, true)}</td>`;
    }).join('')}</tr>`;
    const calc = (t, f, cl, opz = {}) => `<tr class="calc ${cl || ''}"><th class="lbl">${t}</th>${giorni.map((g) => { const v = f(g); return `<td class="c ${v < 0 ? 'neg' : ''} ${g.data === state.tes.oggi ? 'oggi' : ''} ${opz.delta && Math.abs(v) >= 0.5 ? (v > 0 ? 'up' : 'down') : ''}">${v == null ? '' : opz.delta ? (Math.abs(v) < 0.5 ? '' : (v > 0 ? '+' : '') + nf0.format(Math.round(v))) : fmtCella(v)}</td>`; }).join('')}</tr>`;
    const testa = (s, n) => `<tr class="sez"><th class="lbl" colspan="1"><button class="tg-tog" data-sez="${s.id}" aria-expanded="${!chiuse.has(s.id)}">${chiuse.has(s.id) ? '▸' : '▾'} ${s.t}${n ? ` <span class="note">${n} righe</span>` : ''}</button></th><td colspan="${giorni.length}"></td></tr>`;
    const out = [];
    SEZIONI_TES.forEach((s) => {
      const rr = G.righe.filter((r) => r.sezione === s.id);
      if (s.id === 'saldo') {
        out.push(testa(s));
        out.push(calc('Totale uscite', (g) => g.eff.uscite, 'sub'));
        out.push(calc('Netto del giorno', (g) => g.eff.netto, 'sub'));
        out.push(calc('Saldo di cassa', (g) => g.eff.cassa, 'big'));
        if (!chiuse.has(s.id)) { out.push(calc('Saldo previsto', (g) => g.base.cassa, 'prev')); out.push(calc('Scostamento dalla previsione', (g) => g.eff.cassa - g.base.cassa, 'dev', { delta: 1 })); }
        return;
      }
      if (s.id === 'castelletti') {
        out.push(testa(s));
        out.push(calc('Utilizzo castelletto (anticipi del giorno)', (g) => g.eff.utilizzo, 'sub'));
        if (!chiuse.has(s.id)) {
          G.banche.forEach((b) => out.push(calc('Castelletto ' + esc(b), (g) => g.eff.castelletti[b], '')));
          out.push(calc('Anticipi non attribuiti a una banca (cumulati)', (g) => g.eff.attesa, ''));
        }
        out.push(calc('Castelletto totale disponibile', (g) => g.eff.castellettoTotale, 'big'));
        if (!chiuse.has(s.id)) { out.push(calc('Castelletto totale previsto', (g) => g.base.castellettoTotale, 'prev')); out.push(calc('Scostamento dalla previsione', (g) => g.eff.castellettoTotale - g.base.castellettoTotale, 'dev', { delta: 1 })); }
        return;
      }
      if (!rr.length) return;
      out.push(testa(s, rr.length));
      if (!chiuse.has(s.id)) rr.forEach((r) => out.push(riga(r)));
      if (s.tot) out.push(calc(s.totT, (g) => g.eff[s.tot], 'tot'));
    });
    return `<table class="tg"><thead><tr><th class="lbl corner">Riga · giorno</th>${th}</tr></thead><tbody>${out.join('')}</tbody></table>`;
  }
  function kpiGriglia(G) {
    const W = G.giorni.filter((g) => g.modificabile); if (!W.length) return '';
    const ult = W[W.length - 1], minC = W.reduce((a, g) => (g.eff.cassa < a.eff.cassa ? g : a), W[0]), minK = W.reduce((a, g) => (g.eff.castellettoTotale < a.eff.castellettoTotale ? g : a), W[0]);
    const neg = W.filter((g) => g.eff.cassa < 0).length, d = ult.eff.cassa - ult.base.cassa, nb = Object.keys(state.tesBozza).length;
    const dd = (x) => (Math.abs(x) < 0.5 ? 'in linea con la previsione' : `<b class="${x > 0 ? 'up' : 'down'}">${x > 0 ? '+' : '−'}${eurK(Math.abs(x)).replace('−', '')}</b> vs previsione`);
    return `
      ${kpi(`Saldo di cassa al ${dayLbl(ult.data)}`, eurK(ult.eff.cassa), dd(d))}
      ${kpi('Saldo minimo nel periodo', eurK(minC.eff.cassa), `${dayLbl(minC.data)} · ${dd(minC.eff.cassa - minC.base.cassa)}`)}
      ${kpi('Castelletto disponibile minimo', eurK(minK.eff.castellettoTotale), `${dayLbl(minK.data)} · ${dd(minK.eff.castellettoTotale - minK.base.castellettoTotale)}`)}
      ${kpi('Giorni con cassa negativa', String(neg), neg ? 'nel periodo modificabile' : 'nessuno nel periodo modificabile', null, neg ? 'warn' : '')}
      ${kpi('Celle modificate', String(G.modificate), nb ? `<b class="down">${nb} da salvare</b>` : Object.keys(state.tes.salvate).length ? (tesInDb() ? 'tutte salvate nel database' : 'salvate in questo browser') : 'nessuna: valgono le previsioni')}`;
  }
  function barraGriglia() {
    const nb = Object.keys(state.tesBozza).length, a = state.tes;
    const dove = tesInDb() ? 'nel database' : a.stato === 'accesso' || a.stato === 'errore' ? 'in questo browser' : 'in questo browser';
    const banner = tesInDb() ? `<span class="pill good">Database del portale · ${esc(a.utente || '')}</span>`
      : a.stato === 'accesso' ? `<a class="btn" href="${esc(URL_ACCESSO)}?vai=tesoreria">Accedi per salvare nel database</a>`
        : a.stato === 'errore' ? `<span class="pill warn">Database non raggiungibile: salvo in questo browser</span> <button class="btn ghost" id="tg-riprova">Riprova</button>`
          : '<span class="pill neutral">Salvataggio in questo browser</span>';
    return `<button class="btn primary" id="tg-salva" ${nb ? '' : 'disabled'}>Salva ${dove}${nb ? ` (${nb})` : ''}</button>
      <button class="btn ghost" id="tg-annulla" ${nb ? '' : 'disabled'}>Annulla le modifiche non salvate</button>
      <button class="btn ghost" id="tg-ripristina" ${state.tesSel ? '' : 'disabled'} title="La cella selezionata torna alla previsione del foglio">Riporta la cella alla previsione</button>
      <div class="seg" role="group" aria-label="Giorni"><button data-tgv="finestra" aria-pressed="${state.tesUi.vista === 'finestra'}">Da oggi a +3 mesi</button><button data-tgv="tutto" aria-pressed="${state.tesUi.vista === 'tutto'}">Anche i giorni passati</button></div>
      <button class="btn ghost" id="tg-csv">${icon('down')} Esporta CSV</button>
      ${banner}`;
  }
  V.tesoreria = () => {
    const G = grigliaModello();
    if (!G) return { html: `<div class="callout warn">Mancano le tabelle <code>tesoreria_righe</code> e <code>tesoreria_previsione</code>: caricale dalla pagina <a href="#dati">Fonti dati</a>.</div>` };
    const html = `
      <div class="kpis" id="tg-kpi">${kpiGriglia(G)}</div>
      <section class="panel c12 fade-in tg-panel">
        <div class="panel-h"><h2>Tesoreria giornaliera modificabile</h2><span class="hint">righe come nel mese di dicembre 2026 del foglio Pianificazione AFC Evolution · celle evidenziate modificabili dal ${dayLbl(state.tes.oggi)} al ${dayLbl(G.fine)}</span></div>
        <div class="row tg-bar" id="tg-bar">${barraGriglia()}</div>
        <div class="tg-wrap" id="tg-wrap" tabindex="0" aria-label="Griglia di tesoreria: frecce per spostarsi, Invio o un numero per modificare, Canc per azzerare, incolla da Excel">${''}</div>
        <p class="note tg-legenda"><span class="sw ed"></span> modificabile <span class="sw mod"></span> modificata e salvata <span class="sw bozza"></span> da salvare <span class="tag">A</span> anticipo (usa il castelletto) · <i>mod. dic</i> = giorno oltre la previsione del foglio, stimato sul giorno lavorativo corrispondente di dicembre 2026. Frecce, Invio e Tab per muoversi; scrivi un numero (anche <code>=1200+350</code>) per modificare; Canc azzera; Ctrl+V incolla un blocco copiato da Excel.</p>
      </section>
      <div class="grid">
        ${panel('Saldo di cassa', 'con le modifiche e previsto · giorni da oggi a +3 mesi', '<div id="ch-tg-cassa" class="chart tall"></div>', 'c6')}
        ${panel('Castelletto totale disponibile', 'con le modifiche e previsto', '<div id="ch-tg-cast" class="chart tall"></div>', 'c6')}
      </div>`;
    return { html, after: () => { disegnaGriglia(G); bindGriglia(); } };
  };
  let chTgCassa = null, chTgCast = null;
  function disegnaGriglia(G) {
    G = G || grigliaModello();
    const giorni = state.tesUi.vista === 'tutto' ? G.giorni : G.giorni.filter((g) => !g.passato);
    const wrap = $('#tg-wrap'); if (!wrap) return;
    wrap.innerHTML = tabellaGriglia(G, giorni);
    $('#tg-kpi').innerHTML = kpiGriglia(G);
    $('#tg-bar').innerHTML = barraGriglia(); bindBarra();
    const W = G.giorni.filter((g) => g.modificabile), x = W.map((g) => dayLbl(g.data));
    const opz = (eff, base, nomeE, nomeB) => baseOpt({ xAxis: Object.assign(baseOpt().xAxis, { data: x }), series: [
      lineS(nomeB, W.map(base), 3, { lineStyle: { width: 2, color: cv('--fg-3'), type: 'dashed' }, itemStyle: { color: cv('--fg-3') } }),
      lineS(nomeE, W.map(eff), 0, { areaStyle: area(series(0)), markLine: { silent: true, symbol: 'none', lineStyle: { color: cv('--bad'), type: 'dotted' }, label: { formatter: 'zero', color: cv('--fg-3') }, data: [{ yAxis: 0 }] } })] });
    const o1 = opz((g) => g.eff.cassa, (g) => g.base.cassa, 'Saldo con le modifiche', 'Saldo previsto'), o2 = opz((g) => g.eff.castellettoTotale, (g) => g.base.castellettoTotale, 'Castelletto con le modifiche', 'Castelletto previsto');
    if (chTgCassa && !chTgCassa.isDisposed() && charts.includes(chTgCassa)) { chTgCassa.setOption(o1); chTgCast.setOption(o2); }
    else { chTgCassa = mount('ch-tg-cassa', o1); chTgCast = mount('ch-tg-cast', o2); }
  }
  function cellaSel() { return state.tesSel ? $(`#tg-wrap td[data-d="${state.tesSel.d}"][data-c="${state.tesSel.c}"]`) : null; }
  function seleziona(td, scorri) {
    $$('#tg-wrap td.sel').forEach((x) => x.classList.remove('sel'));
    if (!td) { state.tesSel = null; return; }
    td.classList.add('sel'); state.tesSel = { d: td.dataset.d, c: td.dataset.c };
    const b = $('#tg-ripristina'); if (b) b.disabled = false;
    if (scorri) {
      const w = $('#tg-wrap'), lbl = w.querySelector('th.lbl'), lw = lbl ? lbl.offsetWidth : 0;
      const l = td.offsetLeft, r = l + td.offsetWidth;
      if (l - lw < w.scrollLeft) w.scrollLeft = l - lw; else if (r > w.scrollLeft + w.clientWidth) w.scrollLeft = r - w.clientWidth;
      td.scrollIntoView({ block: 'nearest' });
    }
  }
  function imposta(modifiche) { // [{d, c, v}] v = numero o null (= previsione)
    const G = grigliaModello(); let n = 0;
    modifiche.forEach(({ d, c, v }) => {
      const g = G.giorni.find((x) => x.data === d); if (!g || !g.modificabile || !G.valori[d] || !G.valori[d][c]) return;
      const k = d + '|' + c, base = G.valori[d][c].base, salvata = Object.prototype.hasOwnProperty.call(state.tes.salvate, k) ? state.tes.salvate[k] : null;
      let nuovo = v == null || Math.abs(v - base) < 0.005 ? null : Math.round(v * 100) / 100; // uguale alla previsione = nessuna modifica
      if ((nuovo == null && salvata == null) || (nuovo != null && salvata != null && Math.abs(nuovo - salvata) < 0.005)) delete state.tesBozza[k];
      else state.tesBozza[k] = nuovo;
      n++;
    });
    salvaBozza(); disegnaGriglia();
    return n;
  }
  function muovi(dr, dc) {
    const td = cellaSel(); if (!td) return;
    const tr = td.parentElement, rows = $$('#tg-wrap tr.in'), ri = rows.indexOf(tr), ci = Array.prototype.indexOf.call(tr.children, td);
    const nr = rows[Math.max(0, Math.min(rows.length - 1, ri + dr))], nc = Math.max(1, Math.min(nr.children.length - 1, ci + dc));
    seleziona(nr.children[nc], true);
  }
  function modifica(td, iniziale) {
    if (!td || !td.classList.contains('ed') || td.querySelector('input')) return;
    const G = grigliaModello(), v = G.valori[td.dataset.d][td.dataset.c].eff;
    const inp = document.createElement('input'); inp.type = 'text'; inp.inputMode = 'decimal'; inp.className = 'tg-in';
    inp.value = iniziale != null ? iniziale : Math.abs(v) < 0.005 ? '' : String(v).replace('.', ',');
    td.textContent = ''; td.appendChild(inp); inp.focus(); if (iniziale == null) inp.select();
    let chiuso = false;
    const chiudi = (salva, dr, dc) => {
      if (chiuso) return; chiuso = true;
      if (salva) { try { imposta([{ d: td.dataset.d, c: td.dataset.c, v: leggiNumero(inp.value) }]); } catch (e) { toast('Valore non valido: scrivi un numero, ad esempio 1.250,50 o =1000+250'); disegnaGriglia(); } }
      else disegnaGriglia();
      const nuovo = $(`#tg-wrap td[data-d="${td.dataset.d}"][data-c="${td.dataset.c}"]`); seleziona(nuovo, false);
      $('#tg-wrap').focus({ preventScroll: true });
      if (dr || dc) muovi(dr, dc);
    };
    inp.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') { e.preventDefault(); chiudi(true, e.shiftKey ? -1 : 1, 0); }
      else if (e.key === 'Tab') { e.preventDefault(); chiudi(true, 0, e.shiftKey ? -1 : 1); }
      else if (e.key === 'Escape') { e.preventDefault(); chiudi(false); }
      e.stopPropagation();
    });
    inp.addEventListener('blur', () => chiudi(true));
  }
  async function salvaGriglia() {
    const voci = Object.entries(state.tesBozza); if (!voci.length) return;
    const btn = $('#tg-salva'); if (btn) btn.disabled = true;
    if (tesInDb()) {
      try {
        const r = await fetch(URL_TES, { method: 'PUT', credentials: 'same-origin', redirect: 'manual', headers: { 'Content-Type': 'application/json', Accept: 'application/json' }, body: JSON.stringify(voci.map(([k, v]) => ({ data: k.slice(0, 10), codice: k.slice(11), valore: v }))) });
        if (r.type === 'opaqueredirect' || r.status === 401) throw new Error('Sessione del back office scaduta: accedi di nuovo e poi salva (le modifiche restano in questo browser)');
        if (!r.ok) { let m = 'HTTP ' + r.status; try { m = (await r.json()).errore || m; } catch (e) { /* */ } throw new Error(m); }
        const j = await r.json(); applicaRisposta(Object.assign({ utente: state.tes.utente }, j));
        state.tesBozza = {}; salvaBozza(); disegnaGriglia(); toast(`${j.salvate} celle salvate nel database`);
      } catch (e) { toast(e.message); if (btn) btn.disabled = false; }
      return;
    }
    const loc = lsJson(LS_TES, {});
    voci.forEach(([k, v]) => { if (v == null) delete loc[k]; else loc[k] = v; });
    lsSet(LS_TES, JSON.stringify(loc)); state.tes.salvate = loc; state.tesBozza = {}; salvaBozza(); disegnaGriglia();
    toast(`${voci.length} celle salvate in questo browser`);
  }
  function bindBarra() {
    $('#tg-salva')?.addEventListener('click', salvaGriglia);
    $('#tg-annulla')?.addEventListener('click', () => { state.tesBozza = {}; salvaBozza(); disegnaGriglia(); toast('Modifiche non salvate annullate'); });
    $('#tg-ripristina')?.addEventListener('click', () => { const s = state.tesSel; if (s && imposta([{ d: s.d, c: s.c, v: null }])) toast('La cella torna alla previsione: salva per confermare'); });
    $('#tg-riprova')?.addEventListener('click', () => caricaTesoreria().then(() => disegnaGriglia()));
    $$('[data-tgv]').forEach((b) => b.addEventListener('click', () => {
      state.tesUi.vista = b.dataset.tgv; salvaUi(); disegnaGriglia();
      const w = $('#tg-wrap'), th = w.querySelector('thead th.ed-col'), lbl = w.querySelector('th.lbl'); w.scrollLeft = th && lbl ? Math.max(0, th.offsetLeft - lbl.offsetWidth) : 0;
    }));
    $('#tg-csv')?.addEventListener('click', () => {
      const G = grigliaModello(), gg = state.tesUi.vista === 'tutto' ? G.giorni : G.giorni.filter((g) => !g.passato);
      const righe = G.righe.map((r) => Object.assign({ codice: r.codice, riga: r.etichetta }, Object.fromEntries(gg.map((g) => [g.data, G.valori[g.data][r.codice].eff]))));
      [['saldo_cassa', 'Saldo di cassa', (g) => g.eff.cassa], ['saldo_previsto', 'Saldo previsto', (g) => g.base.cassa], ['castelletto_totale', 'Castelletto totale disponibile', (g) => g.eff.castellettoTotale], ['castelletto_previsto', 'Castelletto totale previsto', (g) => g.base.castellettoTotale]]
        .forEach(([c, t, f]) => righe.push(Object.assign({ codice: c, riga: t }, Object.fromEntries(gg.map((g) => [g.data, Math.round(f(g) * 100) / 100])))));
      download('tesoreria-giornaliera.csv', D.toCSV(righe, ['codice', 'riga', ...gg.map((g) => g.data)]));
    });
  }
  function bindGriglia() {
    const wrap = $('#tg-wrap');
    wrap.addEventListener('click', (e) => {
      const tog = e.target.closest('[data-sez]');
      if (tog) { const s = new Set(state.tesUi.chiuse); s.has(tog.dataset.sez) ? s.delete(tog.dataset.sez) : s.add(tog.dataset.sez); state.tesUi.chiuse = Array.from(s); salvaUi(); disegnaGriglia(); return; }
      const td = e.target.closest('td[data-c]'); if (td && !td.querySelector('input')) { seleziona(td); wrap.focus({ preventScroll: true }); }
    });
    wrap.addEventListener('dblclick', (e) => { const td = e.target.closest('td.ed'); if (td) modifica(td); });
    wrap.addEventListener('keydown', (e) => {
      if (e.target !== wrap) return;
      const td = cellaSel();
      if (!td) { if (e.key.startsWith('Arrow')) { const p = wrap.querySelector('td.ed') || wrap.querySelector('td[data-c]'); if (p) { seleziona(p, true); e.preventDefault(); } } return; }
      const mv = { ArrowUp: [-1, 0], ArrowDown: [1, 0], ArrowLeft: [0, -1], ArrowRight: [0, 1] }[e.key];
      if (mv) { e.preventDefault(); muovi(mv[0], mv[1]); return; }
      if (e.key === 'Tab') { e.preventDefault(); muovi(0, e.shiftKey ? -1 : 1); return; }
      if (e.key === 'Enter' || e.key === 'F2') { e.preventDefault(); if (td.classList.contains('ed')) modifica(td); else toast('I giorni passati non si modificano'); return; }
      if (e.key === 'Delete' || e.key === 'Backspace') { e.preventDefault(); if (td.classList.contains('ed')) imposta([{ d: td.dataset.d, c: td.dataset.c, v: 0 }]), seleziona(cellaSel()); return; }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'c') { const G = grigliaModello(); copy(String(G.valori[td.dataset.d][td.dataset.c].eff).replace('.', ',')); e.preventDefault(); return; }
      if (!e.ctrlKey && !e.metaKey && !e.altKey && /^[0-9=,.\-+]$/.test(e.key)) { e.preventDefault(); if (td.classList.contains('ed')) modifica(td, e.key); else toast('I giorni passati non si modificano'); }
    });
    wrap.addEventListener('paste', (e) => {
      const td = cellaSel(); if (!td || e.target !== wrap) return;
      e.preventDefault();
      const testo = (e.clipboardData || window.clipboardData).getData('text') || '';
      const blocco = testo.replace(/\r/g, '').replace(/\n$/, '').split('\n').map((l) => l.split('\t'));
      const rows = $$('#tg-wrap tr.in'), ri = rows.indexOf(td.parentElement), ci = Array.prototype.indexOf.call(td.parentElement.children, td);
      const mod = []; let errori = 0;
      blocco.forEach((linea, i) => { const tr = rows[ri + i]; if (!tr) return; linea.forEach((val, j) => { const cel = tr.children[ci + j]; if (!cel || !cel.dataset.c) return; try { mod.push({ d: cel.dataset.d, c: cel.dataset.c, v: leggiNumero(val) }); } catch (err) { errori++; } }); });
      const n = imposta(mod); seleziona(cellaSel());
      toast(`${n} celle incollate${mod.length - n ? ` · ${mod.length - n} fuori dai giorni modificabili` : ''}${errori ? ` · ${errori} valori non numerici ignorati` : ''}`);
    });
    if (!state.tesSel) { const p = wrap.querySelector('td.ed'); if (p) seleziona(p); }
  }
  window.addEventListener('beforeunload', (e) => { if (Object.keys(state.tesBozza).length && tesInDb()) { e.preventDefault(); e.returnValue = ''; } });

  function render() {
    disposeCharts();
    renderNav(); renderTop();
    const view = (V[state.route] || V.panoramica)();
    const c = $('#content'); c.innerHTML = view.html;
    $$('[data-yseg]').forEach((b) => b.addEventListener('click', () => { state.tYear[b.dataset.yseg] = +b.dataset.y; render(); }));
    try { view.after && view.after(); } catch (e) { console.error(e); }
  }
  function route() { let h = (location.hash || '').replace('#', ''); if (h === 'griglia') h = 'tesoreria'; state.route = ROUTES.some((r) => r.id === h) ? h : 'panoramica'; $('#side').classList.remove('open'); render(); window.scrollTo(0, 0); }

  async function boot() {
    $('#content').innerHTML = '<div class="loading"><div class="spinner"></div><div>Caricamento delle tabelle…</div></div>';
    const [res] = await Promise.all([D.loadAll(CFG), caricaArchivio(), caricaTesoreria()]);
    if (res.accesso) {
      $('#content').innerHTML = `<div class="loading"><b>Serve l’accesso</b><div class="note">I dati del cruscotto stanno nel database del portale: entra con l’utente del back office.</div><a class="btn" href="${esc(URL_ACCESSO)}">Accedi</a></div>`;
      renderNav(); return;
    }
    state.tables = res.tables; state.status = res.status; state.loadedAt = res.caricatoIl; state._mo = null;
    try { state.base = E.compute(state.tables, E.defaultScenario()); state.model = scenarioAttivo() ? E.compute(state.tables, state.scenario) : state.base; }
    catch (e) { console.error(e); $('#content').innerHTML = `<div class="loading"><b>Impossibile calcolare il modello</b><div class="note">${esc(e.message)}. Controlla le tabelle nella pagina Fonti dati.</div><a class="btn" href="#dati">Apri Fonti dati</a></div>`; renderNav(); return; }
    route();
  }

  // ------------------------------------------------------------------ init
  function applyTheme(t) { if (t) document.documentElement.setAttribute('data-theme', t); else document.documentElement.removeAttribute('data-theme'); }
  applyTheme(lsGet(LS_THEME));
  function init() {
    if (CFG.appTitle) { $('#brand-name').textContent = CFG.appTitle; }
    if (CFG.appSubtitle) $('#brand-sub').textContent = CFG.appSubtitle;
    $('#theme-btn').innerHTML = icon('sun'); $('#menu-btn').innerHTML = icon('menu');
    $('#theme-btn').addEventListener('click', () => { const cur = document.documentElement.getAttribute('data-theme') || (matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark'); const nx = cur === 'dark' ? 'light' : 'dark'; applyTheme(nx); lsSet(LS_THEME, nx); render(); });
    $('#menu-btn').addEventListener('click', () => $('#side').classList.toggle('open'));
    $('#reload-btn').addEventListener('click', () => boot());
    matchMedia('(prefers-color-scheme: light)').addEventListener('change', () => { if (!document.documentElement.getAttribute('data-theme') && state.model) render(); });
    window.addEventListener('hashchange', route);
    boot();
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
})();
