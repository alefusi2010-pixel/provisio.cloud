using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Berp;

/// <summary>Periodo di competenza riconosciuto: primo e ultimo giorno, come è stato trovato (campi della riga, descrizione, data fattura) e il testo che lo indica.</summary>
public sealed record PeriodoCompetenza(DateTime da, DateTime a, string come, string? testo);

/// <summary>Una riga (o una fattura senza righe) con il periodo riconosciuto e le quote per mese (chiave «aaaa-mm»).</summary>
public sealed record RigaCompetenza(int fatturaId, string numero, DateTime data, string? cliente, string tipoDocumento, string? descrizione,
    decimal importo, DateTime da, DateTime a, string come, string? testo, Dictionary<string, decimal> quote);

/// <summary>Mese della sezione: fatturato del mese e come si divide per competenza.</summary>
public sealed record MeseCompetenza(string mese, decimal fatturato, decimal delMese, decimal mesiSuccessivi, decimal mesiPrecedenti,
    decimal daFatturePrecedenti, decimal daFattureSuccessive, decimal competenza, decimal? percentuale, decimal senzaPeriodo, int fatture, int fattureSenzaPeriodo);

public sealed record RisultatoCompetenza(string dal, List<MeseCompetenza> mesi, List<RigaCompetenza> righe, int fattureLette, int righeLette, DateTime calcolatoIl);

/// <summary>
/// Fatturato per competenza mese per mese (sezione della pagina CFO, solo ADMIN, richiesta di paolo 18/12/2026).
/// Per ogni riga delle fatture attive di BERP il periodo di competenza viene da competenzaDa/competenzaA della riga, se ci sono,
/// altrimenti dalla descrizione (date «dal … al …», mesi per nome o in cifre, trimestri, semestri, «anno 2026»), altrimenti è il mese della fattura.
/// L'importo è l'imponibile della fattura (IVA esclusa, note di credito TD04 in negativo), diviso tra le righe in proporzione al loro valore,
/// poi tra i mesi del periodo: in parti uguali se il periodo è fatto di mesi interi, altrimenti in proporzione ai giorni.
/// Sola lettura: non scrive niente.
/// </summary>
public static class CompetenzaFatture
{
    public const string DaCampi = "periodo della riga", DaDescrizione = "descrizione", DaData = "data fattura";
    /// <summary>Stati che non sono fatture valide (bozze e scartate dallo SDI).</summary>
    static readonly string[] StatiEsclusi = ["BOZZA", "SCARTATA", "RIFIUTATA"];

    static readonly (string re, int m)[] MesiNomi =
    [
        ("gen(?:naio|n)?", 1), ("feb(?:braio|b)?", 2), ("mar(?:zo)?", 3), ("apr(?:ile)?", 4), ("mag(?:gio)?", 5), ("giu(?:gno)?", 6),
        ("lug(?:lio)?", 7), ("ago(?:sto)?", 8), ("set(?:tembre|t)?", 9), ("ott(?:obre)?", 10), ("nov(?:embre)?", 11), ("dic(?:embre)?", 12),
    ];
    static readonly string[] MesiInteri = ["gennaio", "febbraio", "marzo", "aprile", "maggio", "giugno", "luglio", "agosto", "settembre", "ottobre", "novembre", "dicembre"];
    const string MeseRe = "(gen(?:naio|n)?|feb(?:braio|b)?|mar(?:zo)?|apr(?:ile)?|mag(?:gio)?|giu(?:gno)?|lug(?:lio)?|ago(?:sto)?|set(?:tembre|t)?|ott(?:obre)?|nov(?:embre)?|dic(?:embre)?)";
    const string AnnoRe = @"(?:'|’)?((?:19|20)\d{2}|\d{2})";

    static readonly Regex RData = new(@"(?<![\d/.-])(\d{1,2})[/.-](\d{1,2})[/.-]((?:19|20)\d{2}|\d{2})(?![\d/.-]?\d)|(?<!\d)((?:19|20)\d{2})-(\d{2})-(\d{2})(?!\d)", RegexOptions.Compiled);
    // «ottobre-dicembre 2026», «da ottobre a dicembre 2026», «ott/dic 26», «dicembre 2026 - febbraio 2027»
    static readonly Regex RIntervalloMesi = new($@"\b{MeseRe}\.?(?:\s*{AnnoRe})?\s*(?:-|–|/|\ba\b|\bal\b)\s*{MeseRe}\.?\s*[-/.]?\s*{AnnoRe}\b", RegexOptions.Compiled);
    static readonly Regex RMeseAnno = new($@"\b{MeseRe}\.?\s*[-/.]?\s*{AnnoRe}\b", RegexOptions.Compiled);
    static readonly Regex RMeseIntero = new(@"\b(gennaio|febbraio|marzo|aprile|maggio|giugno|luglio|agosto|settembre|ottobre|novembre|dicembre)\b", RegexOptions.Compiled);
    static readonly Regex RMeseCifre = new(@"(?<![\d/.-])(0?[1-9]|1[0-2])[/.-]((?:19|20)\d{2})(?![\d/.-]?\d)|(?<![\d/.-])((?:19|20)\d{2})[/.-](0[1-9]|1[0-2])(?![\d/.-]?\d)", RegexOptions.Compiled);
    static readonly Regex RPeriodoN = new(@"\b(?:([1-6])\s*(?:°|o|º)?|(i{1,3}|iv|v|vi)|(primo|secondo|terzo|quarto|quinto|sesto))\s*(trim(?:estre|\.)?|bim(?:estre|\.)?|sem(?:estre|\.)?|quadrim(?:estre|\.)?)\s*(?:del(?:l'anno)?\s*|anno\s*|[-/]?\s*)((?:19|20)\d{2})?\b", RegexOptions.Compiled);
    static readonly Regex RQ = new(@"\bq([1-4])\s*[-/]?\s*((?:19|20)\d{2})\b", RegexOptions.Compiled);
    // «dal 15/11 al 15/12», «dal 15 novembre al 15 dicembre 2026», «dal 1° nov. al 30 nov. 26»: date senza anno o con il mese in lettere
    const string GiornoRe = $@"(\d{{1,2}})(?:°|º)?\s*(?:[/.-]\s*(\d{{1,2}})|\s+{MeseRe}\.?)(?:\s*[/.-]?\s*((?:19|20)\d{{2}}|\d{{2}})(?!\d))?";
    static readonly Regex RDalAl = new($@"\b(?:dal|da)\s*(?:giorno\s*)?{GiornoRe}\s*(?:\bal\b|\ba\b|-|–)\s*(?:giorno\s*)?{GiornoRe}", RegexOptions.Compiled);
    // «dal 15/09/2026», «a partire dal 15/09/2026», «con decorrenza 15/09/2026»: solo l'inizio del periodo
    static readonly Regex RSoloDal = new(@"\b(?:dal|a\s+partire\s+dal|con\s+decorrenza(?:\s+dal)?|decorrenza(?:\s+dal)?)\s*(?:giorno\s*)?$", RegexOptions.Compiled);
    static readonly Regex RAnno = new(@"\b(?:anno|annualita|annuale|annuo|annua|esercizio)\s*(?:solare\s*)?((?:19|20)\d{2})\b", RegexOptions.Compiled);

    static int Mese(string s) { foreach (var (re, m) in MesiNomi) if (Regex.IsMatch(s, "^" + re + "$")) return m; return 0; }
    static int Anno(string s) => s.Length == 2 ? 2000 + int.Parse(s) : int.Parse(s);
    static DateTime Fine(int y, int m) => new(y, m, DateTime.DaysInMonth(y, m));
    static string Chiave(DateTime d) => d.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>Anno di un mese scritto senza anno: quello più vicino alla data della fattura.</summary>
    static int AnnoVicino(int mese, DateTime data)
    {
        var best = data.Year; var dist = int.MaxValue;
        for (var y = data.Year - 1; y <= data.Year + 1; y++) { var d = Math.Abs((y - data.Year) * 12 + mese - data.Month); if (d < dist) { dist = d; best = y; } }
        return best;
    }

    static string Normalizza(string s)
    {
        var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d) if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    static bool Plausibile(DateTime da, DateTime a, DateTime data) => da <= a && (a - da).TotalDays <= 366 * 3 + 1 && Math.Abs((da - data).TotalDays) <= 366 * 3;

    static DateTime? Data(Match m)
    {
        try
        {
            if (m.Groups[1].Success) return new DateTime(Anno(m.Groups[3].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[1].Value));
            return new DateTime(int.Parse(m.Groups[4].Value), int.Parse(m.Groups[5].Value), int.Parse(m.Groups[6].Value));
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>Periodo di competenza scritto nella descrizione; null se non c'è.</summary>
    public static PeriodoCompetenza? DaTesto(string? descrizione, DateTime dataFattura)
    {
        if (string.IsNullOrWhiteSpace(descrizione)) return null;
        var t = Normalizza(descrizione);

        // 1. due date: «dal 01/10/2026 al 31/12/2026», «periodo 01.10.26 - 31.10.26»
        var date = RData.Matches(t).Select(m => (m, d: Data(m))).Where(x => x.d is not null).ToList();
        if (date.Count >= 2)
        {
            var (d1, d2) = (date[0].d!.Value, date[1].d!.Value);
            var (da, a) = d1 <= d2 ? (d1, d2) : (d2, d1);
            if (da != a && Plausibile(da, a, dataFattura)) return new(da, a, DaDescrizione, t.Substring(date[0].m.Index, date[1].m.Index + date[1].m.Length - date[0].m.Index));
        }

        // 1a. «dal … al …» con date senza anno o con il mese in lettere
        if (DalAl(t, dataFattura) is { } dalAl) return dalAl;

        // 1b. solo «dal …» (una data sola, preceduta da «dal», «a partire dal», «decorrenza»): ratei dal giorno indicato alla data della fattura
        if (date.Count > 0 && date.All(x => x.d == date[0].d))
        {
            var prima = t[..date[0].m.Index].TrimEnd();
            if (RSoloDal.Match(prima) is { Success: true } md && SoloDal(date[0].d!.Value, dataFattura) is { } sd)
                return new(sd.da, sd.a, DaDescrizione, t[md.Index..(date[0].m.Index + date[0].m.Length)]);
        }

        // 2. mesi: intervalli e mesi singoli, anche più di uno («ottobre e novembre 2026»)
        var mesi = new SortedSet<DateTime>(); var testi = new List<string>();
        var resto = t;
        foreach (Match m in RIntervalloMesi.Matches(t))
        {
            int m1 = Mese(m.Groups[1].Value), m2 = Mese(m.Groups[3].Value), y2 = Anno(m.Groups[4].Value);
            var y1 = m.Groups[2].Success ? Anno(m.Groups[2].Value) : m1 <= m2 ? y2 : y2 - 1;
            if (m1 == 0 || m2 == 0) continue;
            var da = new DateTime(y1, m1, 1); var a = new DateTime(y2, m2, 1);
            if (!Plausibile(da, Fine(y2, m2), dataFattura)) continue;
            for (var d = da; d <= a; d = d.AddMonths(1)) mesi.Add(d);
            testi.Add(m.Value); resto = resto.Replace(m.Value, " ");
        }
        foreach (Match m in RMeseAnno.Matches(resto))
        {
            var mm = Mese(m.Groups[1].Value); if (mm == 0) continue;
            // un'abbreviazione seguita da due cifre può essere altro («set 12», «mar 10»): per le abbreviazioni serve l'anno a 4 cifre o un separatore
            var abbreviato = !MesiInteri.Contains(m.Groups[1].Value);
            if (abbreviato && m.Groups[2].Value.Length == 2 && !Regex.IsMatch(m.Value, @"[-/.'’]")) continue;
            var d = new DateTime(Anno(m.Groups[2].Value), mm, 1);
            if (!Plausibile(d, Fine(d.Year, d.Month), dataFattura)) continue;
            mesi.Add(d); testi.Add(m.Value); resto = resto.Replace(m.Value, " ");
        }
        foreach (Match m in RMeseCifre.Matches(resto))
        {
            var (mm, yy) = m.Groups[1].Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : (int.Parse(m.Groups[4].Value), int.Parse(m.Groups[3].Value));
            var d = new DateTime(yy, mm, 1);
            if (!Plausibile(d, Fine(yy, mm), dataFattura)) continue;
            mesi.Add(d); testi.Add(m.Value); resto = resto.Replace(m.Value, " ");
        }
        // mesi scritti per intero senza anno («canone di ottobre»): l'anno più vicino alla data della fattura
        if (mesi.Count == 0)
            foreach (Match m in RMeseIntero.Matches(resto))
            {
                var mm = Array.IndexOf(MesiInteri, m.Groups[1].Value) + 1;
                mesi.Add(new DateTime(AnnoVicino(mm, dataFattura), mm, 1)); testi.Add(m.Value);
            }
        if (mesi.Count > 0)
        {
            var da = mesi.Min; var a = mesi.Max;
            // mesi non consecutivi: il periodo va dal primo all'ultimo, le quote solo sui mesi citati (vedi Quote)
            return new(da, Fine(a.Year, a.Month), DaDescrizione, string.Join(" · ", testi));
        }

        // 3. trimestri, bimestri, quadrimestri, semestri: «4° trimestre 2026», «II semestre», «Q4 2026»
        var p = RPeriodoN.Match(t);
        if (p.Success)
        {
            var n = p.Groups[1].Success ? int.Parse(p.Groups[1].Value)
                : p.Groups[2].Success ? Array.IndexOf(new[] { "i", "ii", "iii", "iv", "v", "vi" }, p.Groups[2].Value) + 1
                : Array.IndexOf(new[] { "primo", "secondo", "terzo", "quarto", "quinto", "sesto" }, p.Groups[3].Value) + 1;
            var tipo = p.Groups[4].Value;
            var durata = tipo.StartsWith("trim") ? 3 : tipo.StartsWith("bim") ? 2 : tipo.StartsWith("quadrim") ? 4 : 6;
            if (n >= 1 && n * durata <= 12)
            {
                var m1 = (n - 1) * durata + 1;
                var y = p.Groups[5].Success ? int.Parse(p.Groups[5].Value) : AnnoVicino(m1 + durata / 2, dataFattura);
                var da = new DateTime(y, m1, 1); var a = Fine(y, m1 + durata - 1);
                if (Plausibile(da, a, dataFattura)) return new(da, a, DaDescrizione, p.Value.Trim());
            }
        }
        var q = RQ.Match(t);
        if (q.Success)
        {
            int n = int.Parse(q.Groups[1].Value), y = int.Parse(q.Groups[2].Value);
            var da = new DateTime(y, (n - 1) * 3 + 1, 1); var a = Fine(y, n * 3);
            if (Plausibile(da, a, dataFattura)) return new(da, a, DaDescrizione, q.Value);
        }

        // 4. anno intero: «canone anno 2026», «annualità 2027»
        var an = RAnno.Match(t);
        if (an.Success)
        {
            var y = int.Parse(an.Groups[1].Value);
            var da = new DateTime(y, 1, 1); var a = new DateTime(y, 12, 31);
            if (Plausibile(da, a, dataFattura)) return new(da, a, DaDescrizione, an.Value);
        }

        // 5. una sola data con «al»/«fino al» e niente altro: non basta per un periodo, resta il mese della fattura
        return null;
    }

    /// <summary>«dal 15/11 al 15/12», «dal 15 novembre al 15 dicembre 2026»: l'anno mancante è quello scritto nell'altra data o il più vicino alla data della fattura.</summary>
    static PeriodoCompetenza? DalAl(string t, DateTime dataFattura)
    {
        foreach (Match m in RDalAl.Matches(t))
        {
            int g1 = int.Parse(m.Groups[1].Value), g2 = int.Parse(m.Groups[5].Value);
            var m1 = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : Mese(m.Groups[3].Value);
            var m2 = m.Groups[6].Success ? int.Parse(m.Groups[6].Value) : Mese(m.Groups[7].Value);
            if (m1 is < 1 or > 12 || m2 is < 1 or > 12) continue;
            int? a1 = m.Groups[4].Success ? Anno(m.Groups[4].Value) : null, a2 = m.Groups[8].Success ? Anno(m.Groups[8].Value) : null;
            var dopo = m2 * 100 + g2 >= m1 * 100 + g1; // la seconda data cade dopo nello stesso anno
            int y1, y2;
            if (a1 is { } x1 && a2 is { } x2) (y1, y2) = (x1, x2);
            else if (a2 is { } b2) (y1, y2) = (dopo ? b2 : b2 - 1, b2);
            else if (a1 is { } b1) (y1, y2) = (b1, dopo ? b1 : b1 + 1);
            else { y1 = AnnoVicino(m1, dataFattura); y2 = dopo ? y1 : y1 + 1; }
            if (g1 > DateTime.DaysInMonth(y1, m1) || g2 > DateTime.DaysInMonth(y2, m2) || g1 < 1 || g2 < 1) continue;
            var da = new DateTime(y1, m1, g1); var a = new DateTime(y2, m2, g2);
            if (da < a && Plausibile(da, a, dataFattura)) return new(da, a, DaDescrizione, m.Value.Trim());
        }
        return null;
    }

    /// <summary>
    /// Periodo con il solo inizio («dal»): i ratei vanno dal giorno indicato alla data della fattura (competenza maturata fino alla fatturazione),
    /// divisi per giorni da Quote. Se «dal» è il giorno della fattura o dopo (fatturazione anticipata), resta il mese di «dal».
    /// </summary>
    static (DateTime da, DateTime a)? SoloDal(DateTime dal, DateTime dataFattura)
    {
        dal = dal.Date; var df = dataFattura.Date;
        var (da, a) = dal < df ? (dal, df) : (dal, Fine(dal.Year, dal.Month));
        return Plausibile(da, a, dataFattura) ? (da, a) : null;
    }

    /// <summary>Periodo di una riga: campi competenzaDa/competenzaA, poi la descrizione, poi il mese della fattura.</summary>
    public static PeriodoCompetenza Periodo(DateTime? competenzaDa, DateTime? competenzaA, string? descrizione, DateTime dataFattura)
    {
        // solo competenzaDa: ratei dal giorno indicato alla data della fattura
        if (competenzaDa is { } solo && competenzaA is null && SoloDal(solo, dataFattura) is { } sd)
            return new(sd.da, sd.a, DaCampi, $"dal {solo:dd/MM/yyyy} (fino alla data della fattura)");
        if (competenzaDa is { } cd || competenzaA is not null)
        {
            var da = (competenzaDa ?? competenzaA!.Value).Date; var a = (competenzaA ?? competenzaDa!.Value).Date;
            if (a < da) (da, a) = (a, da);
            if (Plausibile(da, a, dataFattura)) return new(da, a, DaCampi, $"{da:dd/MM/yyyy} – {a:dd/MM/yyyy}");
        }
        return DaTesto(descrizione, dataFattura) ?? new(new DateTime(dataFattura.Year, dataFattura.Month, 1), Fine(dataFattura.Year, dataFattura.Month), DaData, null);
    }

    /// <summary>
    /// Quote per mese: periodo di mesi interi = parti uguali (solo i mesi citati, se la descrizione ne cita alcuni non consecutivi);
    /// altrimenti in proporzione ai giorni contati come differenza tra le date (dal 15/11 al 15/12 = 30 giorni, 15 a novembre). Gli arrotondamenti finiscono sull'ultimo mese, così la somma è l'importo.
    /// </summary>
    public static Dictionary<string, decimal> Quote(decimal importo, PeriodoCompetenza p)
    {
        var ris = new Dictionary<string, decimal>();
        var interi = p.da.Day == 1 && p.a.Day == DateTime.DaysInMonth(p.a.Year, p.a.Month);
        var mesi = new List<(DateTime m, decimal peso)>();
        for (var m = new DateTime(p.da.Year, p.da.Month, 1); m <= p.a; m = m.AddMonths(1))
        {
            if (interi) { mesi.Add((m, 1)); continue; }
            // giorni come differenza tra le date (il giorno di inizio non si conta): «dal 15/11 al 15/12» = 15 giorni a novembre e 15 a dicembre
            var prima = m.AddDays(-1) < p.da ? p.da : m.AddDays(-1); var fine = Fine(m.Year, m.Month) > p.a ? p.a : Fine(m.Year, m.Month);
            var gg = (fine - prima).Days;
            if (gg > 0 || p.da == p.a) mesi.Add((m, Math.Max(gg, 1)));
        }
        if (interi && p.come == DaDescrizione && p.testo is { } tx && tx.Contains(" · "))
        {
            // mesi citati uno per uno («ottobre 2026 · dicembre 2026»): solo quelli
            var citati = DaTestoMesi(tx, p.da);
            if (citati.Count > 0) mesi = mesi.Where(x => citati.Contains(x.m)).ToList();
        }
        var tot = mesi.Sum(x => x.peso); var resto = importo;
        for (var i = 0; i < mesi.Count; i++)
        {
            var v = i == mesi.Count - 1 ? resto : Math.Round(importo * mesi[i].peso / tot, 2);
            ris[Chiave(mesi[i].m)] = v; resto -= v;
        }
        return ris;
    }

    static HashSet<DateTime> DaTestoMesi(string testi, DateTime rif)
    {
        var set = new HashSet<DateTime>();
        foreach (var parte in testi.Split(" · "))
        {
            var p = DaTesto(parte, rif);
            if (p is null) continue;
            for (var m = new DateTime(p.da.Year, p.da.Month, 1); m <= p.a; m = m.AddMonths(1)) set.Add(m);
        }
        return set;
    }

    sealed record FatturaDb(int id, string numeroCompleto, DateTime data, string? ragioneSociale, string tipoDocumento, decimal imponibile, string? origine, string? note);
    sealed record RigaDb(int fatturaId, int numeroLinea, string? descrizione, decimal quantita, decimal prezzoUnitario, decimal scontoPerc, DateTime? competenzaDa, DateTime? competenzaA);

    /// <summary>Primo mese predefinito: ottobre dell'anno in corso (dell'anno prima se ottobre non è ancora arrivato).</summary>
    public static DateTime DalPredefinito(DateTime oggi) => new(oggi.Month >= 10 ? oggi.Year : oggi.Year - 1, 10, 1);

    /// <summary>Calcolo puro, senza database (lo usano l'API e le verifiche).</summary>
    public static RisultatoCompetenza Calcola(DateTime dal, DateTime oggi,
        IEnumerable<(int id, string numero, DateTime data, string? cliente, string tipo, decimal imponibile, string? note)> fatture,
        IEnumerable<(int fatturaId, string? descrizione, decimal valore, DateTime? competenzaDa, DateTime? competenzaA)> righe)
    {
        dal = new DateTime(dal.Year, dal.Month, 1);
        var perFattura = righe.GroupBy(r => r.fatturaId).ToDictionary(g => g.Key, g => g.ToList());
        var lista = new List<RigaCompetenza>(); var nFatt = 0; var nRighe = 0;
        foreach (var f in fatture)
        {
            nFatt++;
            var imp = f.tipo == "TD04" ? -Math.Abs(f.imponibile) : f.imponibile;
            var rr = perFattura.TryGetValue(f.id, out var x) && x.Count > 0 ? x : [(f.id, f.note, imp, (DateTime?)null, (DateTime?)null)];
            nRighe += rr.Count;
            // l'imponibile della fattura si divide tra le righe in proporzione al loro valore (sconti, segno delle note di credito e bolli restano coerenti con il totale)
            var somma = rr.Sum(r => r.valore);
            var resto = imp;
            for (var i = 0; i < rr.Count; i++)
            {
                var r = rr[i];
                var quota = i == rr.Count - 1 ? resto : somma == 0 ? Math.Round(imp / rr.Count, 2) : Math.Round(imp * r.valore / somma, 2);
                resto -= quota;
                if (quota == 0) continue;
                var p = Periodo(r.competenzaDa, r.competenzaA, r.descrizione, f.data);
                lista.Add(new(f.id, f.numero, f.data, f.cliente, f.tipo, r.descrizione, quota, p.da, p.a, p.come, p.testo, Quote(quota, p)));
            }
        }
        // mesi: dal primo richiesto al mese di oggi o all'ultimo mese con competenza (al massimo 24 mesi)
        var ultimo = new DateTime(oggi.Year, oggi.Month, 1);
        foreach (var r in lista) foreach (var k in r.quote.Keys) { var d = DateTime.ParseExact(k + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture); if (d > ultimo) ultimo = d; }
        if (ultimo > dal.AddMonths(23)) ultimo = dal.AddMonths(23);
        var mesi = new List<MeseCompetenza>();
        for (var m = dal; m <= ultimo; m = m.AddMonths(1))
        {
            var k = Chiave(m);
            decimal fatt = 0, delMese = 0, succ = 0, prec = 0, daPrec = 0, daSucc = 0, senza = 0;
            var nf = new HashSet<int>(); var ns = new HashSet<int>();
            foreach (var r in lista)
            {
                var km = Chiave(r.data);
                if (km == k)
                {
                    fatt += r.importo; nf.Add(r.fatturaId);
                    if (r.come == DaData) { senza += r.importo; ns.Add(r.fatturaId); }
                    foreach (var (q, v) in r.quote) { var c = string.CompareOrdinal(q, k); if (c == 0) delMese += v; else if (c > 0) succ += v; else prec += v; }
                }
                else if (r.quote.TryGetValue(k, out var v))
                {
                    if (string.CompareOrdinal(km, k) < 0) daPrec += v; else daSucc += v;
                }
            }
            mesi.Add(new(k, fatt, delMese, succ, prec, daPrec, daSucc, delMese + daPrec + daSucc, fatt == 0 ? null : Math.Round(delMese / fatt, 4), senza, nf.Count, ns.Count));
        }
        // nel dettaglio: le righe con un periodo riconosciuto, fatturate in un mese della sezione o di competenza di uno di quei mesi
        var primo = Chiave(dal); var ult = Chiave(ultimo);
        bool Dentro(string q) => string.CompareOrdinal(q, primo) >= 0 && string.CompareOrdinal(q, ult) <= 0;
        var righeVis = lista.Where(r => r.come != DaData && (Dentro(Chiave(r.data)) || r.quote.Keys.Any(Dentro)))
            .OrderBy(r => r.data).ThenBy(r => r.fatturaId).ToList();
        return new(primo, mesi, righeVis, nFatt, nRighe, DateTime.UtcNow);
    }

    /// <summary>
    /// Legge da berp.FattureAttive e berp.FattureAttiveRighe: tutte le fatture dal primo mese in poi; delle fatture dei 24 mesi prima
    /// solo quelle con righe o note (le altre stanno nel loro mese e non toccano la sezione). Bozze e scartate escluse.
    /// </summary>
    public static async Task<RisultatoCompetenza> CalcolaAsync(Db db, DateTime dal, DateTime oggi)
    {
        dal = new DateTime(dal.Year, dal.Month, 1);
        using var c = await db.ApriAsync();
        var fatt = (await c.QueryAsync<FatturaDb>(@"
            SELECT f.id, f.numeroCompleto, f.data, f.ragioneSociale, f.tipoDocumento, f.imponibile, f.origine, f.note
            FROM berp.FattureAttive f
            WHERE f.riepilogo = 0 AND f.stato NOT IN @esclusi
              AND (f.data >= @dal OR (f.data >= @prima AND (f.note IS NOT NULL OR EXISTS (SELECT 1 FROM berp.FattureAttiveRighe r WHERE r.fatturaId = f.id))))",
            new { dal, prima = dal.AddMonths(-24), esclusi = StatiEsclusi }, commandTimeout: 300)).ToList();
        var righe = (await c.QueryAsync<RigaDb>(@"
            SELECT r.fatturaId, r.numeroLinea, r.descrizione, r.quantita, r.prezzoUnitario, r.scontoPerc, r.competenzaDa, r.competenzaA
            FROM berp.FattureAttiveRighe r JOIN berp.FattureAttive f ON f.id = r.fatturaId
            WHERE f.riepilogo = 0 AND f.stato NOT IN @esclusi AND f.data >= @prima
            ORDER BY r.fatturaId, r.numeroLinea", new { prima = dal.AddMonths(-24), esclusi = StatiEsclusi }, commandTimeout: 300)).ToList();
        var ids = fatt.Select(f => f.id).ToHashSet();
        return Calcola(dal, oggi,
            fatt.Select(f => (f.id, f.numeroCompleto, f.data, f.ragioneSociale, f.tipoDocumento, f.imponibile, f.note)),
            righe.Where(r => ids.Contains(r.fatturaId)).Select(r => (r.fatturaId, r.descrizione, r.quantita * r.prezzoUnitario * (1 - r.scontoPerc / 100m), r.competenzaDa, r.competenzaA)));
    }
}
