using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Previsio.Core.Berp;

public sealed record MovimentoCbi(string DataOperazione, string? DataValuta, decimal Importo, string CausaleAbi, string Riferimento, string Descrizione);

public sealed class EstrattoCbi
{
    public string Formato { get; set; } = "";
    public string? Abi { get; set; }
    public string? Cab { get; set; }
    public string? Conto { get; set; }
    public string? DataSaldoIniziale { get; set; }
    public decimal? SaldoIniziale { get; set; }
    public string? DataSaldoFinale { get; set; }
    public decimal? SaldoFinale { get; set; }
    public List<MovimentoCbi> Movimenti { get; } = [];
    public List<string> Errori { get; } = [];
    public decimal Entrate { get; set; }
    public decimal Uscite { get; set; }
    public decimal? Squadratura { get; set; }
}

/// <summary>
/// Lettura dei flussi bancari CBI: movimenti di rendicontazione "RH" a record fissi di 120 caratteri
/// (record 61 saldo iniziale, 62 movimento, 63 descrizione aggiuntiva, 64 saldo finale) oppure XML camt.053.
/// Stessa logica dell'anteprima di BERP, così i movimenti caricati qui e là hanno le stesse chiavi anti-doppione.
/// </summary>
public static class Cbi
{
    static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
    static string Spazi(string s) => Regex.Replace(s, @"\s+", " ").Trim();

    static int Segno(char c) => c switch
    {
        'C' or '+' => 1,
        'D' or '-' => -1,
        _ => throw new FormatException($"segno '{c}' non valido (atteso D o C)")
    };

    static decimal Importo(string s)
    {
        var t = s.Trim();
        if (t.Length == 0) throw new FormatException("importo mancante");
        if (t.Contains(',')) return decimal.Parse(t.Replace(".", "").Replace(",", "."), CultureInfo.InvariantCulture);
        if (!Regex.IsMatch(t, @"^\d+$")) throw new FormatException($"importo '{t}' non numerico");
        return decimal.Parse(t, CultureInfo.InvariantCulture) / 100m;
    }

    static string? Data(string s)
    {
        var t = s.Trim();
        if (t.Length == 0 || Regex.IsMatch(t, "^0+$")) return null;
        if (!Regex.IsMatch(t, @"^\d{6}$")) throw new FormatException($"data '{t}' non valida (atteso GGMMAA)");
        return $"20{t[4..6]}-{t[2..4]}-{t[..2]}";
    }

    public static EstrattoCbi Leggi(string testo)
    {
        var e = new EstrattoCbi();
        if (testo.TrimStart().StartsWith('<')) LeggiXml(testo, e); else LeggiRh(testo, e);
        e.Entrate = R2(e.Movimenti.Where(m => m.Importo > 0).Sum(m => m.Importo));
        e.Uscite = R2(-e.Movimenti.Where(m => m.Importo < 0).Sum(m => m.Importo));
        if (e.SaldoIniziale is { } si && e.SaldoFinale is { } sf)
            e.Squadratura = R2(sf - (si + e.Movimenti.Sum(m => m.Importo)));
        return e;
    }

    static void LeggiRh(string testo, EstrattoCbi e)
    {
        e.Formato = "CBI RH (record fissi)";
        var righe = testo.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        if (righe.Count == 1 && righe[0].Length > 120 && righe[0].Length % 120 == 0)
            righe = Enumerable.Range(0, righe[0].Length / 120).Select(i => righe[0].Substring(i * 120, 120)).ToList();

        (string dataOp, string? dataVal, decimal imp, string causale, string rif, string descr)? cor = null;
        var extra = "";
        void Chiudi()
        {
            if (cor is { } c) e.Movimenti.Add(new MovimentoCbi(c.dataOp, c.dataVal, c.imp, c.causale, c.rif, Spazi(c.descr + " " + extra)));
            cor = null; extra = "";
        }
        for (var i = 0; i < righe.Count; i++)
        {
            var r = righe[i];
            if (r.Trim().Length == 0) continue;
            var l = r.PadRight(120);
            var tipo = l.Substring(1, 2);
            try
            {
                switch (tipo)
                {
                    case "61":
                        Chiudi();
                        e.Abi = NullSeVuoto(l.Substring(28, 5)); e.Cab = NullSeVuoto(l.Substring(33, 5)); e.Conto = NullSeVuoto(l.Substring(38, 12));
                        e.DataSaldoIniziale = Data(l.Substring(54, 6));
                        e.SaldoIniziale = Segno(l[60]) * Importo(l.Substring(61, 15));
                        break;
                    case "62":
                        Chiudi();
                        var dop = Data(l.Substring(19, 6)) ?? throw new FormatException("data di registrazione mancante");
                        var imp = Segno(l[25]) * Importo(l.Substring(26, 15));
                        if (imp == 0) throw new FormatException("importo nullo");
                        cor = (dop, Data(l.Substring(13, 6)), imp, l.Substring(41, 2).Trim(), l.Substring(61, 16).Trim(), l.Substring(86, 34).Trim());
                        break;
                    case "63":
                        if (cor is not null) extra += " " + l[13..].TrimEnd();
                        break;
                    case "64":
                        Chiudi();
                        e.DataSaldoFinale = Data(l.Substring(13, 6));
                        e.SaldoFinale = Segno(l[19]) * Importo(l.Substring(20, 15));
                        break;
                    default:
                        Chiudi();
                        break;
                }
            }
            catch (Exception ex)
            {
                e.Errori.Add($"Riga {i + 1} (record {tipo}): {ex.Message}");
                if (tipo == "62") cor = null;
            }
        }
        Chiudi();
        if (e.Movimenti.Count == 0 && e.Errori.Count == 0 && e.SaldoIniziale is null)
            e.Errori.Add("Nessun record 61/62/64: il file non sembra un flusso CBI di movimenti (RH).");
    }

    static string? NullSeVuoto(string s) => s.Trim() is { Length: > 0 } t ? t : null;

    static void LeggiXml(string testo, EstrattoCbi e)
    {
        e.Formato = "CBI XML (camt.053)";
        XDocument doc;
        try { doc = XDocument.Parse(testo); } catch { e.Errori.Add("XML non leggibile"); return; }
        static XElement? Figlio(XElement? x, params string[] nomi)
        {
            foreach (var n in nomi) { x = x?.Elements().FirstOrDefault(c => c.Name.LocalName == n); if (x is null) return null; }
            return x;
        }
        static string? Dt(XElement? x) => (Figlio(x, "Dt")?.Value ?? Figlio(x, "DtTm")?.Value) is { } v ? v[..Math.Min(10, v.Length)] : null;
        static decimal Amt(XElement x) => (Figlio(x, "CdtDbtInd")?.Value == "DBIT" ? -1 : 1) * decimal.Parse(Figlio(x, "Amt")?.Value ?? "0", CultureInfo.InvariantCulture);

        var stmt = doc.Descendants().FirstOrDefault(d => d.Name.LocalName == "Stmt") ?? doc.Descendants().FirstOrDefault(d => d.Name.LocalName == "Rpt");
        if (stmt is null) { e.Errori.Add("Nessun estratto (Stmt) nel file XML."); return; }
        e.Conto = Figlio(stmt, "Acct", "Id", "IBAN")?.Value ?? Figlio(stmt, "Acct", "Id", "Othr", "Id")?.Value;
        if (e.Conto is { Length: 27 } iban && iban.StartsWith("IT")) { e.Abi = iban.Substring(5, 5); e.Cab = iban.Substring(10, 5); }
        foreach (var bal in stmt.Elements().Where(c => c.Name.LocalName == "Bal"))
        {
            var cd = Figlio(bal, "Tp", "CdOrPrtry", "Cd")?.Value;
            if (cd is "OPBD" or "PRCD") { e.SaldoIniziale = Amt(bal); e.DataSaldoIniziale = Dt(Figlio(bal, "Dt")); }
            if (cd == "CLBD") { e.SaldoFinale = Amt(bal); e.DataSaldoFinale = Dt(Figlio(bal, "Dt")); }
        }
        var n = 0;
        foreach (var ntry in stmt.Elements().Where(c => c.Name.LocalName == "Ntry"))
        {
            n++;
            var dop = Dt(Figlio(ntry, "BookgDt"));
            if (dop is null) { e.Errori.Add($"Movimento {n}: data di registrazione mancante"); continue; }
            var parti = new List<string>();
            if (Figlio(ntry, "AddtlNtryInf")?.Value is { Length: > 0 } add) parti.Add(add);
            parti.AddRange(ntry.Descendants().Where(d => d.Name.LocalName == "Ustrd").Select(d => d.Value).Where(v => v.Length > 0));
            var nome = ntry.Descendants().FirstOrDefault(d => d.Name.LocalName == "Nm")?.Value;
            if (!string.IsNullOrEmpty(nome) && !parti.Any(p => p.Contains(nome, StringComparison.OrdinalIgnoreCase))) parti.Insert(0, nome);
            e.Movimenti.Add(new MovimentoCbi(dop, Dt(Figlio(ntry, "ValDt")), Amt(ntry),
                Figlio(ntry, "BkTxCd", "Prtry", "Cd")?.Value ?? "",
                Figlio(ntry, "AcctSvcrRef")?.Value ?? ntry.Descendants().FirstOrDefault(d => d.Name.LocalName == "EndToEndId")?.Value ?? "",
                Spazi(string.Join(" ", parti.Distinct()))));
        }
    }

    /// <summary>Chiavi anti-doppione dei movimenti (uguali a quelle dell'anteprima di BERP).</summary>
    public static List<string> Chiavi(EstrattoCbi e)
    {
        var visti = new Dictionary<string, int>();
        return e.Movimenti.Select(m =>
        {
            var descr = m.Descrizione.Length > 500 ? m.Descrizione[..500] : m.Descrizione;
            var k = $"CBI|{e.Conto}|{m.DataOperazione}|{m.DataValuta}|{m.Importo.ToString("0.00", CultureInfo.InvariantCulture)}|{m.Riferimento}|{descr}";
            visti[k] = visti.GetValueOrDefault(k) + 1;
            return $"{k}|{visti[k]}";
        }).ToList();
    }
}
