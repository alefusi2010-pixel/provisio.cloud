using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace Previsio.Web.Ruffini;

/// <summary>Il testo di studio di un materiale come documento Word (.docx), da scaricare e usare per ripassare.</summary>
public static class RuffiniDocumento
{
    /// <summary>
    /// Righe "## titolo" e "--- ... ---" diventano titoli, "- voce" elenchi, il resto paragrafi.
    /// </summary>
    public static byte[] Word(string titolo, string testo)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new Body();
            body.Append(Paragrafo(titolo, grassetto: true, dimensione: 32, spazioDopo: 240));
            foreach (var r in testo.Replace("\r", "").Split('\n'))
            {
                var riga = r.TrimEnd();
                if (riga.Length == 0) continue;
                var t = riga.TrimStart();
                if (t.StartsWith("--- ") && t.EndsWith(" ---") && t.Length > 8)
                    body.Append(Paragrafo(t[4..^4], grassetto: true, dimensione: 28, spazioPrima: 240));
                else if (t.StartsWith('#'))
                    body.Append(Paragrafo(t.TrimStart('#').Trim(), grassetto: true, dimensione: 24, spazioPrima: 160));
                else if (t.StartsWith("- ") || t.StartsWith("* ") || t.StartsWith("• "))
                    body.Append(Paragrafo("• " + t[2..].Trim(), rientro: 360));
                else
                    body.Append(Paragrafo(t.Replace("**", "")));
            }
            body.Append(new SectionProperties(new PageMargin { Top = 1134, Bottom = 1134, Left = 1134U, Right = 1134U }));
            main.Document = new Document(body);
            main.Document.Save();
        }
        return ms.ToArray();
    }

    static Paragraph Paragrafo(string testo, bool grassetto = false, int dimensione = 22, int spazioPrima = 0, int spazioDopo = 80, int rientro = 0)
    {
        var rp = new RunProperties(new RunFonts { Ascii = "Calibri", HighAnsi = "Calibri" }, new FontSize { Val = dimensione.ToString() });
        if (grassetto) rp.Append(new Bold());
        var pp = new ParagraphProperties(new SpacingBetweenLines { Before = spazioPrima.ToString(), After = spazioDopo.ToString() });
        if (rientro > 0) pp.Append(new Indentation { Left = rientro.ToString() });
        return new Paragraph(pp, new Run(rp, new Text(testo) { Space = SpaceProcessingModeValues.Preserve }));
    }
}
