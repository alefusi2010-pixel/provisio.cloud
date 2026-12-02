/* IFM · Motore di calcolo della pianificazione strategico-finanziaria Active Network
 * Replica la catena del file Excel:
 *   Regole di ingaggio → Dettaglio costi / Flussi in ingresso → fogli 2027…2030
 *   → Business Plan 2027-2030 → Calcolo Valore aggiunto → Business Plan Active Network
 *   + Evoluzione finanziamenti, Scenario Bond, Scenario BCE, Strategia finanziaria, Situazione FIDI.
 * Nessuna dipendenza: funziona nel browser e in Node.
 */
(function (root) {
  'use strict';

  const YEARS = [2027, 2028, 2029, 2030];
  const MESI_IT = ['Gennaio','Febbraio','Marzo','Aprile','Maggio','Giugno','Luglio','Agosto','Settembre','Ottobre','Novembre','Dicembre'];

  const ym = (s) => String(s).slice(0, 7);                 // "2027-01"
  const yearOf = (s) => +String(s).slice(0, 4);
  const monthOf = (s) => +String(s).slice(5, 7);
  const monthsBetween = (a, b) => (yearOf(b) - yearOf(a)) * 12 + (monthOf(b) - monthOf(a));
  const sum = (arr, f) => arr.reduce((t, x) => t + (f ? f(x) : x), 0);
  const avg = (arr) => (arr.length ? sum(arr) / arr.length : 0);
  const n = (v) => { const x = typeof v === 'number' ? v : parseFloat(String(v ?? '').replace(',', '.')); return isFinite(x) ? x : 0; };
  const addMonths = (s, k) => { let y = yearOf(s), m = monthOf(s) - 1 + k; y += Math.floor(m / 12); m = ((m % 12) + 12) % 12; return `${y}-${String(m + 1).padStart(2, '0')}-01`; };

  /** French amortisation payment (Excel -PMT). */
  function pmt(rateMonthly, nper, pv) {
    if (!rateMonthly) return pv / nper;
    return (pv * rateMonthly) / (1 - Math.pow(1 + rateMonthly, -nper));
  }
  function amortSchedule(capitale, tassoAnnuo, nRate, primoMese) {
    const r = tassoAnnuo / 12, rata = pmt(r, nRate, capitale);
    const rows = []; let deb = capitale;
    for (let i = 1; i <= nRate; i++) {
      const interessi = deb * r, quota = Math.min(deb, rata - interessi), res = Math.max(0, deb - quota);
      rows.push({ n: i, mese: addMonths(primoMese, i - 1), debitoIniziale: deb, rata, interessi, quotaCapitale: quota, debitoResiduo: res });
      deb = res;
    }
    return rows;
  }

  /** Valore di una voce secondo la sua regola (Regole di ingaggio). */
  function ruleValue(rule, k) {
    const base = n(rule.base_nov26), p = n(rule.parametro), min = n(rule.minimo);
    switch (rule.regola) {
      case 'lineare': return Math.max(min, base + p * k);
      case 'composto': return Math.max(min, base * Math.pow(1 + p, k));
      case 'fisso': return base;
      default: return null;
    }
  }

  function rating(score) {
    if (score <= 1.25) return 'AAA'; if (score <= 1.75) return 'AA'; if (score <= 2.25) return 'A';
    if (score <= 2.75) return 'BBB'; if (score <= 3.25) return 'BB'; if (score <= 4) return 'B'; return 'CCC';
  }

  /** Scenario neutro (riproduce il file Excel). */
  function defaultScenario() {
    return { shockEntrate: 0, shockUscite: 0, shockTassi: 0, regole: {}, parametri: {}, strategia: {}, bond: {}, nome: 'Base (Excel)' };
  }

  /**
   * compute(tables, scenario) → modello completo.
   * tables: oggetto con gli array delle tabelle (vedi schema in data.js).
   */
  /**
   * Operazioni pianificate → occorrenze datate (le ripetizioni mensili restano sullo stesso giorno, o sull'ultimo del mese).
   * Ogni occorrenza: { op, data, mese, importo, segno } con segno +1 per entrate/finanziamenti e −1 per uscite/rimborsi.
   */
  function expandOps(ops) {
    const out = [];
    (ops || []).forEach((op) => {
      const imp = Math.abs(n(op.importo)); if (!imp || !/^\d{4}-\d{2}-\d{2}/.test(op.data || '')) return;
      const rip = Math.max(1, Math.min(120, Math.round(n(op.ripetizioni) || 1)));
      const [y0, m0, d0] = op.data.slice(0, 10).split('-').map(Number);
      const segno = op.tipo === 'entrata' || op.tipo === 'finanziamento' ? 1 : -1;
      for (let i = 0; i < rip; i++) {
        const y = y0 + Math.floor((m0 - 1 + i) / 12), mo = ((m0 - 1 + i) % 12) + 1;
        const dd = Math.min(d0, new Date(Date.UTC(y, mo, 0)).getUTCDate());
        const data = `${y}-${String(mo).padStart(2, '0')}-${String(dd).padStart(2, '0')}`;
        out.push({ op, data, mese: data.slice(0, 8) + '01', importo: imp, segno, occorrenza: i + 1 });
      }
    });
    return out.sort((a, b) => (a.data < b.data ? -1 : a.data > b.data ? 1 : 0));
  }

  function compute(tables, scenario) {
    scenario = Object.assign(defaultScenario(), scenario || {});
    // ---------- parametri
    const P = {};
    (tables.parametri || []).forEach((r) => { const v = r.valore; P[r.chiave] = isFinite(+v) && String(v).trim() !== '' && !/^\d{4}-\d{2}/.test(v) ? +v : v; });
    Object.assign(P, scenario.parametri || {});
    const PA = {}; (tables.parametri_annui || []).forEach((r) => { const o = {}; for (const k in r) o[k] = k === 'anno' ? +r[k] : n(r[k]); PA[+r.anno] = o; });
    const baseline = P.mese_baseline || '2026-11-01';
    const ivaRicavi = n(P.iva_ricavi ?? 0.22);

    // ---------- anagrafica voci
    const voci = {}; (tables.voci || []).forEach((v) => (voci[v.voce] = v));
    const vociUscita = (tables.voci || []).filter((v) => v.tipo === 'uscita').map((v) => v.voce);
    const vociEntrata = (tables.voci || []).filter((v) => v.tipo === 'entrata').map((v) => v.voce);

    // ---------- pivot mese × voce
    const pivot = (rows) => { const m = {}; rows.forEach((r) => { const k = ym(r.mese) + '-01'; (m[k] = m[k] || {})[r.voce] = (m[k]?.[r.voce] || 0) + n(r.importo); }); return m; };
    const costSeed = pivot(tables.costi_mensili || []);
    const inSeed = pivot(tables.entrate_mensili || []);
    // voci presenti nei dati ma non in anagrafica → aggiunte come "Altro"
    const ensure = (seed, tipo, list) => Object.values(seed).forEach((row) => Object.keys(row).forEach((v) => { if (!voci[v]) { voci[v] = { voce: v, tipo, macrocategoria: 'Altro', core: 'no', in_valore_aggiunto: 'no', aliquota_iva: 0, quota_iva_recuperabile: 1, regola: 'tabella' }; list.push(v); } }));
    ensure(costSeed, 'uscita', vociUscita); ensure(inSeed, 'entrata', vociEntrata);

    const mesi = Array.from(new Set([...Object.keys(costSeed), ...Object.keys(inSeed)])).sort();
    const shockE = n(scenario.shockEntrate), shockU = n(scenario.shockUscite), shockT = n(scenario.shockTassi);

    // debito mensile (tabella)
    const debTab = {}; (tables.debito_mensile || []).forEach((r) => (debTab[ym(r.mese) + '-01'] = { debito: n(r.debito_ml), cast: n(r.utilizzo_castelletti), servizio: n(r.servizio_debito) }));

    // ---------- operazioni pianificate (scenario.operazioni)
    const occ = expandOps(scenario.operazioni);
    const occByMonth = {}; occ.forEach((o) => (occByMonth[o.mese] = occByMonth[o.mese] || []).push(o));
    const VOCE_OP_U = 'Operazioni pianificate · uscite', VOCE_OP_E = 'Operazioni pianificate · entrate', VOCE_FIN = 'Nuovi finanziamenti', VOCE_RIMB = 'Rimborsi anticipati';
    if (occ.length) {
      [[VOCE_OP_U, 'uscita'], [VOCE_OP_E, 'entrata'], [VOCE_FIN, 'entrata'], [VOCE_RIMB, 'uscita']].forEach(([v, tipo]) => { if (!voci[v]) voci[v] = { voce: v, tipo, macrocategoria: 'Operazioni pianificate', core: 'no', in_valore_aggiunto: 'no', aliquota_iva: 0, quota_iva_recuperabile: 1, regola: 'tabella' }; });
    }
    const debitoOps = (m) => sum(occ.filter((o) => o.mese <= m && (o.op.tipo === 'finanziamento' || o.op.tipo === 'rimborso')), (o) => o.segno * o.importo);

    // ---------- flussi mensili con regole e shock
    const flussi = mesi.map((m) => {
      const k = monthsBetween(baseline, m);
      const ent = {}, usc = {};
      let entTotOps = null;
      vociEntrata.forEach((v) => {
        let val = inSeed[m]?.[v] || 0;
        const ov = scenario.regole[v];
        if (ov && voci[v] && voci[v].regola !== 'tabella') {
          const a = ruleValue(Object.assign({}, voci[v], ov), k), b = ruleValue(voci[v], k);
          if (a != null && b != null) val += a - b;
        }
        ent[v] = val * (1 + shockE);
      });
      const entSeed = sum(vociEntrata, (v) => inSeed[m]?.[v] || 0);
      const entTot = sum(vociEntrata, (v) => ent[v]);
      vociUscita.forEach((v) => {
        let val = costSeed[m]?.[v] || 0;
        const meta = voci[v] || {}, ov = scenario.regole[v];
        if (meta.regola === 'perc_entrate') {
          const pSeed = n(meta.parametro), pNew = ov && ov.parametro != null ? n(ov.parametro) : pSeed;
          val += entTot * pNew - entSeed * pSeed;
        } else if (ov && meta.regola && meta.regola !== 'tabella') {
          const a = ruleValue(Object.assign({}, meta, ov), k), b = ruleValue(meta, k);
          if (a != null && b != null) val += a - b;
        }
        usc[v] = val * (1 + shockU);
      });
      // operazioni pianificate del mese
      const uscPrima = sum(Object.values(usc));
      const opsMese = occByMonth[m] || [];
      const rett = {};
      opsMese.forEach((o) => {
        const t = o.op.tipo;
        if (t === 'finanziamento') { ent[VOCE_FIN] = (ent[VOCE_FIN] || 0) + o.importo; return; }
        if (t === 'rimborso') { usc[VOCE_RIMB] = (usc[VOCE_RIMB] || 0) + o.importo; return; }
        const mappa = t === 'entrata' ? ent : usc, lista = t === 'entrata' ? vociEntrata : vociUscita;
        const voce = o.op.voce && lista.includes(o.op.voce) ? o.op.voce : null;
        if (voce && o.op.natura === 'rettifica') { const k = t + '|' + voce; rett[k] = (rett[k] || 0) + o.importo; return; }
        const k = voce || (t === 'entrata' ? VOCE_OP_E : VOCE_OP_U);
        mappa[k] = (mappa[k] || 0) + o.importo;
      });
      Object.entries(rett).forEach(([k, v]) => { const [t, voce] = k.split('|'); (t === 'entrata' ? ent : usc)[voce] = v; });
      if (opsMese.length) { entTotOps = sum(Object.values(ent)); }
      const d0 = debTab[m] || { debito: 0, cast: 0, servizio: 0 };
      const d = Object.assign({}, d0, { debito: Math.max(0, d0.debito + debitoOps(m)) });
      const extraTassi = d.debito * shockT / 12;           // maggiori interessi sul debito M/L
      if (extraTassi) usc['Maggiori interessi (scenario tassi)'] = extraTassi;
      const entrate = entTotOps != null ? entTotOps : entTot;
      const core = sum(Object.keys(usc), (v) => (voci[v]?.core === 'si' ? usc[v] : 0));
      const totali = sum(Object.values(usc));
      const deltaOps = opsMese.length ? (entrate - entTot) - (totali - extraTassi - uscPrima) : 0;
      return { mese: m, anno: yearOf(m), mm: monthOf(m), deltaOps, entrate, usciteCore: core, altreUscite: totali - core, usciteTotali: totali, cf: entrate - totali, ent, usc, debito: d.debito, castelletti: d.cast, servizio: d.servizio + extraTassi };
    });
    const byMonth = {}; flussi.forEach((f) => (byMonth[f.mese] = f));

    // ---------- conto economico per anno (Calcolo Valore aggiunto)
    const ce = {};
    const allYears = Array.from(new Set(flussi.map((f) => f.anno))).sort();
    allYears.forEach((y) => {
      const fm = flussi.filter((f) => f.anno === y);
      const entrateLorde = sum(fm, (f) => f.entrate);
      const ricaviNetti = entrateLorde / (1 + ivaRicavi);
      let costiLordi = 0, ivaDetraibile = 0;
      const classificazione = {};
      fm.forEach((f) => Object.entries(f.usc).forEach(([v, val]) => {
        const meta = voci[v] || {};
        const c = (classificazione[v] = classificazione[v] || { voce: v, macro: meta.macrocategoria || 'Altro', inVA: meta.in_valore_aggiunto === 'si', aliquota: n(meta.aliquota_iva), lordo: 0, iva: 0 });
        c.lordo += val;
      }));
      Object.values(classificazione).forEach((c) => { c.iva = c.inVA ? (c.lordo * c.aliquota / (1 + c.aliquota)) * n(voci[c.voce]?.quota_iva_recuperabile ?? 1) : 0; c.netto = c.lordo - c.iva; if (c.inVA) { costiLordi += c.lordo; ivaDetraibile += c.iva; } });
      const costiNetti = costiLordi - ivaDetraibile;
      const va = ricaviNetti - costiNetti;
      const pa = PA[y] || {};
      const sv = (name) => sum(fm, (f) => f.usc[name] || 0);
      const personale = sv('STIPENDI') + sv('COMPENSI AMMINISTRATORI') + (pa.f24_figurativo_personale ? pa.f24_figurativo_personale : sv('ERARIO F24'));
      const ebitda = va - personale;
      const amm = n(P.ammortamenti);
      const ebit = ebitda - amm;
      const intComp = sv('INTERESSI PASSIVI E COMPETENZE');
      const intPiani = sv('ERARIO RATEIZZAZIONE 2026–2030 - QUOTA INTERESSI');
      const intExtra = sv('Maggiori interessi (scenario tassi)');
      const interessi = n(pa.interessi_mutui) + n(pa.interessi_leasing) + intComp + intPiani + intExtra;
      const uai = ebit - interessi;
      const imposte = Math.max(0, (ebit - intComp - intExtra - n(pa.interessi_deducibili_extra)) * n(pa.aliquota_fiscale) - n(pa.credito_rs));
      const utile = uai - imposte;
      const creditoRS = Math.min(Math.max(0, uai * n(pa.aliquota_fiscale)), n(pa.credito_rs));
      // IVA trimestrale (debito erariale stimato)
      const trimestri = [1, 2, 3, 4].map((q) => {
        const qm = fm.filter((f) => Math.ceil(f.mm / 3) === q);
        const lordi = sum(qm, (f) => f.entrate), netti = lordi / (1 + ivaRicavi);
        let cl = 0, ci = 0; qm.forEach((f) => Object.entries(f.usc).forEach(([v, val]) => { const meta = voci[v] || {}; if (meta.in_valore_aggiunto === 'si') { cl += val; ci += val * n(meta.aliquota_iva) / (1 + n(meta.aliquota_iva)) * n(meta.quota_iva_recuperabile ?? 1); } }));
        return { q, ivaVendite: lordi - netti, ivaAcquisti: ci, ivaNetta: Math.max(0, (lordi - netti) - ci) };
      });
      ce[y] = { anno: y, entrateLorde, ricaviNetti, costiLordi, ivaDetraibile, costiNetti, va, personale, ebitda, amm, ebit, interessi, interessiDettaglio: { mutui: n(pa.interessi_mutui), leasing: n(pa.interessi_leasing), competenze: intComp, nuoviPiani: intPiani, scenario: intExtra }, uai, imposte, utile, creditoRS, taxRate: uai > 0 ? imposte / uai : 0, trimestri, classificazione: Object.values(classificazione).sort((a, b) => b.lordo - a.lordo),
        margini: { va: va / ricaviNetti, ebitda: ebitda / ricaviNetti, ebit: ebit / ricaviNetti, netto: utile / ricaviNetti, copInteressi: interessi ? ebit / interessi : 0 } };
    });

    // ---------- piano di liquidità 2027-2030 (fogli annuali)
    const inizio = P.mese_inizio_modello || '2027-01-01';
    const modello = flussi.filter((f) => f.mese >= inizio && YEARS.includes(f.anno));
    // le operazioni dei mesi prima dell'avvio del modello (es. dicembre 2026) spostano la liquidità iniziale
    const preOps = occ.filter((o) => o.mese < inizio);
    let effettoPreModello = 0;
    Array.from(new Set(preOps.map((o) => o.mese))).forEach((mm) => {
      const f = byMonth[mm];
      effettoPreModello += f ? f.deltaOps : sum(preOps.filter((o) => o.mese === mm && o.op.natura !== 'rettifica'), (o) => o.segno * o.importo);
    });
    let liq = n(P.liquidita_iniziale) + effettoPreModello;
    const soglia = n(P.soglia_liquidita || 750000);
    modello.forEach((f) => {
      f.liqIniziale = liq; liq += f.cf; f.liqFinale = liq;
      f.pfn = f.debito + f.castelletti - f.liqFinale;
      const den = ce[f.anno]?.va || 0;
      f.leva = den ? f.pfn / den : 0;
      f.margine = f.liqFinale - soglia;
      f.stato = f.margine >= 0 ? 'Sopra soglia' : f.liqFinale >= 0 ? 'Sotto soglia' : 'Liquidità negativa';
    });

    // ---------- scorecard & rating per anno
    const W = { liq: n(P.peso_liquidita ?? .2), lev: n(P.peso_leverage ?? .25), del: n(P.peso_deleveraging ?? .15), cg: n(P.peso_cash_generation ?? .2), lin: n(P.peso_linee ?? .1), sta: n(P.peso_stabilita ?? .1) };
    const anni = {};
    YEARS.forEach((y) => {
      const fm = modello.filter((f) => f.anno === y);
      if (!fm.length) return;
      const last = fm[fm.length - 1], first = fm[0];
      const cfY = sum(fm, (f) => f.cf), servY = sum(fm, (f) => f.servizio);
      const fattori = [
        { k: 'liq', fattore: 'Liquidità', indicatore: 'Liquidità / linee a revoca', valore: last.liqFinale / n(P.riferimento_linee_revoca || 750000), fmt: 'x', soglia: '≥ 2,0x forte', score: (c) => (c >= 2 ? 1 : c >= 1.25 ? 2 : c >= 0.75 ? 3 : c >= 0.4 ? 4 : 5), meglio: 'alto' },
        { k: 'lev', fattore: 'Leverage', indicatore: 'PFN / EBITDA', valore: last.leva, fmt: 'x', soglia: '≤ 2,0x solido', score: (c) => (c <= 1 ? 1 : c <= 2 ? 2 : c <= 3 ? 3 : c <= 4 ? 4 : 5), meglio: 'basso' },
        { k: 'del', fattore: 'Deleveraging', indicatore: 'Riduzione debito M/L', valore: first.debito ? 1 - last.debito / first.debito : 0, fmt: '%', soglia: '≥ 20% forte', score: (c) => (c >= 0.2 ? 1 : c >= 0.1 ? 2 : c >= 0.05 ? 3 : c >= 0 ? 4 : 5), meglio: 'alto' },
        { k: 'cg', fattore: 'Cash generation', indicatore: 'CF netto / servizio debito', valore: servY ? cfY / servY : 0, fmt: 'x', soglia: '≥ 1,5x buono', score: (c) => (c >= 2 ? 1 : c >= 1.5 ? 2 : c >= 1.1 ? 3 : c >= 0.8 ? 4 : 5), meglio: 'alto' },
        { k: 'lin', fattore: 'Linee autoliquidanti', indicatore: 'Utilizzo castelletti', valore: last.castelletti / n(P.castelletto_accordato || 2350000), fmt: '%', soglia: '≤ 60% adeguato', score: (c) => (c <= 0.4 ? 1 : c <= 0.6 ? 2 : c <= 0.75 ? 3 : c <= 0.9 ? 4 : 5), meglio: 'basso' },
        { k: 'sta', fattore: 'Stabilità', indicatore: 'Mesi con CF netto positivo', valore: fm.filter((f) => f.cf > 0).length / 12, fmt: '%', soglia: '100% forte', score: (c) => (c >= 0.999 ? 1 : c >= 0.83 ? 2 : c >= 0.67 ? 3 : c >= 0.5 ? 4 : 5), meglio: 'alto' },
      ].map((f) => { const s = f.score(f.valore), w = W[f.k]; return Object.assign(f, { punteggio: s, peso: w, ponderato: s * w }); });
      const tot = sum(fattori, (f) => f.ponderato), pesi = sum(fattori, (f) => f.peso);
      const norm = pesi ? tot / pesi : 0;
      const entY = sum(fm, (f) => f.entrate), uscY = sum(fm, (f) => f.usciteTotali);
      const den = n(P.denominatore_stress || 2150000);
      const sens = [
        { scenario: 'Base', e: 0, u: 0, t: 0 }, { scenario: 'Incassi −6%', e: -0.06, u: 0, t: 0 }, { scenario: 'Uscite +6%', e: 0, u: 0.06, t: 0 },
        { scenario: 'Stress combinato', e: -0.06, u: 0.06, t: 0 }, { scenario: 'Tassi +1%', e: 0, u: 0, t: 0.01 },
      ].map((s) => { const dl = entY * s.e - uscY * s.u - avg(fm.map((f) => f.debito)) * s.t; return Object.assign(s, { liquidita: last.liqFinale + dl, leva: s.scenario === 'Base' ? last.leva : (last.pfn - dl) / den }); });
      anni[y] = {
        anno: y, mesi: fm, entrate: entY, usciteCore: sum(fm, (f) => f.usciteCore), altreUscite: sum(fm, (f) => f.altreUscite), usciteTotali: uscY, cf: cfY,
        liqFinale: last.liqFinale, debito: last.debito, castelletti: last.castelletti, pfn: last.pfn, leva: last.leva, servizio: servY,
        mesiPositivi: fm.filter((f) => f.cf > 0).length, fattori, score: tot, scoreNorm: norm, rating: rating(norm), sensitivity: sens,
        trimestri: [1, 2, 3, 4].map((q) => { const qm = fm.filter((f) => Math.ceil(f.mm / 3) === q), l = qm[qm.length - 1]; return { periodo: `${y} Q${q}`, entrate: sum(qm, (f) => f.entrate), usciteCore: sum(qm, (f) => f.usciteCore), altreUscite: sum(qm, (f) => f.altreUscite), usciteTotali: sum(qm, (f) => f.usciteTotali), cf: sum(qm, (f) => f.cf), liqFinale: l.liqFinale, debito: l.debito, castelletti: l.castelletti, pfn: l.pfn, leva: l.leva, servizio: sum(qm, (f) => f.servizio), margine: l.margine }; }),
      };
    });

    // ---------- fiscale
    const nRate = n(P.erario_numero_rate || 72);
    const debito2026 = sum(tables.erario_debito_2026 || [], (r) => n(r.importo));
    const pianoAvviso2026 = debito2026 ? amortSchedule(debito2026 * (1 + n(P.erario_sanzione_2026 ?? 0.03)), n(P.erario_tasso_2026 ?? 0.05), nRate, '2027-01-01') : [];
    const fiscale = {
      debito2026, voci2026: tables.erario_debito_2026 || [], pianoAvviso2026,
      anni: YEARS.filter((y) => ce[y]).map((y) => {
        const c = ce[y], fm = flussi.filter((f) => f.anno === y);
        const ivaAnnua = sum(c.trimestri, (t) => t.ivaNetta);
        const debito = ivaAnnua + c.imposte;
        const saldoCorrente = sum(fm, (f) => f.usc['ERARIO SALDO CORRENTE'] || 0);
        const residuo = Math.max(0, debito - saldoCorrente);
        const piano = amortSchedule(residuo, n(P.erario_tasso_nuovi_piani ?? 0.03), nRate, `${y}-09-01`);
        const pagati = sum(fm, (f) => (f.usc['ERARIO SALDO CORRENTE'] || 0) + (f.usc['ERARIO ROTTAMAZIONE'] || 0) + (f.usc['ERARIO RATEIZZAZIONE'] || 0) + (f.usc['ERARIO RATEIZZAZIONE 2026–2030 - QUOTA CAPITALE'] || 0));
        return { anno: y, ivaAnnua, imposte: c.imposte, trimestri: c.trimestri, debito, saldoCorrente, residuo, piano, rata: piano[0]?.rata || 0, pagati, copertura: debito ? pagati / debito : 0,
          pagamenti: { saldoCorrente, rottamazione: sum(fm, (f) => f.usc['ERARIO ROTTAMAZIONE'] || 0), rateizzazione: sum(fm, (f) => f.usc['ERARIO RATEIZZAZIONE'] || 0), nuoviPiani: sum(fm, (f) => f.usc['ERARIO RATEIZZAZIONE 2026–2030 - QUOTA CAPITALE'] || 0), f24: sum(fm, (f) => f.usc['ERARIO F24'] || 0) } };
      }),
    };

    // ---------- finanziamenti
    const fin = (tables.finanziamenti || []).map((f) => Object.assign({}, f, { importo: n(f.importo), tasso_annuo: n(f.tasso_annuo), debito_residuo: n(f.debito_residuo) }));
    const rate = {}; (tables.rate_finanziamenti || []).forEach((r) => { const k = ym(r.mese) + '-01'; (rate[r.id_finanziamento] = rate[r.id_finanziamento] || {})[k] = (rate[r.id_finanziamento]?.[k] || 0) + n(r.rata); });
    // interessi e quota capitale dal piano della banca (Excel dei finanziamenti), dove ci sono
    const haVal = (v) => v !== '' && v != null && isFinite(+v);
    const piano = {}; (tables.rate_finanziamenti || []).forEach((r) => { if (!haVal(r.quota_interessi) || !haVal(r.quota_capitale)) return; const k = ym(r.mese) + '-01'; const p = ((piano[r.id_finanziamento] = piano[r.id_finanziamento] || {})[k] = piano[r.id_finanziamento]?.[k] || { i: 0, q: 0 }); p.i += n(r.quota_interessi); p.q += n(r.quota_capitale); });
    const mesiRate = Array.from(new Set((tables.rate_finanziamenti || []).map((r) => ym(r.mese) + '-01'))).sort();
    const shockBce = n(P.shock_bce ?? 0.005), decBce = P.shock_bce_decorrenza || '2026-09-01';
    const finanziamenti = fin.map((f) => {
      const r = rate[f.id] || {}, pr = piano[f.id] || {}; let deb = f.debito_residuo, debBce = deb;
      const sched = []; const dataRes = ym(f.data_residuo || '2026-07-31') + '-01';
      const intAnno = {}, intBce = {};
      mesiRate.filter((m) => m > dataRes).forEach((m) => {
        const rata = r[m] || 0, reale = pr[m];
        const i = reale ? reale.i : Math.min(deb * f.tasso_annuo / 12, rata);
        const variabile = f.tipo_tasso === 'variabile' && m >= ym(decBce) + '-01';
        const iB = Math.min(debBce * (f.tasso_annuo + (variabile ? shockBce : 0)) / 12, rata + (variabile ? debBce * shockBce / 12 : 0));
        const q = reale ? reale.q : Math.max(0, rata - i); deb = Math.max(0, deb - q); debBce = Math.max(0, debBce - Math.max(0, rata - (iB - (variabile ? debBce * shockBce / 12 : 0))));
        const y = yearOf(m); intAnno[y] = (intAnno[y] || 0) + i; intBce[y] = (intBce[y] || 0) + (variabile ? iB - i : 0);
        sched.push({ mese: m, rata, interessi: i, quota: q, residuo: deb, reale: !!reale });
      });
      // Scenario Bond (metodo del file: residuo 31/7 − 88% rate ago–ott; beneficio = rata media nov-26/ott-27)
      const qc = n(P.quota_capitale_rate ?? 0.88);
      const capitale = Math.max(0, f.debito_residuo - qc * ['2026-08-01', '2026-09-01', '2026-10-01'].reduce((t, m) => t + (r[m] || 0), 0));
      const rate12 = Array.from({ length: 12 }, (_, i) => r[addMonths('2026-11-01', i)] || 0);
      const rataMedia = sum(rate12) / 12;
      const residue = mesiRate.filter((m) => m >= '2026-11-01' && (r[m] || 0) > 0);
      return Object.assign(f, { schedule: sched, interessiAnno: intAnno, extraBce: intBce, capitaleStimato: capitale, rataMedia, efficienza: capitale ? rataMedia / capitale * 100000 : 0,
        rateResidue: residue.length, rateLordeResidue: sum(residue, (m) => r[m]), ultimaRata: residue[residue.length - 1] || null, rate: r });
    });
    // bond: knapsack esatto (massimizza riduzione rata media con budget)
    const bondImporto = n(scenario.bond.importo ?? P.bond_importo ?? 1000000), bondTrat = n(scenario.bond.trattenuta ?? P.bond_liquidita_trattenuta ?? 200000);
    const budget = Math.max(0, bondImporto - bondTrat);
    const cand = finanziamenti.filter((f) => f.capitaleStimato > 0 && f.rataMedia > 0);
    let best = { val: 0, cap: 0, set: [] };
    const scale = 100; // lavora in centinaia di euro
    const W2 = Math.floor(budget / scale);
    if (cand.length <= 22) {
      // DP 0/1 knapsack su capitale arrotondato per eccesso
      const dp = new Float64Array(W2 + 1), keep = cand.map(() => new Uint8Array(W2 + 1));
      cand.forEach((f, i) => { const w = Math.ceil(f.capitaleStimato / scale); for (let c = W2; c >= w; c--) { const v = dp[c - w] + f.rataMedia; if (v > dp[c]) { dp[c] = v; keep[i][c] = 1; } } });
      let c = W2; const set = [];
      for (let i = cand.length - 1; i >= 0; i--) if (keep[i][c]) { set.push(cand[i].id); c -= Math.ceil(cand[i].capitaleStimato / scale); }
      best = { val: dp[W2], set };
    }
    const scelti = new Set(best.set);
    const rataMediaPrima = avg(mesiRate.filter((m) => m >= '2026-11-01').slice(0, 12).map((m) => sum(finanziamenti, (f) => f.rate[m] || 0)));
    const bond = { importo: bondImporto, trattenuta: bondTrat, budget, scelti: finanziamenti.filter((f) => scelti.has(f.id)).sort((a, b) => b.efficienza - a.efficienza),
      capitaleUtilizzato: sum(finanziamenti.filter((f) => scelti.has(f.id)), (f) => f.capitaleStimato), riduzione: best.val, rataMediaPrima };
    bond.residuo = budget - bond.capitaleUtilizzato; bond.rataMediaDopo = rataMediaPrima - bond.riduzione;
    const rateMensili = mesiRate.map((m) => ({ mese: m, totale: sum(finanziamenti, (f) => f.rate[m] || 0), perBanca: finanziamenti.reduce((o, f) => { if (f.rate[m]) o[f.banca] = (o[f.banca] || 0) + f.rate[m]; return o; }, {}) }));

    // ---------- fidi
    const fidi = (tables.fidi || []).map((r) => Object.assign({}, r, { accordato: n(r.accordato), utilizzato: n(r.utilizzato), importo_garanzia: n(r.importo_garanzia) }));
    const fidiTot = {}; fidi.forEach((r) => { const t = (fidiTot[r.categoria] = fidiTot[r.categoria] || { accordato: 0, utilizzato: 0 }); t.accordato += r.accordato; t.utilizzato += r.utilizzato; });

    // ---------- strategia di riduzione del debito
    let cumLiq = 0, cumRimb = 0;
    const strategia = (tables.strategia_piano || []).map((r) => {
      const o = Object.assign({}, r); for (const k of ['liquidita_esercizio', 'cuscinetto_minimo', 'rimborso_tributario', 'rimborso_bancario', 'rateizzazioni_incluse', 'rate_ml_ordinarie']) o[k] = n(r[k]);
      const ov = (scenario.strategia || {})[r.anno] || {}; Object.assign(o, ov);
      cumLiq += o.liquidita_esercizio; cumRimb += o.rimborso_tributario + o.rimborso_bancario;
      o.liquiditaBaseline = cumLiq; o.liquiditaPost = cumLiq - cumRimb; o.margine = o.liquiditaPost - o.cuscinetto_minimo; o.rimborsiCumulati = cumRimb;
      o.voci = (tables.strategia_voci || []).filter((v) => +v.anno === +o.anno).map((v) => ({ voce: v.voce, importo: n(v.importo), natura: v.natura }));
      return o;
    });

    // ---------- tesoreria giornaliera
    const tg = tables.tesoreria_giornaliera || [];
    const giorni = {};
    tg.forEach((r) => { const g = (giorni[r.data] = giorni[r.data] || { data: r.data, entrate: 0, uscite: 0, saldo: null, castelletti: {}, utilizzo: 0, voci: [] });
      const v = n(r.importo);
      if (r.sezione === 'Entrate') { g.entrate += v; g.voci.push(r); } else if (r.sezione === 'Uscite') { g.uscite += v; g.voci.push(r); }
      else if (r.sezione === 'Saldo') g.saldo = v; else if (r.sezione === 'Utilizzo castelletto') g.utilizzo += v;
      else if (r.sezione === 'Castelletto' && !/disponibile/i.test(r.voce)) g.castelletti[r.voce.replace(/^Castelletto\s*/i, '')] = v; });
    const tesoreria = Object.values(giorni).sort((a, b) => (a.data < b.data ? -1 : 1));

    // ---------- story
    const ys = YEARS.filter((y) => anni[y]);
    const a0 = anni[ys[0]], aN = anni[ys[ys.length - 1]];
    const cfCum = sum(ys, (y) => anni[y].cf);

    return {
      P, PA, voci, vociUscita, vociEntrata, mesi, flussi, modello, operazioni: { occorrenze: occ, effettoPreModello }, anni, years: ys, ce, fiscale, finanziamenti, bond, rateMensili, fidi, fidiTot, strategia, tesoreria,
      fornitori: (tables.fornitori || []).map((r) => Object.assign({}, r, { saldo: n(r.saldo), saldo_rettificato: n(r.saldo_rettificato), saldo_prospettico: n(r.saldo_prospettico), pagamenti_da_effettuare: n(r.pagamenti_da_effettuare), note_credito_da_ricevere: n(r.note_credito_da_ricevere), fatture_in_arrivo: n(r.fatture_in_arrivo), pagamenti_non_registrati: n(r.pagamenti_non_registrati) })),
      immobili: (tables.immobili || []).map((r) => Object.assign({}, r, { mq: n(r.mq), valore_commerciale: n(r.valore_commerciale) })),
      sintesi: a0 && aN ? { liqFinale: aN.liqFinale, cfCumulato: cfCum, pfn: aN.pfn, leva: aN.leva, rating: aN.rating, annoFinale: aN.anno, annoIniziale: a0.anno, mesiSottoSoglia: modello.filter((f) => f.margine < 0).length, primoMeseSopraSoglia: (modello.find((f) => f.margine >= 0) || {}).mese } : null,
      scenario,
    };
  }

  // ---------------------------------------------------------------- griglia di tesoreria giornaliera
  // Righe sul modello di dicembre 2026 (foglio Pianificazione AFC Evolution), previsione per giorno e riga,
  // celle modificate dall'utente che sostituiscono la previsione. Ricalcola saldo di cassa e castelletti.
  const isoD = (d) => d.toISOString().slice(0, 10);
  const dUTC = (iso) => new Date(iso + 'T00:00:00Z');
  function pasqua(y) { // algoritmo di Gauss (calendario gregoriano)
    const a = y % 19, b = Math.floor(y / 100), c = y % 100, d = Math.floor(b / 4), e = b % 4, f = Math.floor((b + 8) / 25), g = Math.floor((b - f + 1) / 3);
    const h = (19 * a + b - d - g + 15) % 30, i = Math.floor(c / 4), k = c % 4, l = (32 + 2 * e + 2 * i - h - k) % 7, m = Math.floor((a + 11 * h + 22 * l) / 451);
    const mese = Math.floor((h + l - 7 * m + 114) / 31), giorno = ((h + l - 7 * m + 114) % 31) + 1;
    return new Date(Date.UTC(y, mese - 1, giorno));
  }
  const festivi = {};
  function festivo(iso) {
    const y = +iso.slice(0, 4);
    if (!festivi[y]) { const pm = pasqua(y); pm.setUTCDate(pm.getUTCDate() + 1); festivi[y] = new Set(['01-01', '01-06', '04-25', '05-01', '06-02', '08-15', '11-01', '12-08', '12-25', '12-26'].map((x) => y + '-' + x).concat([isoD(pm)])); }
    return festivi[y].has(iso);
  }
  function lavorativo(iso) { const w = dUTC(iso).getUTCDay(); return w !== 0 && w !== 6 && !festivo(iso); }
  function aggiungiGiorni(iso, n) { const d = dUTC(iso); d.setUTCDate(d.getUTCDate() + n); return isoD(d); }
  function aggiungiMesi(iso, n) { const d = dUTC(iso), g = d.getUTCDate(); d.setUTCDate(1); d.setUTCMonth(d.getUTCMonth() + n); const ult = new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth() + 1, 0)).getUTCDate(); d.setUTCDate(Math.min(g, ult)); return isoD(d); }
  function lavorativiTra(da, a) { const out = []; for (let d = da; d <= a; d = aggiungiGiorni(d, 1)) if (lavorativo(d)) out.push(d); return out; }
  const SEZ_FLUSSO = { uscite_core: 1, uscite_altre: 1, entrate: 1, scarichi: 1, utilizzo: 1 };

  /**
   * @param tables  tabelle del cruscotto (tesoreria_righe, tesoreria_previsione)
   * @param celle   { 'AAAA-MM-GG|codice': valore } celle modificate (sostituiscono la previsione)
   * @param opt     { oggi, mesi (default 3), meseModello (default '2026-12') }
   */
  function tesoreriaGriglia(tables, celle, opt) {
    opt = opt || {}; celle = celle || {};
    const righe = (tables.tesoreria_righe || []).map((r, i) => ({ codice: String(r.codice).trim(), etichetta: r.etichetta, sezione: r.sezione, banca: r.banca || '', anticipo: r.anticipo === 'si', ordine: r.ordine === '' || r.ordine == null ? i + 1 : n(r.ordine) }))
      .filter((r) => r.codice).sort((a, b) => a.ordine - b.ordine);
    if (!righe.length) return null;
    const prev = {};
    (tables.tesoreria_previsione || []).forEach((r) => { if (!r.data) return; (prev[r.data] = prev[r.data] || {})[String(r.codice).trim()] = (prev[r.data][String(r.codice).trim()] || 0) + n(r.importo); });
    const giorniPrev = Object.keys(prev).sort();
    const oggi = opt.oggi || isoD(new Date()), mesi = opt.mesi || 3, fine = aggiungiMesi(oggi, mesi);
    const ultimoPrev = giorniPrev[giorniPrev.length - 1] || aggiungiGiorni(oggi, -1);
    const extra = ultimoPrev < fine ? lavorativiTra(aggiungiGiorni(ultimoPrev, 1), fine) : [];
    const giorni = giorniPrev.concat(extra);
    // modello: k-esimo giorno lavorativo del mese → k-esimo giorno previsto del mese modello
    const meseModello = opt.meseModello || '2026-12';
    const modello = giorniPrev.filter((d) => d.startsWith(meseModello));
    const modelloDi = (d) => { if (!modello.length) return null; const k = lavorativiTra(d.slice(0, 8) + '01', d).length; return modello[Math.max(0, Math.min(k, modello.length) - 1)]; };
    const banche = Array.from(new Set(righe.filter((r) => r.banca && r.banca !== 'CASSA' && r.banca !== 'ATTESA').map((r) => r.banca)));
    const primo = giorni[0] || oggi, apertura = prev[giorniPrev[0]] || {};
    const giorniOut = giorni.map((d) => ({ data: d, stimato: !prev[d], modello: prev[d] ? null : modelloDi(d), modificabile: d >= oggi && d <= fine, passato: d < oggi }));
    const valori = {}; // data → codice → { base, eff, mod }
    giorniOut.forEach((g) => {
      const src = prev[g.data] || (g.modello ? prev[g.modello] : {}) || {}, v = (valori[g.data] = {});
      righe.forEach((r) => {
        let base = prev[g.data] ? (prev[g.data][r.codice] || 0) : (SEZ_FLUSSO[r.sezione] ? (src[r.codice] || 0) : 0);
        const k = g.data + '|' + r.codice, mod = Object.prototype.hasOwnProperty.call(celle, k) && celle[k] != null;
        v[r.codice] = { base, eff: mod ? n(celle[k]) : base, mod };
      });
    });
    const calcola = (quale) => {
      let cassa = n(apertura.apertura_cassa), att = n(apertura.apertura_attesa);
      const cast = {}; banche.forEach((b) => (cast[b] = n(apertura['apertura_' + b.toLowerCase().replace(/[^a-z0-9]+/g, '_')])));
      return giorniOut.map((g) => {
        const v = valori[g.data], t = { core: 0, altre: 0, entrate: 0, anticipi: 0, utilizzo: {}, scarichi: {}, rett: {} };
        righe.forEach((r) => {
          const x = v[r.codice][quale];
          if (r.sezione === 'uscite_core') t.core += x; else if (r.sezione === 'uscite_altre') t.altre += x;
          else if (r.sezione === 'entrate') { t.entrate += x; if (r.anticipo) t.anticipi += x; }
          else if (r.sezione === 'scarichi') t.scarichi[r.banca] = (t.scarichi[r.banca] || 0) + x;
          else if (r.sezione === 'utilizzo') t.utilizzo[r.banca] = (t.utilizzo[r.banca] || 0) + x;
          else if (r.sezione === 'rettifica') t.rett[r.banca] = (t.rett[r.banca] || 0) + x;
        });
        const uscite = t.core + t.altre;
        cassa += t.entrate - uscite + (t.rett.CASSA || 0);
        let utBanche = 0; const castB = {};
        banche.forEach((b) => { const u = t.utilizzo[b] || 0; utBanche += u; cast[b] += (t.scarichi[b] || 0) - u + (t.rett[b] || 0); castB[b] = cast[b]; });
        const nonAttribuito = t.anticipi - utBanche;
        att += (t.scarichi.ATTESA || 0) - nonAttribuito + (t.rett.ATTESA || 0);
        return { core: t.core, altre: t.altre, uscite, entrate: t.entrate, netto: t.entrate - uscite, cassa, utilizzo: t.anticipi, nonAttribuito, castelletti: castB, attesa: att, castellettoTotale: sum(banche, (b) => castB[b]) + att };
      });
    };
    const base = calcola('base'), eff = calcola('eff');
    giorniOut.forEach((g, i) => { g.base = base[i]; g.eff = eff[i]; });
    return { righe, banche, giorni: giorniOut, valori, oggi, fine, primo, ultimoPrevisto: giorniPrev[giorniPrev.length - 1] || null, meseModello, modificate: Object.keys(celle).filter((k) => celle[k] != null).length };
  }

  /** Valori di riferimento letti dal file Excel (per la quadratura). */
  const EXCEL_REF = {
    anni: {
      2027: { entrate: 13329739.89, usciteTotali: 12224529.81, cf: 1105210.08, liqFinale: 1105210.08, debito: 2592689.74, pfn: 1487479.65, leva: 0.43, rating: 'A', va: 3290434.66, ebitda: 2203573.26, utile: 924937.28, imposte: 378904.8 },
      2028: { entrate: 14358316.45, usciteTotali: 12536797.46, cf: 1821518.99, liqFinale: 2926729.07, debito: 1911840.56, pfn: -1014888.51, leva: -0.25, rating: 'AA', va: 3968658.07, ebitda: 2892610.91, utile: 1456329.93, imposte: 592907.35 },
      2029: { entrate: 15484387.68, usciteTotali: 12939327.29, cf: 2545060.38, liqFinale: 5471789.45, debito: 1373314.11, pfn: -4098475.34, leva: -0.87, rating: 'AAA', va: 4699273.83, ebitda: 3611865.96, utile: 2034317.81, imposte: 786271.22 },
      2030: { entrate: 16680112.13, usciteTotali: 13058135.3, cf: 3621976.82, liqFinale: 9093766.27, debito: 995175.71, pfn: -8098590.56, leva: -1.47, rating: 'AAA', va: 5556139.68, ebitda: 4456774.56, utile: 2718371.16, imposte: 981994.26 },
    },
    bond: { capitaleUtilizzato: 798240.62, riduzione: 34976.08, rataMediaPrima: 92581.87 },
  };

  root.IFMEngine = { compute, expandOps, tesoreriaGriglia, giorniLavorativi: { lavorativo, festivo, aggiungiMesi, aggiungiGiorni }, defaultScenario, ruleValue, amortSchedule, pmt, rating, YEARS, MESI_IT, EXCEL_REF, util: { ym, yearOf, monthOf, monthsBetween, addMonths, sum, avg, n } };
})(typeof window !== 'undefined' ? window : globalThis);
