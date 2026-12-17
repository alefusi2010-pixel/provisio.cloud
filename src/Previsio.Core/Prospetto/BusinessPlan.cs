namespace Previsio.Core.Prospetto;

/// <summary>Bilancio di partenza dalla contabilità (schema CEE): attivo e passivo positivi, ricavi positivi e costi negativi.</summary>
/// <summary>Bilancio di partenza (voci CEE). fonte: da dove viene, per i testi del PDF (es. "contabilità di Previsio").</summary>
public sealed record BilancioBase(int anno, IReadOnlyDictionary<string, decimal> voci, decimal risultato, string fonte = "contabilità di Previsio");

/// <summary>Una riga di un prospetto del business plan: un importo per colonna (consuntivo e anni di piano).</summary>
public sealed record RigaPiano(string voce, decimal[] valori, bool totale = false, bool evidenza = false);

/// <summary>Un indicatore per anno; null dove non ha senso (es. divisione per zero).</summary>
public sealed record Indicatore(string nome, decimal?[] valori, string formato, string spiegazione);

/// <summary>
/// Stime del merito creditizio per una colonna (consuntivo o anno di piano), calcolate sui dati del piano: non sono rating ufficiali.
/// altmanZ: Z''-score di Altman (imprese non manifatturiere); griglia: media dei punteggi 1–5 di PFN/EBITDA, PFN/PN, EBITDA/oneri finanziari e DSCR.
/// </summary>
public sealed record RatingAnno(string colonna, decimal? altmanZ, string zonaAltman, string classeAltman, decimal? icr, decimal? griglia, string classeGriglia,
    string pd, bool allertaCrisi);

public sealed record ConfrontoScenario(string nome, decimal ricaviUltimo, decimal ebitdaUltimo, decimal utileUltimo, decimal cassaUltimo, decimal pfnUltimo,
    decimal incassiUltimo, decimal usciteUltimo, decimal cassaNettaUltimo, decimal cassaMinima);

public sealed record Piano(
    string azienda, string scenario, int annoBilancio, IReadOnlyList<int> anni, IReadOnlyList<string> colonne,
    IReadOnlyList<RigaPiano> contoEconomico, IReadOnlyList<RigaPiano> statoPatrimoniale, IReadOnlyList<RigaPiano> rendiconto, IReadOnlyList<RigaPiano> flussi,
    IReadOnlyList<Indicatore> indicatori, IReadOnlyList<string> ipotesi, IReadOnlyList<string> sintesi, IReadOnlyList<string> rischi,
    IReadOnlyList<string> avvisi, RisultatoProspetto prospetto, DatiProspetto dati,
    IReadOnlyList<string> sintesiFinanziaria, IReadOnlyList<string> rischiFinanziari)
{
    public List<ConfrontoScenario> scenari { get; } = [];
    /// <summary>Da dove viene il bilancio di partenza, per i testi del PDF.</summary>
    public string fonteBilancio { get; init; } = "contabilità di Previsio";
    /// <summary>Stime del merito creditizio per colonna (stessa lunghezza di colonne).</summary>
    public IReadOnlyList<RatingAnno> rating { get; init; } = [];
    /// <summary>Bilancio di partenza usato (voci CEE), per il dettaglio dei documenti interni.</summary>
    public BilancioBase? bilancio { get; init; }
    /// <summary>Da dove viene la base di ogni voce (bilancio + IVA, inserita, origine), per l'appendice dei documenti interni.</summary>
    public IReadOnlyList<BaseVoce> basiDettaglio { get; init; } = [];
    /// <summary>Colonne di consuntivo prima degli anni di piano (1 = solo il bilancio di partenza; 2 = anche l'esercizio prima, es. 2025 e 2026).</summary>
    public int storici { get; init; } = 1;
    public decimal Valore(IReadOnlyList<RigaPiano> righe, string voce, int col) => righe.First(r => r.voce == voce).valori[col];
}

/// <summary>
/// Business plan: parte dal bilancio consuntivo della contabilità (CEE) e lo fa evolvere con le ipotesi del prospetto di cassa.
/// Colonna 0 = consuntivo dell'anno di bilancio, colonne 1..n = anni del prospetto.
/// Conto economico: ogni costo e ricavo segue l'andamento delle voci di cassa corrispondenti (indice sull'anno base del prospetto).
/// Stato patrimoniale: liquidità = cassa di fine periodo del prospetto; debiti bancari, patrimonio netto e immobilizzazioni
/// si muovono con finanziamenti, rate, utile, dividendi, investimenti e alienazioni; il circolante segue i volumi.
/// La differenza tra cassa e competenza resta visibile in una riga di riconciliazione.
/// </summary>
public static class BusinessPlan
{
    /// <summary>Quota dell'utile distribuita come dividendo (scelta di paolo): il patrimonio netto trattiene il resto (90%).</summary>
    public const decimal QuotaDividendi = 0.10m;

    /// <summary>Dividendo sull'utile dell'anno: 10% se in utile, niente se in perdita.</summary>
    public static decimal Dividendo(decimal utile) => utile > 0 ? Math.Round(utile * QuotaDividendi, 2) : 0m;

    // voci del prospetto che guidano le righe del conto economico
    static readonly string[] Acquisti = ["FO", "FOHW"];
    static readonly string[] Servizi = ["SPEDIZ", "BP", "PU", "GESTIONE", "AMM", "COMM"];   // COMM = competenze e commissioni bancarie (B.7)
    // interessi su c/c e su anticipi SBF: oneri finanziari (C.17) presi direttamente dal prospetto; le rate dei mutui (RATA) restano con gli interessi inclusi
    static readonly string[] InteressiBreve = ["INT_CC", "INT_SBF"];
    static readonly string[] Godimento = ["LEASING"];
    static readonly string[] Personale = ["STIP"];
    static readonly string[] Investimenti = ["INFRA", "INV"];
    const string RiduzioneImposte = ProspettoFinanziario.RiduzioneImposte;
    const decimal AliquotaStandard = 0.279m;   // IRES 24% + IRAP 3,9%
    const int AnniAmmortamento = 5;

    static decimal S(IReadOnlyDictionary<string, decimal> v, string prefisso) =>
        v.Where(x => x.Key == prefisso || x.Key.StartsWith(prefisso + ".")).Sum(x => x.Value);

    static decimal? Div(decimal a, decimal b) => b == 0 ? null : a / b;

    /// <summary>Valori dell'ultimo anno di piano per la tabella di confronto tra scenari.</summary>
    public static ConfrontoScenario Confronto(Piano p)
    {
        decimal U(IReadOnlyList<RigaPiano> r, Func<string, bool> f) => r.First(x => f(x.voce)).valori[^1];
        return new ConfrontoScenario(p.scenario,
            U(p.contoEconomico, x => x.StartsWith("Ricavi delle")),
            U(p.contoEconomico, x => x.StartsWith("EBITDA")),
            U(p.contoEconomico, x => x.StartsWith("Utile")),
            U(p.flussi, x => x == "Cassa di fine periodo (prospetto)"),
            p.indicatori.First(i => i.nome == "Posizione finanziaria netta").valori[^1] ?? 0m,
            p.prospetto.totali[^1].incassi, p.prospetto.totali[^1].usciteOperative, p.prospetto.totali[^1].cassaNetta,
            p.prospetto.totali.Min(t => t.cassaFine));
    }

    /// <param name="mutui">Andamento dei mutui per anno dal piano dei finanziamenti di IFM: se c'è, interessi e quota capitale dei mutui vengono da lì.</param>
    public static Piano Calcola(string azienda, BilancioBase bil, DatiProspetto dati, IReadOnlyDictionary<int, MutuiAnno>? mutui = null)
    {
        var r = ProspettoFinanziario.Calcola(dati);
        var anni = r.anni.Select(a => (int)a).ToList();
        var n = anni.Count + 1;
        var col = new List<string> { bil.fonte.StartsWith("contabilità") ? $"{bil.anno} cons." : $"{bil.anno} base" };
        col.AddRange(anni.Select(a => a.ToString()));
        var v = bil.voci;
        var avvisi = new List<string>();

        // se il bilancio di partenza è l'anno prima del prospetto e il prospetto ha le basi di quell'anno, la crescita si misura
        // da lì (così il primo anno di piano cresce rispetto al bilancio); altrimenti dal primo anno del prospetto
        var annoIndice = bil.anno == anni[0] - 1 && r.basi is not null ? bil.anno : anni[0];
        decimal Voci(string[] codici, int a) => a == annoIndice && r.basi is { } bs && a != anni[0]
            ? codici.Where(bs.ContainsKey).Sum(c => bs[c])
            : codici.Where(r.valori.ContainsKey).Sum(c => r.valori[c][(short)a]);
        decimal VoceP(string codice, int a) => r.valori.TryGetValue(codice, out var s) ? s[(short)a] : 0m;
        decimal Sez(int a, Func<TotaleAnno, decimal> f) => f(r.totali.First(t => t.anno == a));
        decimal BaseIncassi() => dati.voci.Where(x => x.sezione == ProspettoFinanziario.Incassi && x.tipo != ProspettoFinanziario.Aggregato).Sum(x => r.basi![x.codice]);
        decimal Incassi(int a) => a == annoIndice && a != anni[0] ? BaseIncassi() : Sez(a, t => t.incassi);
        // indice di una o più voci di cassa rispetto all'anno di riferimento (1 se la base è zero)
        decimal Indice(Func<int, decimal> f, int a) { var b = f(annoIndice); return b == 0 ? 1m : f(a) / b; }

        decimal[] Riga() => new decimal[n];

        // ---------------- Conto economico ----------------
        var ricavi = Riga(); var altriRicavi = Riga(); var acquisti = Riga(); var servizi = Riga(); var godimento = Riga();
        var personale = Riga(); var oneriDiversi = Riga(); var ammortamenti = Riga(); var finanziari = Riga(); var rettifiche = Riga();
        var imposte = Riga(); var investimenti = Riga();

        ricavi[0] = S(v, "CE.A.1");
        altriRicavi[0] = S(v, "CE.A") - ricavi[0];
        acquisti[0] = S(v, "CE.B.6") + S(v, "CE.B.11");
        servizi[0] = S(v, "CE.B.7");
        godimento[0] = S(v, "CE.B.8");
        personale[0] = S(v, "CE.B.9");
        ammortamenti[0] = S(v, "CE.B.10");
        oneriDiversi[0] = S(v, "CE.B") - acquisti[0] - servizi[0] - godimento[0] - personale[0] - ammortamenti[0];
        finanziari[0] = S(v, "CE.C");
        rettifiche[0] = S(v, "CE.D");
        imposte[0] = S(v, "CE.E");
        var ebtBase = ricavi[0] + altriRicavi[0] + acquisti[0] + servizi[0] + godimento[0] + personale[0] + oneriDiversi[0] + ammortamenti[0] + finanziari[0] + rettifiche[0];
        // aliquota effettiva dell'anno di partenza al lordo della riduzione delle imposte (30% se le imposte sono quelle proposte)
        var riduzioneBase = S(v, BilancioPartenza.RiduzioneImposte);
        var aliquota = ebtBase > 0 && imposte[0] - riduzioneBase < 0 ? Math.Clamp((riduzioneBase - imposte[0]) / ebtBase, 0.20m, 0.45m) : AliquotaStandard;
        if (ricavi[0] == 0) avvisi.Add($"Il bilancio {bil.anno} della contabilità non ha ricavi: il conto economico di piano parte da zero. Controllare che l'anno sia completo e raccordato allo schema CEE.");

        var debitiFin = Riga(); var oneriFin = Riga();
        var debitiFinCee = S(v, "SPP.D.3") + S(v, "SPP.D.4") + S(v, "SPP.D.5");
        debitiFin[0] = debitiFinCee + BilancioPartenza.DebitiFinanziariDivisi.Sum(c => S(v, c));
        // crediti tributari compensati con i debiti tributari a breve (il minore dei due, negativo): si tolgono dai crediti e dai debiti, il resto resta nei crediti
        var creditiTributari = BilancioPartenza.Compensati(S(v, BilancioPartenza.CreditiTributari), S(v, BilancioPartenza.TributariBreve));
        var interessiBase = S(v, "CE.C.17");
        var proventiFin = finanziari[0] - interessiBase;
        // se il prospetto ha le voci degli interessi su c/c e SBF, la loro base esce dagli interessi del bilancio: il resto sono gli interessi dei mutui
        var interessiBreveBase = Voci(InteressiBreve, annoIndice);
        var interessiMutuiBase = Math.Min(interessiBase - interessiBreveBase, 0m);

        // stato patrimoniale di partenza
        var immob = Riga(); var immobFin = Riga(); var rimanenze = Riga(); var crediti = Riga(); var attFin = Riga(); var liquidita = Riga(); var ratei = Riga();
        var fattEmettere = Riga(); var fattRicevere = Riga();
        var capitaleRiserve = Riga(); var utile = Riga(); var fondi = Riga(); var tfr = Riga(); var debFornitori = Riga(); var debAltri = Riga(); var rateiP = Riga();
        immob[0] = S(v, "SPA.B.I") + S(v, "SPA.B.II");
        immobFin[0] = S(v, "SPA.B.III");
        rimanenze[0] = S(v, "SPA.C.I");
        crediti[0] = S(v, "SPA.C.II") + S(v, "SPA.A") + creditiTributari;
        attFin[0] = S(v, "SPA.C.III");
        liquidita[0] = S(v, "SPA.C.IV");
        ratei[0] = S(v, "SPA.D");
        utile[0] = bil.risultato;
        capitaleRiserve[0] = S(v, "SPP.A") - utile[0];
        fondi[0] = S(v, "SPP.B");
        tfr[0] = S(v, "SPP.C");
        debFornitori[0] = S(v, "SPP.D.7");
        debAltri[0] = S(v, "SPP.D") - debitiFinCee - debFornitori[0] + S(v, BilancioPartenza.TributariBreve) + S(v, BilancioPartenza.TributariLungo) + creditiTributari;
        fattEmettere[0] = S(v, BilancioPartenza.FattureDaEmettere);
        fattRicevere[0] = S(v, BilancioPartenza.FattureDaRicevere);
        rateiP[0] = S(v, "SPP.E");
        // dividendi (scelta di paolo): il 10% dell'utile va ai soci e si paga l'anno dopo, il patrimonio netto trattiene il 90%
        var debDividendi = Riga();
        debDividendi[0] = Dividendo(utile[0]);

        var rimborsi = Riga(); var nuoviFin = Riga(); var dividendi = Riga(); var alienazioni = Riga(); var titoli = Riga();
        var ammInvestimenti = 0m; var investCumulati = 0m;
        for (var k = 1; k < n; k++)
        {
            var a = anni[k - 1];
            var iInc = Indice(Incassi, a);
            ricavi[k] = ricavi[0] * iInc;
            altriRicavi[k] = altriRicavi[0] - S(v, BilancioPartenza.DifferenzialeRatei);   // il differenziale dei ratei vale solo per l'anno di partenza
            acquisti[k] = acquisti[0] * Indice(x => Voci(Acquisti, x), a);
            servizi[k] = servizi[0] * Indice(x => Voci(Servizi, x), a);
            godimento[k] = godimento[0] * Indice(x => Voci(Godimento, x), a);
            personale[k] = personale[0] * Indice(x => Voci(Personale, x), a);
            oneriDiversi[k] = oneriDiversi[0] - S(v, BilancioPartenza.DifferenzialeRateiPassivi) - S(v, BilancioPartenza.PerditeCrediti);   // anche le perdite su crediti   // anche il differenziale dei ratei passivi vale solo per l'anno di partenza
            investimenti[k] = -Voci(Investimenti, a);            // uscite di cassa negative → investimento positivo
            investCumulati += investimenti[k];
            ammInvestimenti = investCumulati / AnniAmmortamento;
            ammortamenti[k] = ammortamenti[0] - ammInvestimenti;
            rettifiche[k] = 0;

            // debiti finanziari: + nuovi finanziamenti, − chiusure, − quota capitale delle rate (rata meno interessi)
            nuoviFin[k] = VoceP("NUOVIFIN", a);
            var chiusure = VoceP("CHIUSFIN", a);
            // interessi dei mutui: la parte degli interessi del bilancio di partenza che non è c/c o SBF, in proporzione al debito residuo
            var interessiMutui = debitiFin[0] == 0 ? interessiMutuiBase : interessiMutuiBase * Math.Max(debitiFin[k - 1], 0) / debitiFin[0];
            var interessiBreve = Voci(InteressiBreve, a);   // uscite di cassa negative = oneri
            var rata = -VoceP("RATA", a);
            var quotaCapitale = rata + interessiMutui;
            if (mutui is not null && mutui.TryGetValue(a, out var mu) && mu.rate > 0) { interessiMutui = -mu.interessi; quotaCapitale = mu.capitale; }
            rimborsi[k] = Math.Min(Math.Max(quotaCapitale, 0), Math.Max(debitiFin[k - 1] + nuoviFin[k] + chiusure, 0));   // interessi negativi
            debitiFin[k] = Math.Max(debitiFin[k - 1] + nuoviFin[k] + chiusure - rimborsi[k], 0);
            oneriFin[k] = interessiMutui + interessiBreve;
            finanziari[k] = proventiFin + interessiMutui + interessiBreve;

            var ebt = ricavi[k] + altriRicavi[k] + acquisti[k] + servizi[k] + godimento[k] + personale[k] + oneriDiversi[k] + ammortamenti[k] + finanziari[k] + rettifiche[k];
            imposte[k] = Math.Min((ebt > 0 ? -ebt * aliquota : 0) + Math.Max(VoceP(RiduzioneImposte, a), 0), 0);   // riduzione imposte del cruscotto, in euro
            utile[k] = ebt + imposte[k];
            debDividendi[k] = Dividendo(utile[k]);

            // stato patrimoniale
            dividendi[k] = -debDividendi[k - 1];   // pagati nell'anno: il 10% dell'utile dell'anno prima (la voce DIVID del prospetto di cassa non entra qui)
            alienazioni[k] = VoceP("ALIEN", a);
            titoli[k] = VoceP("TITOLI", a);
            immob[k] = Math.Max(immob[k - 1] + investimenti[k] + ammortamenti[k] - alienazioni[k], 0);
            immobFin[k] = immobFin[0];
            rimanenze[k] = rimanenze[0] * Indice(x => Voci(Acquisti, x), a);
            crediti[k] = crediti[0] * iInc;
            fattEmettere[k] = fattEmettere[0] * iInc;   // come i crediti verso clienti: incassate l'anno dopo, si rinnovano con i ricavi
            attFin[k] = Math.Max(attFin[k - 1] - titoli[k], 0);
            // liquidità: calcolata più sotto con il rendiconto finanziario (metodo indiretto)
            ratei[k] = ratei[0];
            capitaleRiserve[k] = capitaleRiserve[k - 1] + utile[k - 1] - debDividendi[k - 1];   // resta il 90% dell'utile
            fondi[k] = fondi[0];
            tfr[k] = tfr[0] * Indice(x => Voci(Personale, x), a);
            debFornitori[k] = debFornitori[0] * Indice(x => Voci(Acquisti, x) + Voci(Servizi, x), a);
            fattRicevere[k] = fattRicevere[0] * Indice(x => Voci(Acquisti, x) + Voci(Servizi, x), a);   // come i debiti verso fornitori
            debAltri[k] = debAltri[0] * iInc;
            rateiP[k] = rateiP[0];
        }

        // rendiconto finanziario indiretto: la liquidità è la voce che chiude lo stato patrimoniale
        var rfUtile = Riga(); var rfAmm = Riga(); var rfCcn = Riga(); var rfInv = Riga(); var rfDis = Riga(); var rfFin = Riga(); var rfDiv = Riga(); var rfVar = Riga();
        for (var k = 1; k < n; k++)
        {
            rfUtile[k] = utile[k];
            rfAmm[k] = -ammortamenti[k];
            rfCcn[k] = -(crediti[k] - crediti[k - 1]) - (fattEmettere[k] - fattEmettere[k - 1]) - (rimanenze[k] - rimanenze[k - 1])
                + (debFornitori[k] - debFornitori[k - 1]) + (fattRicevere[k] - fattRicevere[k - 1]) + (debAltri[k] - debAltri[k - 1]) + (tfr[k] - tfr[k - 1]);
            rfInv[k] = -investimenti[k];
            rfDis[k] = alienazioni[k] + (attFin[k - 1] - attFin[k]);
            rfFin[k] = debitiFin[k] - debitiFin[k - 1];
            rfDiv[k] = dividendi[k];
            rfVar[k] = rfUtile[k] + rfAmm[k] + rfCcn[k] + rfInv[k] + rfDis[k] + rfFin[k] + rfDiv[k];
            liquidita[k] = liquidita[k - 1] + rfVar[k];
        }

        decimal[] Somma(params decimal[][] righe) { var t = Riga(); foreach (var x in righe) for (var i = 0; i < n; i++) t[i] += x[i]; return t; }
        var valoreProd = Somma(ricavi, altriRicavi);
        var costiOp = Somma(acquisti, servizi, godimento, personale, oneriDiversi);
        var ebitda = Somma(valoreProd, costiOp);
        var ebit = Somma(ebitda, ammortamenti);
        var ebt2 = Somma(ebit, finanziari, rettifiche);
        var ce = new List<RigaPiano>
        {
            new("Ricavi delle vendite e delle prestazioni", ricavi),
            new("Altri ricavi e proventi", altriRicavi),
            new("Valore della produzione", valoreProd, totale: true),
            new("Materie prime, merci e consumo", acquisti),
            new("Servizi", servizi),
            new("Godimento di beni di terzi", godimento),
            new("Personale", personale),
            new("Oneri diversi di gestione", oneriDiversi),
            new("EBITDA (margine operativo lordo)", ebitda, totale: true, evidenza: true),
            new("Ammortamenti e svalutazioni", ammortamenti),
            new("EBIT (risultato operativo)", ebit, totale: true),
            new("Proventi e oneri finanziari", finanziari),
            new("Rettifiche di valore", rettifiche),
            new("Risultato prima delle imposte", ebt2, totale: true),
            new("Imposte sul reddito", imposte),
            new("Utile (perdita) dell'esercizio", utile, totale: true, evidenza: true),
        };

        var totAttivo = Somma(immob, immobFin, rimanenze, crediti, fattEmettere, attFin, liquidita, ratei);
        var utileDividendi = debDividendi.Select(x => -x).ToArray();
        var pn = Somma(capitaleRiserve, utile, utileDividendi);
        var passiviNoQuad = Somma(pn, fondi, tfr, debitiFin, debFornitori, fattRicevere, debAltri, debDividendi, rateiP);
        var quadratura = Riga();
        for (var i = 0; i < n; i++) quadratura[i] = totAttivo[0] - passiviNoQuad[0];   // squadratura della contabilità, riportata uguale
        var totPassivo = Somma(passiviNoQuad, quadratura);
        var sp = new List<RigaPiano>
        {
            new("Immobilizzazioni immateriali e materiali", immob),
            new("Immobilizzazioni finanziarie", immobFin),
            new("Rimanenze", rimanenze),
            new("Crediti (clienti, tributari, altri)", crediti),
            new("Crediti per fatture da emettere", fattEmettere),
            new("Attività finanziarie non immobilizzate", attFin),
            new("Disponibilità liquide", liquidita, evidenza: true),
            new("Ratei e risconti attivi", ratei),
            new("Totale attivo", totAttivo, totale: true),
            new("Capitale e riserve", capitaleRiserve),
            new("Utile (perdita) dell'esercizio", utile),
            new("Utile destinato a dividendi (10%)", utileDividendi),
            new("Patrimonio netto", pn, totale: true, evidenza: true),
            new("Fondi per rischi e oneri", fondi),
            new("Trattamento di fine rapporto", tfr),
            new("Debiti finanziari (banche, soci, altri finanziatori)", debitiFin, evidenza: true),
            new("Debiti verso fornitori", debFornitori),
            new("Debiti per fatture da ricevere", fattRicevere),
            new("Altri debiti (tributari, previdenziali, altri)", debAltri),
            new("Debiti verso soci per dividendi (pagati l'anno dopo)", debDividendi),
            new("Ratei e risconti passivi", rateiP),
            new($"Squadratura della contabilità {bil.anno}", quadratura),
            new("Totale passivo e netto", totPassivo, totale: true),
        };

        // rendiconto finanziario del piano e confronto con il prospetto di cassa (nessun valore per il consuntivo)
        decimal[] DaTot(Func<TotaleAnno, decimal> f) { var t = Riga(); for (var k = 1; k < n; k++) t[k] = Sez(anni[k - 1], f); return t; }
        var liqInizio = Riga(); for (var k = 1; k < n; k++) liqInizio[k] = liquidita[k - 1];
        var rendiconto = new List<RigaPiano>
        {
            new("Liquidità di inizio periodo", liqInizio),
            new("Utile dell'esercizio", rfUtile),
            new("Ammortamenti (costi senza uscita di cassa)", rfAmm),
            new("Variazione del capitale circolante e del TFR", rfCcn),
            new("Flusso della gestione corrente", Somma(rfUtile, rfAmm, rfCcn), totale: true),
            new("Investimenti", rfInv),
            new("Alienazioni e vendita di titoli", rfDis),
            new("Finanziamenti: nuovi meno rimborsi", rfFin),
            new("Dividendi", rfDiv),
            new("Variazione della liquidità", rfVar, totale: true),
            new("Liquidità di fine periodo", Somma(liqInizio, rfVar), totale: true, evidenza: true),
        };
        var cassaProspetto = DaTot(t => t.cassaFine);
        var diff = Riga(); for (var k = 1; k < n; k++) diff[k] = cassaProspetto[k] - liquidita[k];
        var flussi = new List<RigaPiano>
        {
            new("Cassa di inizio periodo (prospetto)", DaTot(t => t.cassaInizio)),
            new("Incassi", DaTot(t => t.incassi)),
            new("Uscite operative", DaTot(t => t.usciteOperative)),
            new("Cassa netta generata dalla gestione", DaTot(t => t.cassaNetta), totale: true),
            new("Gestione straordinaria e finanziaria", DaTot(t => t.straordinari)),
            new("Cassa di fine periodo (prospetto)", cassaProspetto, totale: true, evidenza: true),
            new("Liquidità di fine periodo (business plan)", liquidita.Select((x, i) => i == 0 ? 0 : x).ToArray()),
            new("Differenza prospetto − business plan", diff, totale: true),
        };

        // ---------------- Indicatori ----------------
        var pfn = Riga(); for (var i = 0; i < n; i++) pfn[i] = debitiFin[i] - liquidita[i] - attFin[i];
        decimal?[] Per(Func<int, decimal?> f) => Enumerable.Range(0, n).Select(f).ToArray();
        decimal Servizio(int a) => VoceP("RATA", a) + InteressiBreve.Sum(c => VoceP(c, a));
        var indicatori = new List<Indicatore>
        {
            new("Crescita dei ricavi", Per(i => i == 0 ? null : Div(ricavi[i] - ricavi[i - 1], ricavi[i - 1])), "%", "Variazione dei ricavi sull'anno precedente (per il primo anno di piano: sul consuntivo)."),
            new("EBITDA margin", Per(i => Div(ebitda[i], valoreProd[i])), "%", "EBITDA sul valore della produzione."),
            new("EBIT margin", Per(i => Div(ebit[i], valoreProd[i])), "%", "Risultato operativo sul valore della produzione."),
            new("Utile netto sui ricavi", Per(i => Div(utile[i], valoreProd[i])), "%", "Utile dell'esercizio sul valore della produzione."),
            new("ROE", Per(i => Div(utile[i], pn[i])), "%", "Utile sul patrimonio netto di fine anno."),
            new("ROI", Per(i => Div(ebit[i], totAttivo[i])), "%", "Risultato operativo sul totale attivo."),
            new("Posizione finanziaria netta", Per(i => pfn[i]), "€", "Debiti finanziari meno liquidità e attività finanziarie: positiva = indebitamento netto."),
            new("PFN / EBITDA", Per(i => ebitda[i] <= 0 ? null : Div(pfn[i], ebitda[i])), "x", "Anni di margine operativo lordo per ripagare l'indebitamento netto."),
            new("PFN / Patrimonio netto", Per(i => pn[i] <= 0 ? null : Div(pfn[i], pn[i])), "x", "Leva finanziaria."),
            new("Patrimonio netto / Totale attivo", Per(i => Div(pn[i], totAttivo[i])), "%", "Grado di capitalizzazione."),
            new("DSCR (copertura del servizio del debito)", Per(i => i == 0 || Servizio(anni[i - 1]) == 0 ? null : Div(Sez(anni[i - 1], t => t.cassaNetta) - Servizio(anni[i - 1]), -Servizio(anni[i - 1]))), "x",
                "Cassa generata prima del servizio del debito (rate dei mutui e interessi su c/c e SBF) diviso il servizio del debito dell'anno: sopra 1,2 il debito è sostenibile con margine."),
        };

        // ---------------- Merito creditizio (stime) ----------------
        var rating = new List<RatingAnno>();
        for (var i = 0; i < n; i++)
        {
            var quotaBreve = i + 1 < n ? rimborsi[i + 1] : rimborsi[i];
            var passBreve = debFornitori[i] + fattRicevere[i] + debAltri[i] + debDividendi[i] + rateiP[i] + quotaBreve;
            var attBreve = rimanenze[i] + crediti[i] + fattEmettere[i] + attFin[i] + liquidita[i] + ratei[i];
            var debitiTot = fondi[i] + tfr[i] + debitiFin[i] + debFornitori[i] + fattRicevere[i] + debAltri[i] + debDividendi[i] + rateiP[i];
            var oneri = i == 0 ? -interessiBase : -oneriFin[i];
            var dscr = indicatori[10].valori[i];
            rating.Add(Merito(col[i], totAttivo[i], attBreve - passBreve, capitaleRiserve[i], ebit[i], pn[i], debitiTot, ebitda[i], pfn[i], oneri, dscr));
        }

        // ---------------- Testi ----------------
        var it = System.Globalization.CultureInfo.GetCultureInfo("it-IT");
        string E(decimal x) => (x / 1_000_000m).ToString("N2", it) + " mln €";
        string P(decimal? x) => x is null ? "n.d." : (x.Value * 100).ToString("N1", it) + "%";
        var u = n - 1; var primo = anni[0]; var ultimo = anni[^1];
        var cagr = ricavi[1] > 0 && anni.Count > 1 ? (decimal)Math.Pow((double)(ricavi[u] / ricavi[1]), 1.0 / (anni.Count - 1)) - 1 : (decimal?)null;
        var sintesi = new List<string>
        {
            $"I ricavi passano da {E(ricavi[0])} nel {bil.anno} a {E(ricavi[u])} nel {ultimo}" + (cagr is null ? "." : $", con una crescita media annua pari al {P(cagr)} dal {primo} al {ultimo}."),
            $"L'EBITDA del {ultimo} è {E(ebitda[u])} ({P(Div(ebitda[u], valoreProd[u]))} del valore della produzione), contro {E(ebitda[0])} ({P(Div(ebitda[0], valoreProd[0]))}) nel {bil.anno}.",
            $"L'utile netto atteso nel {ultimo} è {E(utile[u])}; nel {bil.anno} è stato {E(utile[0])}.",
            $"La liquidità coerente con il conto economico sale da {E(liquidita[0])} a fine {bil.anno} a {E(liquidita[u])} a fine {ultimo}; il prospetto di cassa indica {E(cassaProspetto[u])} a fine {ultimo}.",
            $"I debiti finanziari scendono da {E(debitiFin[0])} a {E(debitiFin[u])}; la posizione finanziaria netta passa da {E(pfn[0])} a {E(pfn[u])}" + (pfn[u] < 0 ? " (cassa netta positiva)." : "."),
            $"Il patrimonio netto passa da {E(pn[0])} a {E(pn[u])}, al netto dei dividendi previsti ({E(-dividendi.Sum())} in tutto il piano).",
        };
        if (debitiFin[u] > debitiFin[0]) sintesi[4] = sintesi[4].Replace("scendono", "salgono");
        if (liquidita[u] < liquidita[0]) sintesi[3] = sintesi[3].Replace("sale", "scende");

        var rischi = new List<string>();
        var rischiFin = new List<string>();
        var quotaFo = Div(-Voci(Acquisti, ultimo), -Sez(ultimo, t => t.usciteOperative));
        if (quotaFo > 0.5m) rischi.Add($"Concentrazione dei costi: le forniture (FO e FO HW) valgono il {P(quotaFo)} delle uscite operative del {ultimo}. Una variazione dei prezzi d'acquisto dell'1% sposta la cassa di circa {E(-Voci(Acquisti, ultimo) * 0.01m)} l'anno.");
        var quotaSdd = Div(VoceP("SDD", ultimo), Sez(ultimo, t => t.incassi));
        if (quotaSdd > 0.5m) rischiFin.Add($"Dipendenza dagli incassi SDD: valgono {P(quotaSdd)} degli incassi del {ultimo}; insoluti e richiami vanno monitorati mese per mese.");
        if (liquidita.Skip(1).Any(x => x < 0) || cassaProspetto.Skip(1).Any(x => x < 0)) rischi.Add("In almeno un anno la liquidità di fine periodo è negativa: servono linee di credito o una revisione dei tempi di investimenti e dividendi.");
        var maxLeva = indicatori[7].valori.Skip(1).Where(x => x is not null).Select(x => x!.Value).DefaultIfEmpty(0).Max();
        if (maxLeva > 3) rischi.Add($"Leva finanziaria elevata: il rapporto PFN/EBITDA arriva a {maxLeva.ToString("N1", it)}x, sopra la soglia di attenzione di 3x usata dalle banche.");
        var dscrMin = indicatori[10].valori.Skip(1).Where(x => x is not null).Select(x => x!.Value).DefaultIfEmpty(9).Min();
        if (dscrMin < 1.2m) rischi.Add($"Servizio del debito: il DSCR minimo del piano è {dscrMin.ToString("N2", it)}, sotto 1,2.");
        var tagli = dati.ipotesi.Where(i => i.variazionePct is <= -20).Select(i => $"{dati.voci.FirstOrDefault(x => x.codice == i.codice)?.nome ?? i.codice} {i.anno} ({i.variazionePct!.Value.ToString("N0", it)}%)").ToList();
        if (tagli.Count > 0) rischi.Add($"Riduzioni di costo marcate da realizzare: {string.Join(", ", tagli)}. Il piano ne dipende: conviene legarle ad azioni e responsabili precisi.");
        if (Math.Abs(diff[u]) > Math.Abs(totAttivo[u]) * 0.03m)
            rischi.Add($"Il prospetto di cassa e il conto economico stimato non coincidono: a fine {ultimo} la cassa del prospetto supera la liquidità del business plan di {E(diff[u])}" +
                " (se negativo, è inferiore). Le cause tipiche sono l'IVA compresa negli incassi e nei pagamenti, voci di cassa non collegate a un costo (es. ERA), i tempi di incasso e la cassa iniziale del prospetto diversa dal saldo contabile. Va chiarita prima di presentare il piano all'esterno.");
        rischi.Add("Le proiezioni dipendono dalle ipotesi del prospetto: il confronto tra scenari mostra l'effetto di incassi in calo e costi in aumento.");
        rischiFin.InsertRange(0, rischi.Where(x => !x.StartsWith("Le proiezioni")));
        var tot = r.totali; var t1 = tot[0]; var tu = tot[^1];
        var annoMin = tot.MinBy(t => t.cassaFine)!;
        rischiFin.Add("Le proiezioni dipendono dalle ipotesi del prospetto: il confronto tra scenari mostra quanto cambia la cassa con incassi in calo e costi in aumento.");
        var sintesiFin = new List<string>
        {
            $"La cassa parte da {E(t1.cassaInizio)} a inizio {primo} e arriva a {E(tu.cassaFine)} a fine {ultimo}; il valore più basso del periodo è {E(annoMin.cassaFine)} a fine {annoMin.anno}.",
            $"Gli incassi passano da {E(t1.incassi)} nel {primo} a {E(tu.incassi)} nel {ultimo}; le uscite operative da {E(-t1.usciteOperative)} a {E(-tu.usciteOperative)}.",
            $"La gestione genera cassa netta per {E(tot.Sum(t => t.cassaNetta))} in tutto il periodo, da {E(t1.cassaNetta)} nel {primo} a {E(tu.cassaNetta)} nel {ultimo}.",
            $"La gestione straordinaria e finanziaria (alienazioni, finanziamenti, titoli, dividendi) " + (tot.Sum(t => t.straordinari) < 0 ? $"assorbe {E(-tot.Sum(t => t.straordinari))}" : $"porta {E(tot.Sum(t => t.straordinari))}") + " in tutto il periodo.",
            $"I debiti finanziari passano da {E(debitiFin[0])} a fine {bil.anno} a {E(debitiFin[u])} a fine {ultimo}; la copertura del servizio del debito (DSCR) va da {indicatori[10].valori[1]?.ToString("N2", it) ?? "n.d."} nel {primo} a {indicatori[10].valori[u]?.ToString("N2", it) ?? "n.d."} nel {ultimo}.",
        };

        var ipotesi = new List<string>
        {
            $"Punto di partenza: bilancio {bil.anno} ({bil.fonte}), riclassificato secondo lo schema CEE (stato patrimoniale al 31/12/{bil.anno} e conto economico dell'esercizio).",
            $"Flussi di cassa {primo}–{ultimo}: prospetto finanziario, scenario \"{dati.scenario.nome}\", con le ipotesi di variazione salvate per ogni voce.",
            $"Conto economico: " + (annoIndice == bil.anno ? $"dal {bil.anno} " : $"il livello {bil.anno} è riportato al {primo}; dal {primo} ") + "ogni riga segue l'andamento delle voci di cassa corrispondenti (ricavi = incassi totali; materie = FO e FO HW; servizi = spedizioni, BP, PU, gestione, AMM e, se presenti, competenze e commissioni bancarie; godimento beni di terzi = leasing; personale = stipendi). Altri ricavi e oneri diversi restano costanti.",
            $"Ammortamenti: quota {bil.anno} più gli investimenti del piano (INFRA, INV) ammortizzati in {AnniAmmortamento} anni. Le rettifiche di valore non si ripetono.",
            mutui is { Count: > 0 } && anni.Any(mutui.ContainsKey)
                ? $"Oneri finanziari: interessi e quota capitale dei mutui dal piano dei finanziamenti di IFM (piano della banca dove c'è, altrimenti stimati dal debito residuo e dal tasso), anno per anno" + (interessiBreveBase != 0 ? "; interessi su c/c e su anticipi SBF dalle voci del prospetto; competenze e commissioni bancarie tra i servizi." : ".") + " I nuovi finanziamenti e le chiusure seguono le voci straordinarie del prospetto."
                : interessiBreveBase != 0
                ? $"Oneri finanziari: interessi su c/c e su anticipi SBF dalle voci del prospetto; interessi dei mutui = interessi {bil.anno} meno quelli su c/c e SBF, proporzionali al debito finanziario residuo. La quota capitale rimborsata è la voce delle rate dei mutui (interessi inclusi) meno gli interessi dei mutui. Competenze e commissioni bancarie sono tra i servizi. I nuovi finanziamenti e le chiusure seguono le voci straordinarie del prospetto."
                : "Oneri finanziari: interessi " + bil.anno + " proporzionali al debito finanziario residuo. La quota capitale rimborsata è la voce delle rate (\"Rata + comm. + comp.\") meno gli interessi; i nuovi finanziamenti e le chiusure seguono le voci straordinarie del prospetto.",
            $"Imposte: aliquota effettiva del {bil.anno} al lordo della riduzione ({P(aliquota)}), applicata solo agli anni in utile, meno la riga «Riduzione imposte» del prospetto.",
            "Stato patrimoniale: crediti e altri debiti seguono gli incassi, debiti verso fornitori e rimanenze seguono gli acquisti, il TFR segue il personale; il patrimonio netto trattiene il 90% dell'utile: il 10% va a dividendo, resta tra i debiti verso soci e si paga l'anno dopo.",
            (primo - 1 > bil.anno ? $"{(primo - 1 == bil.anno + 1 ? $"Il {primo - 1}" : $"Il periodo {bil.anno + 1}–{primo - 1}")} non è modellato separatamente: il primo anno di piano parte direttamente dal bilancio {bil.anno}, quindi la crescita di quel periodo non compare. Si può inserire a mano il bilancio {primo - 1} nel cruscotto. " : $"Il primo anno di piano ({primo}) parte dal bilancio {bil.anno}. ") + $"La liquidità del piano si ricava dal rendiconto finanziario (utile, ammortamenti, circolante, investimenti, finanziamenti, dividendi), così lo stato patrimoniale quadra; il confronto con la cassa del prospetto è nella sezione dei flussi.",
        };

        if (dati.fidoCC is > 0 && interessiBreveBase != 0)
            ipotesi.Insert(5, $"Interessi su c/c: nell'anno base lo scoperto di {E(dati.fidoCC.Value)} è usato per intero; negli anni di piano gli interessi calano nella stessa misura in cui la cassa di inizio anno, cresciuta rispetto alla cassa iniziale, copre lo scoperto.");
        return new Piano(azienda, dati.scenario.nome, bil.anno, anni, col, ce, sp, rendiconto, flussi, indicatori, ipotesi, sintesi, rischi, avvisi, r, dati, sintesiFin, rischiFin)
            { fonteBilancio = bil.fonte, rating = rating, bilancio = bil };
    }

    // classe equivalente dello score EM di Altman (Z'' + 3,25), per fasce senza +/-
    static readonly (decimal da, string classe)[] FasceAltman = [(8.15m, "AAA"), (7.0m, "AA"), (6.4m, "A"), (5.65m, "BBB"), (4.75m, "BB"), (3.75m, "B"), (decimal.MinValue, "CCC o inferiore")];
    // ordine di grandezza della probabilità di default a un anno per classe (medie storiche delle agenzie, arrotondate)
    internal static readonly Dictionary<string, string> PdClasse = new()
    {
        ["AAA"] = "< 0,01%", ["AA"] = "≈ 0,02%", ["A"] = "≈ 0,05%", ["A o superiore"] = "≤ 0,05%", ["BBB"] = "≈ 0,15%", ["BB"] = "≈ 0,6%", ["B"] = "≈ 3%", ["CCC o inferiore"] = "> 20%", ["n.d."] = "n.d."
    };

    /// <summary>Punteggio 1 (migliore) – 5 per soglia: soglie crescenti (valore sotto la soglia i → punteggio i+1).</summary>
    internal static int Punti(decimal x, params decimal[] soglie) { for (var i = 0; i < soglie.Length; i++) if (x < soglie[i]) return i + 1; return soglie.Length + 1; }

    /// <summary>Stime del merito creditizio di una colonna. ccn = attivo a breve − passivo a breve; riserve = capitale e riserve senza l'utile dell'anno.</summary>
    public static RatingAnno Merito(string colonna, decimal totAttivo, decimal ccn, decimal riserve, decimal ebit, decimal pn, decimal debitiTot,
        decimal ebitda, decimal pfn, decimal oneriFinanziari, decimal? dscr)
    {
        decimal? z = totAttivo <= 0 || debitiTot <= 0 ? null
            : 6.56m * ccn / totAttivo + 3.26m * riserve / totAttivo + 6.72m * ebit / totAttivo + 1.05m * pn / debitiTot;
        var zona = z is null ? "n.d." : z > 2.6m ? "sicurezza" : z >= 1.1m ? "zona grigia" : "rischio";
        var classeA = z is null ? "n.d." : FasceAltman.First(f => z.Value + 3.25m >= f.da).classe;
        decimal? icr = oneriFinanziari <= 0 ? null : ebitda / oneriFinanziari;
        var punti = new List<int>
        {
            ebitda <= 0 ? (pfn <= 0 ? 3 : 5) : pfn <= 0 ? 1 : Punti(pfn / ebitda, 1m, 2m, 3m, 4m),
            pn <= 0 ? 5 : pfn <= 0 ? 1 : Punti(pfn / pn, 0.5m, 1m, 1.5m, 2.5m),
            icr is null ? (ebitda > 0 ? 1 : 5) : 6 - Punti(icr.Value, 2m, 4m, 8m, 12m),
        };
        if (dscr is { } d) punti.Add(6 - Punti(d, 1m, 1.2m, 1.5m, 2m));
        var g = (decimal)punti.Average();
        var classeG = g <= 1.5m ? "A o superiore" : g <= 2.5m ? "BBB" : g <= 3.5m ? "BB" : g <= 4.5m ? "B" : "CCC o inferiore";
        return new RatingAnno(colonna, z, zona, classeA, icr, g, classeG, PdClasse[classeG], pn <= 0 || dscr is < 1m);
    }

    /// <summary>
    /// Aggiunge davanti al piano la colonna di consuntivo di un esercizio precedente (es. 2025 dalla contabilità prima del 2026 inserito a mano):
    /// conto economico, stato patrimoniale, indicatori e rating; rendiconto e flussi restano vuoti in quella colonna.
    /// </summary>
    public static Piano ConPrecedente(Piano piano, Piano precedente)
    {
        // righe abbinate per nome: l'esercizio aggiunto può non avere tutte le righe del piano
        List<RigaPiano> U(IReadOnlyList<RigaPiano> a, IReadOnlyList<RigaPiano> b) =>
            a.Select((r, i) => r with { valori = [(b.FirstOrDefault(x => x.voce == r.voce) ?? (i < b.Count ? b[i] : null))?.valori[0] ?? 0m, .. r.valori] }).ToList();
        var ind = piano.indicatori.Select((x, i) => x with { valori = [precedente.indicatori[i].valori[0], .. x.valori] }).ToList();
        // crescita dei ricavi del primo consuntivo di piano sull'esercizio aggiunto
        var ric = piano.contoEconomico.First(x => x.voce.StartsWith("Ricavi delle")).valori[0];
        var ricP = precedente.contoEconomico.First(x => x.voce.StartsWith("Ricavi delle")).valori[0];
        var ic = ind.FindIndex(x => x.nome == "Crescita dei ricavi");
        if (ic >= 0) { var v = ind[ic].valori.ToArray(); v[1] = ricP == 0 ? null : (ric - ricP) / ricP; ind[ic] = ind[ic] with { valori = v }; }
        var p = piano with
        {
            colonne = [precedente.colonne[0], .. piano.colonne],
            contoEconomico = U(piano.contoEconomico, precedente.contoEconomico),
            statoPatrimoniale = U(piano.statoPatrimoniale, precedente.statoPatrimoniale),
            rendiconto = piano.rendiconto.Select(r => r with { valori = [0m, .. r.valori] }).ToList(),
            flussi = piano.flussi.Select(r => r with { valori = [0m, .. r.valori] }).ToList(),
            indicatori = ind,
            rating = [precedente.rating[0], .. piano.rating],
            storici = piano.storici + 1,
        };
        p.scenari.AddRange(piano.scenari);
        return p;
    }

    /// <summary>Punti di forza del piano, solo quelli veri sui numeri (per il documento destinato alla banca).</summary>
    public static List<string> PuntiDiForza(Piano p)
    {
        var it = System.Globalization.CultureInfo.GetCultureInfo("it-IT");
        string E(decimal x) => (x / 1_000_000m).ToString("N2", it) + " mln €";
        decimal[] R(IReadOnlyList<RigaPiano> r, Func<string, bool> f) => r.First(x => f(x.voce)).valori;
        var u = p.colonne.Count - 1; var b0 = p.storici - 1;   // b0 = bilancio di partenza (es. 2026)
        var ric = R(p.contoEconomico, x => x.StartsWith("Ricavi delle")); var ebitda = R(p.contoEconomico, x => x.StartsWith("EBITDA"));
        var vp = R(p.contoEconomico, x => x == "Valore della produzione"); var utile = R(p.contoEconomico, x => x.StartsWith("Utile"));
        var pn = R(p.statoPatrimoniale, x => x == "Patrimonio netto"); var deb = R(p.statoPatrimoniale, x => x.StartsWith("Debiti finanziari"));
        var pfn = p.indicatori.First(i => i.nome == "Posizione finanziaria netta").valori;
        var dscr = p.indicatori.First(i => i.nome.StartsWith("DSCR")).valori.Skip(1).Where(x => x is not null).Select(x => x!.Value).ToList();
        var f = new List<string>();
        if (ric[u] > ric[b0]) f.Add($"Crescita dei ricavi: da {E(ric[b0])} nel {p.annoBilancio} a {E(ric[u])} nel {p.anni[^1]} (+{((ric[u] - ric[b0]) / Math.Max(Math.Abs(ric[b0]), 1m) * 100).ToString("N1", it)}%).");
        if (ebitda[u] > 0 && ebitda.Skip(1).All(x => x > 0)) f.Add($"Margine operativo lordo positivo in tutti gli anni di piano: EBITDA di {E(ebitda[u])} nel {p.anni[^1]}, pari al {(vp[u] == 0 ? 0 : ebitda[u] / vp[u] * 100).ToString("N1", it)}% del valore della produzione.");
        if (utile.Skip(1).All(x => x > 0)) f.Add($"Utile in ogni anno di piano, fino a {E(utile[u])} nel {p.anni[^1]}.");
        if (pn[u] > pn[b0]) f.Add($"Rafforzamento patrimoniale: il patrimonio netto passa da {E(pn[b0])} a {E(pn[u])}.");
        if (deb[u] < deb[b0]) f.Add($"Riduzione dell'indebitamento: i debiti finanziari scendono da {E(deb[b0])} a {E(deb[u])}.");
        if (pfn[u] is { } pu && pu < (pfn[b0] ?? 0)) f.Add(pu < 0 ? $"Posizione finanziaria netta positiva (cassa superiore ai debiti) a fine {p.anni[^1]}: {E(-pu)}." : $"Posizione finanziaria netta in miglioramento, da {E(pfn[b0] ?? 0)} a {E(pu)}.");
        if (dscr.Count > 0 && dscr.Min() >= 1.2m) f.Add($"Servizio del debito sostenibile: DSCR minimo del piano {dscr.Min().ToString("N2", it)}, sopra la soglia di 1,2.");
        if (p.prospetto.totali.All(t => t.cassaFine > 0)) f.Add($"Cassa positiva a fine di ogni anno, con un minimo di {E(p.prospetto.totali.Min(t => t.cassaFine))}.");
        if (p.rating.Count > 1 && p.rating[^1].griglia < p.rating[b0].griglia) f.Add($"Merito creditizio stimato in miglioramento: dalla classe {p.rating[b0].classeGriglia} del {p.annoBilancio} alla classe {p.rating[^1].classeGriglia} del {p.anni[^1]} (stima, vedi la sezione sul rating).");
        return f;
    }
}
