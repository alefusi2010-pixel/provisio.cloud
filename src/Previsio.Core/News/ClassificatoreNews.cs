using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Previsio.Core.News;

public sealed record Valutazione(int Punteggio, IReadOnlyList<string> Argomenti, IReadOnlyList<string> AreeImpatto, bool ImpattoSoftware)
{
    public bool Pertinente => Punteggio >= ClassificatoreNews.SogliaPertinenza;
}

/// <summary>
/// Decide quanto una notizia è rilevante per chi tiene la contabilità di un'azienda e se tocca una funzione di Previsio.
/// Regole per parole chiave, sul testo senza accenti e in minuscolo: semplici da leggere e da correggere.
/// </summary>
public static class ClassificatoreNews
{
    /// <summary>Sotto questo punteggio la notizia non va nel box né in archivio (resta solo con "mostra anche le meno rilevanti").</summary>
    public const int SogliaPertinenza = 4;

    static Regex R(string p) => new(p, RegexOptions.Compiled | RegexOptions.CultureInvariant);

    static readonly (string Nome, int Peso, Regex Re)[] Argomenti =
    [
        ("Fatturazione elettronica", 5, R(@"fattur\w* elettronic|\bsdi\b|sistema di interscambio|e-fattur|esterometro|autofattur|corrispettivi (telematic|elettronic)|scontrino elettronico|documento commerciale")),
        ("IVA", 4, R(@"\biva\b|aliquot|split payment|scissione dei pagamenti|reverse charge|inversione contabile|plafond|esportator\w* abitual|operazioni intracomunitari|\bintrastat\b")),
        ("Liquidazioni e LIPE", 4, R(@"liquidazion\w* (periodic|iva|trimestral|mensil)|\blipe\b|dichiarazione (annuale )?iva|acconto iva")),
        ("Ritenute e CU", 4, R(@"ritenut\w* d.acconto|ritenut|certificazion\w* unic|\bcu 20\d\d|\b770\b|sostitut\w* d.imposta")),
        ("F24 e versamenti", 4, R(@"\bf24\b|codic\w* tribut|ravvediment|interess\w* legal|tasso (di interesse )?legale|rateizz|versament\w* (unitari|delle imposte|iva|ritenute)")),
        ("Legge di bilancio e decreti", 4, R(@"legge di bilancio|manovra|decreto fiscale|collegato fiscale|milleproroghe|riforma fiscale|delega fiscale|decreto legislativo|d\.\s?lgs")),
        ("Bilancio e principi contabili", 3, R(@"\boic\b|principi contabili|xbrl|tassonomi|nota integrativa|bilancio d.esercizio|bilanci\w* (delle societa|di esercizio|abbreviat|micro)|deposito (del )?bilancio|registro (delle )?imprese")),
        ("Cespiti e ammortamenti", 4, R(@"ammortament|cespit|beni strumentali|iperammort|superammort|maggiorazione del costo|transizione [45]\.0|beni materiali e immateriali")),
        ("Scadenze e proroghe", 3, R(@"scadenz|proroga|prorogat|termin\w* di (presentazione|versamento)|calendario fiscale|differimento")),
        ("Imposta di bollo", 3, R(@"imposta di bollo|bollo virtuale|marca da bollo")),
        ("Imposte sui redditi", 2, R(@"\birpef\b|\bires\b|\birap\b|imposte sui redditi|dichiarazion\w* dei redditi|modello redditi|\b730\b|cedolare|flat tax|regime forfettari")),
        ("Crediti d'imposta e agevolazioni", 2, R(@"credit\w* d.imposta|agevolazion|incentiv|bonus|detrazion|deduzion|super deduzione")),
        ("Riscossione e controlli", 2, R(@"cartell\w* (di pagamento|esattorial)|rottamazion|definizione agevolata|riscossione|concordato preventivo biennale|\bcpb\b|adempimento collaborativo|accertament|sanzion")),
        ("Pagamenti e tracciabilità", 2, R(@"pagopa|\bsepa\b|tracciabilit|pagamenti elettronici|\bpos\b|contanti")),
        ("Prassi dell'Agenzia", 2, R(@"circolar\w* n|risoluzion\w* n|provvediment\w* (del direttore|direttoriale)|risposta n\.|risposte agli interpelli|interpell|principio di diritto|faq")),
    ];

    /// <summary>Parole che dicono "fisco" senza un argomento preciso: contano poco ma servono a filtrare i feed generalisti.</summary>
    static readonly Regex Fisco = R(@"fiscal|fisco|\btribut|\bimpost|tassazion|\btasse?\b|contribuent|agenzia delle entrate|erario|economia e delle finanze|dipartimento delle finanze|commercialist|partita iva");

    /// <summary>Notizie istituzionali senza interesse contabile: abbassano il punteggio.</summary>
    static readonly Regex Fuori = R(@"concors|phishing|truffa|falso sito|falsi sms|bando di gara|bandi di gara|assunzion|graduatori|arrestat|natale|solidal|psicoterapi|universita|onorificenz|nomin\w* (del|dei|della) (presidente|direttore|commissari)|sciopero|incontro con|visita (del|della)|premiazion|cerimonia|museo|cultura|aste? (dei )?bot|titoli di stato|btp|emission\w* (di )?titoli");

    static readonly (string Area, Regex Re)[] Aree =
    [
        ("Fatture attive e passive (SDI)", R(@"fattur\w* elettronic|\bsdi\b|sistema di interscambio|specifiche tecniche|tipo documento|\btd\s?\d\d\b|codic\w* natura|tracciato|formato xml|esterometro|autofattur|fattur\w* differit|note di (credito|variazione)")),
        ("Registri IVA e liquidazioni", R(@"aliquot|liquidazion|\blipe\b|registr\w* iva|split payment|scissione dei pagamenti|reverse charge|inversione contabile|esigibilit|plafond|dichiarazione (annuale )?iva|acconto iva|detrazione (dell.)?iva|pro rata")),
        ("Ritenute e CU", R(@"ritenut|certificazion\w* unic|\b770\b|sostitut\w* d.imposta")),
        ("Modelli F24", R(@"\bf24\b|codic\w* tribut|tasso (di interesse )?legale|interess\w* legal|ravvediment")),
        ("Bilancio CEE e piano dei conti", R(@"\boic\b|principi contabili|xbrl|tassonomi|schem\w* di bilancio|nota integrativa|piano dei conti|bilancio d.esercizio|bilanci\w* abbreviat")),
        ("Cespiti e ammortamenti", R(@"ammortament|coefficient|cespit|beni strumentali|iperammort|superammort|maggiorazione del costo")),
        ("Banche, SEPA e pagamenti", R(@"\bsepa\b|\bsdd\b|addebit\w* diretti|bonific|pagopa|tracciabilit|\bcbi\b|pagamenti elettronici")),
        ("Imposta di bollo", R(@"imposta di bollo|bollo virtuale")),
        ("Scadenzario e solleciti", R(@"interess\w* di mora|ritardati pagamenti|termini di pagamento")),
    ];

    /// <summary>Segnali che la regola cambia (non è solo un approfondimento).</summary>
    static readonly Regex Cambio = R(@"nuov|modific|aggiornament|aggiornat|cambi|introdott|introduc|decorr|dal 1|dal primo|a partire|specifiche tecniche|provvediment|decreto|\blegge\b|circolare|risoluzione|approvat|prorog|soglia|aliquot|tasso|codic\w* tribut|istituit|obbligo|obbligator|semplificazion|abrogat|soppress");

    public static string Normalizza(string s)
    {
        var d = s.Replace('’', '\'').Replace('‘', '\'').ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var b = new StringBuilder(d.Length);
        foreach (var ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) b.Append(ch);
        return b.ToString().Normalize(NormalizationForm.FormC);
    }

    public static Valutazione Valuta(string titolo, string? sommario, int pesoFonte = 0)
    {
        var t = Normalizza(titolo + " . " + (sommario ?? ""));
        var tit = Normalizza(titolo);
        var argomenti = new List<string>();
        var punti = pesoFonte;
        foreach (var (nome, peso, re) in Argomenti)
            if (re.IsMatch(t))
            {
                argomenti.Add(nome);
                punti += peso + (re.IsMatch(tit) ? 1 : 0); // nel titolo conta di più
            }
        if (Fisco.IsMatch(t)) punti += 2;
        if (Fuori.IsMatch(t)) punti -= 6;
        // una risposta a interpello riguarda di solito un caso singolo: vale meno di una circolare
        // e non cambia le regole per tutti: non segnala modifiche al software
        var casoSingolo = Regex.IsMatch(tit, @"^interpello|\(risposta n\.|^principio di diritto");
        if (casoSingolo) punti -= 4;

        var aree = Aree.Where(a => a.Re.IsMatch(t)).Select(a => a.Area).ToList();
        var impatto = !casoSingolo && aree.Count > 0 && punti >= SogliaPertinenza && Cambio.IsMatch(t);
        return new Valutazione(Math.Max(0, punti), argomenti, impatto ? aree : [], impatto);
    }
}
