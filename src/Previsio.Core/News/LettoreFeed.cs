using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Previsio.Core.News;

public sealed record VoceFeed(string Titolo, string Url, string? Sommario, DateTime PubblicataIl);

/// <summary>Legge un feed RSS 2.0 o Atom e restituisce le notizie con testo pulito (niente HTML) e data in UTC.</summary>
public static partial class LettoreFeed
{
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Tag();
    [GeneratedRegex(@"\s+")] private static partial Regex Spazi();

    public static List<VoceFeed> Leggi(string xml, DateTime? adesso = null)
    {
        var ora = adesso ?? DateTime.UtcNow;
        var doc = XDocument.Parse(xml.TrimStart('﻿', ' ', '\r', '\n', '\t'), LoadOptions.None);
        var voci = new List<VoceFeed>();
        var elementi = doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry");
        foreach (var e in elementi)
        {
            string? Testo(params string[] nomi) => nomi.Select(n => e.Elements().FirstOrDefault(x => x.Name.LocalName == n)?.Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            var titolo = Pulisci(Testo("title"), 1000);
            var link = e.Elements().Where(x => x.Name.LocalName == "link")
                .Select(x => (string?)x.Attribute("href") is { Length: > 0 } h && ((string?)x.Attribute("rel") ?? "alternate") == "alternate" ? h : x.Value)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim()
                ?? Testo("guid")?.Trim();
            if (string.IsNullOrEmpty(titolo) || string.IsNullOrEmpty(link) || !Uri.TryCreate(link, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) continue;
            var sommario = Pulisci(Testo("description", "summary", "encoded", "content"), 1500);
            if (sommario == titolo) sommario = null;
            var data = Data(Testo("pubDate", "date", "published", "updated", "issued")) ?? ora;
            if (data > ora.AddDays(2)) data = ora; // date nel futuro: errore della fonte
            voci.Add(new VoceFeed(titolo, link, string.IsNullOrEmpty(sommario) ? null : sommario, data));
        }
        return voci;
    }

    /// <summary>
    /// Nella Gazzetta Ufficiale il titolo è solo l'atto ("AGENZIA DELLE ENTRATE - PROVVEDIMENTO 20 novembre 2026")
    /// e l'oggetto sta nel sommario: si scambiano, togliendo il codice redazionale finale "(26A06280)".
    /// </summary>
    public static VoceFeed OggettoComeTitolo(VoceFeed v)
    {
        if (string.IsNullOrWhiteSpace(v.Sommario)) return v;
        var oggetto = Regex.Replace(v.Sommario, @"\s*\(\d{2}[A-Z]\d{5}\)\s*$", "").Trim();
        return oggetto.Length < 8 ? v : v with { Titolo = Pulisci(oggetto, 1000), Sommario = v.Titolo };
    }

    public static string Pulisci(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        // alcune fonti mettono l'HTML già codificato (&lt;p&gt;): si decodifica, si tolgono i tag e si decodifica di nuovo
        var t = WebUtility.HtmlDecode(Tag().Replace(WebUtility.HtmlDecode(s), " "));
        t = Spazi().Replace(t, " ").Trim();
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }

    static readonly string[] FormatiData = ["ddd, d MMM yyyy HH:mm:ss zzz", "ddd, d MMM yyyy HH:mm:ss 'GMT'", "ddd, d MMM yyyy HH:mm zzz", "d MMM yyyy HH:mm:ss zzz", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd"];

    public static DateTime? Data(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        // fusi orari scritti per nome (GMT, UT, CET...) → offset numerico
        s = Regex.Replace(s, @"\s(GMT|UT|UTC|Z)$", " +0000");
        s = Regex.Replace(s, @"\sCEST$", " +0200");
        s = Regex.Replace(s, @"\sCET$", " +0100");
        if (DateTimeOffset.TryParseExact(s, FormatiData, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var d)
            || DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out d))
            return d.UtcDateTime;
        try { return XmlConvert.ToDateTime(s, XmlDateTimeSerializationMode.Utc); } catch { return null; }
    }
}
