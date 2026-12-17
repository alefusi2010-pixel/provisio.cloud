namespace Previsio.Core.Prospetto;

/// <summary>Un indice dell'analisi di rating. esito: buono, attenzione, critico, n.d.; formato: x (volte), % (frazione), n (numero).</summary>
public sealed record IndiceRating(string gruppo, string nome, decimal? valore, string formato, string soglia, string esito, string spiegazione);

/// <summary>Esito di un modello (Altman, griglia, Codice della crisi): giudizio sintetico e classe equivalente.</summary>
public sealed record ModelloRating(string nome, string giudizio, string classe, string pd, string esito);

public sealed record AnalisiRatingRisultato(int anno, string settore, IReadOnlyList<ModelloRating> modelli, IReadOnlyList<IndiceRating> indici,
    IReadOnlyList<string> ipotesi, IReadOnlyList<string> avvertenze, IReadOnlyList<DimensioneCE>? dimensioni = null);

/// <summary>Macro dimensione del conto economico (valore aggiunto, EBITDA, EBIT, utile ante e post imposte) con la sua incidenza sui ricavi.</summary>
public sealed record DimensioneCE(string nome, decimal valore, decimal? suRicavi, string spiegazione);

/// <summary>Richiesta dalla pagina: valori del bilancio di partenza (anche non salvati) e settore per le soglie del Codice della crisi.</summary>
public sealed record RichiestaRating(Dictionary<string, decimal?>? valori, string? settore);

/// <summary>Dati fuori dal bilancio che servono alle stime: quota capitale dei mutui rimborsata nell'anno e nell'anno dopo (piano di IFM),
/// interessi c/c e SBF della base (solo se il bilancio non ha oneri finanziari), scoperto di c/c.</summary>
public sealed record DatiRating(decimal? quotaCapitaleAnno, decimal? quotaCapitaleAnnoDopo, decimal interessiBreve, decimal fidoCC);

/// <summary>
/// Analisi di rating sul bilancio di partenza (macrocategorie, costi positivi): Altman Z'' e Z', griglia bancaria, indicatori del
/// Codice della crisi (CNDCEC, ottobre 2019) e principali indici di bilancio. Sono stime sui dati inseriti, mai rating ufficiali.
/// </summary>
public static class AnalisiRating
{
    /// <summary>Soglie CNDCEC per settore: oneri finanziari/ricavi, PN/debiti, attivo a breve/passivo a breve, cash flow/attivo, debiti tributari e previdenziali/attivo.</summary>
    public static readonly IReadOnlyDictionary<string, (string nome, decimal of, decimal pn, decimal liq, decimal cf, decimal trib)> Settori =
        new Dictionary<string, (string, decimal, decimal, decimal, decimal, decimal)>
        {
            ["agricoltura"] = ("Agricoltura, silvicoltura e pesca", 2.8m, 9.4m, 92.1m, 0.3m, 5.6m),
            ["manifattura"] = ("Estrazione, manifattura, produzione di energia", 3.0m, 7.6m, 93.7m, 0.5m, 4.9m),
            ["utility"] = ("Acqua, rifiuti, trasmissione di energia e gas", 2.6m, 6.7m, 84.2m, 1.9m, 6.5m),
            ["edifici"] = ("Costruzione di edifici", 3.8m, 4.9m, 108.0m, 0.4m, 3.8m),
            ["ingegneria"] = ("Ingegneria civile e lavori specializzati", 2.8m, 5.3m, 101.1m, 1.4m, 5.3m),
            ["ingrosso"] = ("Commercio all'ingrosso", 2.1m, 6.3m, 101.4m, 0.6m, 2.9m),
            ["dettaglio"] = ("Commercio al dettaglio, bar e ristoranti", 1.5m, 4.2m, 89.8m, 1.0m, 7.8m),
            ["trasporti"] = ("Trasporti, alloggio", 1.5m, 4.1m, 86.0m, 1.4m, 10.2m),
            ["servizi_imprese"] = ("Servizi alle imprese (informazione e comunicazione, professionali, noleggio e supporto)", 1.8m, 5.2m, 95.4m, 1.7m, 11.9m),
            ["servizi_persone"] = ("Servizi alle persone", 2.7m, 2.3m, 69.8m, 0.5m, 14.6m),
        };
    public const string SettorePredefinito = "servizi_imprese";

    public static AnalisiRatingRisultato Calcola(int anno, IReadOnlyDictionary<string, decimal?> valoriInseriti, string? settore, DatiRating dati)
    {
        var val = BilancioPartenza.Completa(valoriInseriti);
        decimal V(string c) => val.GetValueOrDefault(c) ?? 0m;
        var set = settore is not null && Settori.ContainsKey(settore) ? settore : SettorePredefinito;
        var s = Settori[set];

        // conto economico
        var ricavi = V("CE.A.1") + V(BilancioPartenza.DifferenzialeFde);   // fatturato + differenziale delle fatture da emettere
        var valoreProd = ricavi + V("CE.A.5") + V(BilancioPartenza.DifferenzialeRatei);
        var valoreAggiunto = valoreProd - V("CE.B.6") - V("CE.B.7") - V("CE.B.8") - V("CE.B.14") - V(BilancioPartenza.DifferenzialeRateiPassivi) - V(BilancioPartenza.PerditeCrediti);
        var ebitda = valoreAggiunto - V("CE.B.9");
        var ammortamenti = V("CE.B.10");
        var ebit = ebitda - ammortamenti;
        var oneri = V("CE.C.17");
        var rai = ebit + V("CE.C.16") - oneri + V("CE.D");
        var imposte = V(BilancioPartenza.Imposte);
        var utile = rai - imposte;

        // stato patrimoniale
        // crediti tributari fruibili a breve (compresi nei crediti): si compensano con i debiti tributari a breve fino al loro importo, il resto resta nei crediti
        var credTribTot = Math.Abs(V(BilancioPartenza.CreditiTributari));
        var credTrib = BilancioPartenza.Compensati(val);   // parte compensata, negativa: si toglie da attivo e debiti
        var attivo = BilancioPartenza.Macro.Where(m => m.prospetto == "SPA").Sum(m => V(m.codice)) + credTrib;
        var riserve = V("SPP.A.I") - V(BilancioPartenza.RettificheOic);   // le rettifiche OIC riducono direttamente il patrimonio netto
        var dividendo = BusinessPlan.Dividendo(utile);   // il 10% dell'utile va a dividendo: debito verso soci, il patrimonio netto trattiene il 90%
        var pn = riserve + utile - dividendo;
        var debitiFin = V("SPP.D.4") + BilancioPartenza.DebitiFinanziariDivisi.Sum(V);
        var tributari = V(BilancioPartenza.TributariBreve) + V(BilancioPartenza.TributariLungo);
        var debitiTot = V("SPP.B") + V("SPP.C") + debitiFin + V("SPP.D.7") + V(BilancioPartenza.FattureDaRicevere) + tributari + credTrib + V("SPP.D.12") + V("SPP.E") + dividendo;
        var liquidita = V("SPA.C.IV") + V("SPA.C.III");
        var pfn = debitiFin - liquidita;
        var attBreve = V("SPA.C.I") + V("SPA.C.II") + credTrib + V(BilancioPartenza.FattureDaEmettere) + V("SPA.C.III") + V("SPA.C.IV") + V("SPA.D");
        // debiti finanziari a breve: quelli inseriti (banche a breve + quota a breve dei mutui), altrimenti stima da IFM e scoperto
        var finDivisi = val.GetValueOrDefault(BilancioPartenza.BancheBreve) is not null || val.GetValueOrDefault(BilancioPartenza.QuotaMutuiBreve) is not null;
        var finBreve = finDivisi ? V(BilancioPartenza.BancheBreve) + V(BilancioPartenza.QuotaMutuiBreve)
            : Math.Min((dati.quotaCapitaleAnnoDopo ?? 0m) + dati.fidoCC, debitiFin);
        var passBreve = V("SPP.D.7") + V(BilancioPartenza.FattureDaRicevere) + V(BilancioPartenza.TributariBreve) + credTrib + V("SPP.D.12") + V("SPP.E") + finBreve + dividendo;
        var ccn = attBreve - passBreve;
        // composizione di attivo e passivo a breve, riga per riga, per poter controllare l'indice di liquidità
        string Parti(params (string nome, decimal v)[] p) => string.Join(" + ", p.Where(x => x.v != 0).Select(x => $"{x.nome} {x.v.ToString("N0", It)}"));
        var dettAtt = Parti(("rimanenze", V("SPA.C.I")), (credTribTot > 0 ? "crediti (compresi i tributari)" : "crediti", V("SPA.C.II")), ("crediti tributari compensati con i debiti tributari a breve", credTrib), ("fatture da emettere", V(BilancioPartenza.FattureDaEmettere)),
            ("attività finanziarie", V("SPA.C.III")), ("liquidità", V("SPA.C.IV")), ("ratei e risconti attivi", V("SPA.D")));
        var dettPas = Parti(("fornitori", V("SPP.D.7")), ("fatture da ricevere", V(BilancioPartenza.FattureDaRicevere)), ("tributari a breve", V(BilancioPartenza.TributariBreve)),
            ("crediti tributari compensati", credTrib), ("altri debiti", V("SPP.D.12")), ("ratei e risconti passivi", V("SPP.E")),
            ("debiti bancari a breve", finDivisi ? V(BilancioPartenza.BancheBreve) : 0m), ("quota a breve dei mutui", finDivisi ? V(BilancioPartenza.QuotaMutuiBreve) : 0m),
            ("debiti finanziari a breve stimati (quota capitale IFM dell'anno dopo + scoperto di c/c)", finDivisi ? 0m : finBreve),
            ("dividendi da pagare (10% dell'utile)", dividendo));
        var cashFlow = utile + ammortamenti;
        // DSCR = (EBITDA − imposte) / servizio del debito dell'anno = quota capitale rimborsata + oneri finanziari del bilancio.
        // Quota capitale: piano di IFM per l'anno; altrimenti la quota a breve dei mutui inserita (quella dell'anno dopo, come stima); altrimenti IFM dell'anno dopo.
        // Senza quota capitale il DSCR non si calcola: con i soli interessi verrebbe gonfiato.
        var quotaMutuiInserita = val.GetValueOrDefault(BilancioPartenza.QuotaMutuiBreve);
        var (quotaCapitale, fonteQuota) = dati.quotaCapitaleAnno is { } qa && qa > 0 ? (qa, $"quota capitale dei mutui {anno} dal piano di IFM")
            : quotaMutuiInserita is { } qb && qb > 0 ? (qb, "quota a breve dei mutui inserita nel bilancio (rimborsi dell'anno dopo, usati come stima)")
            : dati.quotaCapitaleAnnoDopo is { } qd && qd > 0 ? (qd, $"quota capitale dei mutui {anno + 1} dal piano di IFM (stima: manca il {anno})")
            : (0m, (string?)null);
        var interessiServizio = oneri > 0 ? oneri : dati.interessiBreve;
        var servizio = quotaCapitale + interessiServizio;
        decimal? dscr = quotaCapitale > 0 && servizio > 0 ? (ebitda - imposte) / servizio : null;
        decimal? Div(decimal a, decimal b) => b == 0 ? null : a / b;

        var indici = new List<IndiceRating>();
        var modelli = new List<ModelloRating>();
        var ipotesi = new List<string>();
        var avvertenze = new List<string>();
        // «Debiti bancari a breve» uguale (o superiore) a quota a breve + mutui a medio/lungo: quasi sempre è il totale dei debiti verso banche, mutui compresi
        var fbb = V(BilancioPartenza.BancheBreve); var mutuiTot = V(BilancioPartenza.QuotaMutuiBreve) + V(BilancioPartenza.MutuiLungo);
        var fml = V(BilancioPartenza.MutuiLungo);
        if (fml > 0 && Math.Abs(fbb - fml) < 1m)
            avvertenze.Add($"«Debiti bancari a breve» ha lo stesso importo di «Mutui e finanziamenti a medio/lungo» ({fml.ToString("N0", It)} €): se è la quota oltre 12 mesi dei mutui, va solo nella riga del medio/lungo, altrimenti entra nel passivo a breve e abbassa l'indice di liquidità.");
        else if (fml > 0 && fbb >= mutuiTot - 1m)
            avvertenze.Add($"«Debiti bancari a breve» ({fbb.ToString("N0", It)} €) è pari o superiore a quota a breve + mutui a medio/lungo ({mutuiTot.ToString("N0", It)} €): sembra il totale dei debiti verso banche, mutui compresi. Lì vanno solo scoperti di c/c, anticipi SBF e finanziamenti entro 12 mesi; così i mutui sono contati due volte e il passivo a breve è gonfiato.");
        if (ricavi == 0) avvertenze.Add($"Il bilancio {anno} non ha ricavi: inserisci le macrocategorie del conto economico per avere indici significativi.");
        if (attivo == 0) avvertenze.Add($"Lo stato patrimoniale {anno} è vuoto: gli indici patrimoniali non sono calcolabili.");

        // ---- Altman Z'' (non manifatturiere, mercati emergenti) ----
        var m = BusinessPlan.Merito(anno.ToString(), attivo, ccn, riserve, ebit, pn, debitiTot, ebitda, pfn, oneri, dscr);
        var esZ = m.altmanZ is null ? "n.d." : m.altmanZ > 2.6m ? "buono" : m.altmanZ >= 1.1m ? "attenzione" : "critico";
        modelli.Add(new("Altman Z''-score (imprese non manifatturiere)", m.altmanZ is null ? "non calcolabile" : $"{F(m.altmanZ)}: {m.zonaAltman}", m.classeAltman,
            BusinessPlan.PdClasse.GetValueOrDefault(m.classeAltman, "n.d."), esZ));
        indici.Add(new("Altman Z''", "Z''-score", m.altmanZ, "n", "sopra 2,6 sicurezza · 1,1–2,6 zona grigia · sotto 1,1 rischio", esZ,
            "6,56 × CCN/attivo + 3,26 × riserve/attivo + 6,72 × EBIT/attivo + 1,05 × patrimonio netto/debiti."));

        // ---- Altman Z' (aziende private non quotate) ----
        decimal? z1 = attivo <= 0 || debitiTot <= 0 ? null
            : 0.717m * ccn / attivo + 0.847m * riserve / attivo + 3.107m * ebit / attivo + 0.420m * pn / debitiTot + 0.998m * ricavi / attivo;
        var esZ1 = z1 is null ? "n.d." : z1 > 2.9m ? "buono" : z1 >= 1.23m ? "attenzione" : "critico";
        modelli.Add(new("Altman Z'-score (aziende private)", z1 is null ? "non calcolabile" : $"{F(z1)}: {(esZ1 == "buono" ? "sicurezza" : esZ1 == "attenzione" ? "zona grigia" : "rischio")}",
            "—", "—", esZ1));
        indici.Add(new("Altman Z'", "Z'-score", z1, "n", "sopra 2,9 sicurezza · 1,23–2,9 zona grigia · sotto 1,23 rischio", esZ1,
            "0,717 × CCN/attivo + 0,847 × riserve/attivo + 3,107 × EBIT/attivo + 0,420 × patrimonio netto/debiti + 0,998 × ricavi/attivo."));

        // ---- Griglia bancaria (1 ottimo – 5 debole) ----
        string EsP(int p) => p <= 2 ? "buono" : p == 3 ? "attenzione" : "critico";
        var pPfnE = ebitda <= 0 ? (pfn <= 0 ? 3 : 5) : pfn <= 0 ? 1 : BusinessPlan.Punti(pfn / ebitda, 1m, 2m, 3m, 4m);
        var pPfnPn = pn <= 0 ? 5 : pfn <= 0 ? 1 : BusinessPlan.Punti(pfn / pn, 0.5m, 1m, 1.5m, 2.5m);
        var pIcr = m.icr is null ? (ebitda > 0 ? 1 : 5) : 6 - BusinessPlan.Punti(m.icr.Value, 2m, 4m, 8m, 12m);
        indici.Add(new("Griglia bancaria", "PFN / EBITDA", Div(pfn, ebitda), "x", "punti 1–5: sotto 1 · 2 · 3 · 4 · oltre", EsP(pPfnE), $"Anni di margine operativo per ripagare il debito netto. Punteggio {pPfnE}."));
        indici.Add(new("Griglia bancaria", "PFN / patrimonio netto", Div(pfn, pn), "x", "punti 1–5: sotto 0,5 · 1 · 1,5 · 2,5 · oltre", EsP(pPfnPn), $"Debito netto rispetto ai mezzi propri. Punteggio {pPfnPn}."));
        indici.Add(new("Griglia bancaria", "EBITDA / oneri finanziari", m.icr, "x", "punti 1–5: oltre 12 · 8 · 4 · 2 · sotto", EsP(pIcr), $"Copertura degli interessi con il margine operativo. Punteggio {pIcr}."));
        if (dscr is { } d0)
        {
            var pD = 6 - BusinessPlan.Punti(d0, 1m, 1.2m, 1.5m, 2m);
            indici.Add(new("Griglia bancaria", "DSCR (stima annua)", dscr, "x", "punti 1–5: oltre 2 · 1,5 · 1,2 · 1 · sotto", EsP(pD), $"(EBITDA − imposte) / (quota capitale dei mutui + oneri finanziari). Punteggio {pD}."));
        }
        var esG = m.griglia is null ? "n.d." : m.griglia <= 2.5m ? "buono" : m.griglia <= 3.5m ? "attenzione" : "critico";
        modelli.Add(new("Griglia bancaria (media dei punteggi, 1 ottimo – 5 debole)", m.griglia is null ? "non calcolabile" : F(m.griglia), m.classeGriglia, m.pd, esG));

        // ---- Codice della crisi (CNDCEC 2019): PN negativo, DSCR, poi i cinque indici di settore ----
        var debitiCrisi = debitiTot - V("SPP.B") - V("SPP.C");   // CNDCEC: debiti totali = tutti i debiti più ratei e risconti passivi, senza fondi e TFR
        var ofR = Div(oneri, ricavi); var pnD = Div(pn, debitiCrisi); var liqR = Div(attBreve, passBreve); var cfA = Div(cashFlow, attivo);
        var tribDivisi = BilancioPartenza.TributariDivisi.Any(c => val.GetValueOrDefault(c) is not null);
        var tribA = Div(tribDivisi ? tributari + V("SPP.D.12") : V("SPP.D.12"), attivo);
        bool? Sup(decimal? x, decimal soglia, bool alto) => x is null ? null : alto ? x * 100 >= soglia : x * 100 <= soglia;
        var sOf = Sup(ofR, s.of, true); var sPn = Sup(pnD, s.pn, false); var sLiq = Sup(liqR, s.liq, false); var sCf = Sup(cfA, s.cf, false); var sTrib = Sup(tribA, s.trib, true);
        string EsS(bool? x) => x is null ? "n.d." : x.Value ? "critico" : "buono";
        indici.Add(new("Codice della crisi", "Patrimonio netto", pn, "€", "allerta se negativo", pn < 0 ? "critico" : "buono", "Primo indicatore: con patrimonio netto negativo la crisi è presunta."));
        indici.Add(new("Codice della crisi", "DSCR (stima annua)", dscr, "x", "allerta sotto 1", dscr is null ? "n.d." : dscr < 1 ? "critico" : "buono",
            "Il CNDCEC lo chiede a 6 mesi su flussi previsionali: qui è una stima annua sul bilancio."));
        indici.Add(new("Codice della crisi", "Oneri finanziari / ricavi", ofR, "%", $"allerta da {P(s.of)}", EsS(sOf), "Sostenibilità degli oneri finanziari."));
        indici.Add(new("Codice della crisi", "Patrimonio netto / debiti totali", pnD, "%", $"allerta fino a {P(s.pn)}", EsS(sPn), "Adeguatezza patrimoniale: debiti senza fondi rischi e TFR, come chiede il CNDCEC."));
        indici.Add(new("Codice della crisi", "Attivo a breve / passivo a breve", liqR, "%", $"allerta fino a {P(s.liq)}", EsS(sLiq), "Liquidità a breve termine: composizione nell'indice di liquidità corrente, più sotto."));
        indici.Add(new("Codice della crisi", "Cash flow / attivo", cfA, "%", $"allerta fino a {P(s.cf)}", EsS(sCf), "Ritorno liquido dell'attivo (utile + ammortamenti)."));
        indici.Add(new("Codice della crisi", "Debiti tributari e previdenziali / attivo", tribA, "%", $"allerta da {P(s.trib)}", EsS(sTrib),
            tribDivisi ? "Debiti tributari (a breve e oltre) più gli altri debiti, che comprendono i previdenziali: per eccesso." : "Indebitamento verso fisco ed enti previdenziali: qui con tutti gli «altri debiti», quindi per eccesso."));
        var settoriali = new[] { sOf, sPn, sLiq, sCf, sTrib };
        string crisi, esC;
        if (pn < 0) { crisi = "allerta: patrimonio netto negativo"; esC = "critico"; }
        else if (dscr is { } dd && dd < 1) { crisi = "allerta: DSCR sotto 1"; esC = "critico"; }
        else if (dscr is null && settoriali.All(x => x == true)) { crisi = "allerta: tutti e cinque gli indici di settore oltre soglia"; esC = "critico"; }
        else
        {
            var n = settoriali.Count(x => x == true);
            crisi = n == 0 ? "nessun segnale" : $"nessun segnale ({(n == 1 ? "1 indice" : $"{n} indici")} di settore su 5 oltre soglia: da tenere d'occhio)";
            esC = n == 0 ? "buono" : "attenzione";
        }
        modelli.Add(new("Codice della crisi (indicatori CNDCEC)", crisi, "—", "—", esC));

        // ---- Indici di bilancio ----
        indici.Add(new("Indici di bilancio", "EBITDA margin", Div(ebitda, ricavi), "%", "", ebitda > 0 ? "buono" : "critico", "Margine operativo lordo sui ricavi."));
        indici.Add(new("Indici di bilancio", "ROS", Div(ebit, ricavi), "%", "", ebit > 0 ? "buono" : "critico", "Risultato operativo sui ricavi."));
        indici.Add(new("Indici di bilancio", "ROI", Div(ebit, attivo), "%", "", ebit > 0 ? "buono" : "critico", "Risultato operativo sul totale attivo."));
        indici.Add(new("Indici di bilancio", "ROE", Div(utile, pn), "%", "", pn > 0 && utile > 0 ? "buono" : "attenzione", "Utile sul patrimonio netto."));
        indici.Add(new("Indici di bilancio", "Autonomia finanziaria (PN / attivo)", Div(pn, attivo), "%", "buona sopra 30%",
            pn <= 0 ? "critico" : Div(pn, attivo) >= 0.3m ? "buono" : Div(pn, attivo) >= 0.15m ? "attenzione" : "critico", "Quota dell'attivo coperta da mezzi propri."));
        indici.Add(new("Indici di bilancio", "Indice di liquidità corrente", liqR, "x", "buono sopra 1,2", liqR is null ? "n.d." : liqR >= 1.2m ? "buono" : liqR >= 1m ? "attenzione" : "critico",
            $"Attivo a breve {attBreve.ToString("N0", It)} € = {dettAtt}. Passivo a breve {passBreve.ToString("N0", It)} € = {dettPas}."
            + (credTribTot > 0 ? $" Compensazione: crediti tributari {credTribTot.ToString("N0", It)} €, compensati {(-credTrib).ToString("N0", It)} € (il minore tra crediti tributari e debiti tributari a breve), "
                + $"{(credTribTot + credTrib).ToString("N0", It)} € restano nei crediti; debiti tributari a breve dopo la compensazione {(V(BilancioPartenza.TributariBreve) + credTrib).ToString("N0", It)} €." : "")));
        var acid = Div(attBreve - V("SPA.C.I"), passBreve);
        indici.Add(new("Indici di bilancio", "Indice di liquidità immediata (acid test)", acid, "x", "buono sopra 1", acid is null ? "n.d." : acid >= 1m ? "buono" : acid >= 0.7m ? "attenzione" : "critico",
            "Attivo a breve senza rimanenze / passivo a breve."));
        indici.Add(new("Indici di bilancio", "Posizione finanziaria netta", pfn, "€", "", pfn <= 0 ? "buono" : "attenzione", "Debiti finanziari meno liquidità e attività finanziarie a breve."));

        if (dividendo > 0) ipotesi.Add($"Patrimonio netto con il 90% dell'utile: il 10% ({dividendo.ToString("N0", It)} €) va a dividendo ed è contato tra i debiti a breve verso i soci.");
        ipotesi.Add($"Calcolo sul bilancio {anno} della sezione qui sotto, anche con i valori non ancora salvati. Imposte: {(valoriInseriti.GetValueOrDefault(BilancioPartenza.Imposte) is null ? "proposte (30% del risultato prima delle imposte meno la riduzione)" : "inserite")}.");
        ipotesi.Add(finDivisi
            ? "Passivo a breve: debiti verso fornitori, fatture da ricevere, debiti tributari a breve meno i crediti tributari compensati (il minore tra crediti e debiti tributari a breve; il resto dei crediti tributari resta nell'attivo), altri debiti, ratei, debiti bancari a breve e quota a breve dei mutui inseriti."
            : dati.quotaCapitaleAnnoDopo is null
            ? "Passivo a breve: debiti verso fornitori, fatture da ricevere, debiti tributari a breve, altri debiti, ratei e lo scoperto di c/c; il piano dei mutui di IFM non ha la quota capitale dell'anno dopo."
            : $"Passivo a breve: debiti verso fornitori, fatture da ricevere, debiti tributari a breve, altri debiti, ratei, quota capitale dei mutui {anno + 1} dal piano di IFM e scoperto di c/c (i debiti bancari a breve non sono divisi).");
        ipotesi.Add(fonteQuota is null
            ? "DSCR non calcolato: mancano la quota capitale dei mutui dell'anno (piano di IFM) e la quota a breve dei mutui nel bilancio. Con i soli interessi risulterebbe gonfiato."
            : $"DSCR: (EBITDA − imposte) / (quota capitale + oneri finanziari). Quota capitale: {fonteQuota}; oneri finanziari: {(oneri > 0 ? "quelli del bilancio" : "interessi su c/c e SBF della base del prospetto")}.");
        ipotesi.Add("Altman: le riserve comprendono anche il capitale sociale (il bilancio inserito non li divide), quindi la componente «utili trattenuti» è stimata per eccesso.");
        avvertenze.Add("Sono stime calcolate sui dati inseriti con modelli pubblici: non sono rating ufficiali di banche o agenzie e non li sostituiscono.");
        decimal? SuRicavi(decimal x) => ricavi == 0 ? null : x / ricavi;
        var dimensioni = new List<DimensioneCE>
        {
            new("Fatturato", V("CE.A.1"), SuRicavi(V("CE.A.1")), "Ricavi delle vendite e delle prestazioni (fatturato), senza il differenziale delle fatture da emettere."),
            new("Valore della produzione", valoreProd, SuRicavi(valoreProd), "Ricavi (fatturato più differenziale delle fatture da emettere), altri ricavi e differenziale dei ratei e risconti attivi."),
            new("Valore aggiunto", valoreAggiunto, SuRicavi(valoreAggiunto), "Valore della produzione meno acquisti, servizi, godimento di beni di terzi, oneri diversi e perdite su crediti."),
            new("EBITDA", ebitda, SuRicavi(ebitda), "Valore aggiunto meno il costo del personale."),
            new("EBIT", ebit, SuRicavi(ebit), "EBITDA meno ammortamenti e svalutazioni."),
            new("Utile ante imposte", rai, SuRicavi(rai), "EBIT più proventi e meno oneri finanziari, più le rettifiche di valore."),
            new("Utile netto", utile, SuRicavi(utile), $"Utile ante imposte meno le imposte{(valoriInseriti.GetValueOrDefault(BilancioPartenza.Imposte) is null ? " proposte (30% meno la riduzione)" : "")}."),
        };
        return new AnalisiRatingRisultato(anno, s.nome, modelli, indici, ipotesi, avvertenze, dimensioni);
    }

    static readonly System.Globalization.CultureInfo It = System.Globalization.CultureInfo.GetCultureInfo("it-IT");
    static string F(decimal? x) => x?.ToString("N2", It) ?? "n.d.";
    static string P(decimal x) => x.ToString("0.0", It) + "%";
}
