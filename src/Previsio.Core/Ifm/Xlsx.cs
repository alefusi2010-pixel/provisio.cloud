using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Previsio.Core.Ifm;

/// <summary>Una cella letta da un file .xlsx: il testo come è salvato nel file e se è un numero (anche una data Excel).</summary>
public readonly record struct CellaXlsx(string Testo, bool Numero);

/// <summary>Un foglio da scrivere: intestazioni, righe e quali colonne sono date (scritte come date Excel).</summary>
public sealed record FoglioXlsx(string Nome, IReadOnlyList<string> Intestazioni, IReadOnlyList<object?[]> Righe, IReadOnlySet<int>? ColonneData = null, double Larghezza = 16);

/// <summary>
/// Lettura e scrittura minime dei file Excel .xlsx (Office Open XML) senza pacchetti esterni: bastano per il modello
/// dei finanziamenti del cruscotto IFM (fogli semplici, prima riga = intestazioni). Niente formule né formattazioni.
/// </summary>
public static partial class Xlsx
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Pr = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Limiti contro file troppo grandi o "zip bomb".</summary>
    public const int MassimoVoci = 300, MassimoRighe = 50_000;
    public const long MassimoByteVoce = 60L * 1024 * 1024;

    [GeneratedRegex("^([A-Z]+)([0-9]+)$")]
    private static partial Regex RiferimentoCella();

    /// <summary>Legge tutti i fogli: nome del foglio → righe (celle per posizione, null = vuota). Errore se non è un .xlsx valido.</summary>
    public static Dictionary<string, List<CellaXlsx?[]>> Leggi(Stream file)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > MassimoVoci) throw new InvalidDataException("Il file contiene troppi elementi per essere un Excel dei finanziamenti.");
        XDocument? Xml(string percorso)
        {
            var voce = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.TrimStart('/'), percorso, StringComparison.OrdinalIgnoreCase));
            if (voce is null) return null;
            if (voce.Length > MassimoByteVoce) throw new InvalidDataException("Il file Excel è troppo grande.");
            using var s = voce.Open();
            return XDocument.Load(s);
        }

        var workbook = Xml("xl/workbook.xml") ?? throw new InvalidDataException("Non è un file Excel .xlsx (manca xl/workbook.xml).");
        var relazioni = Xml("xl/_rels/workbook.xml.rels");
        var condivise = Xml("xl/sharedStrings.xml")?.Root?.Elements(S + "si").Select(TestoRicco).ToList() ?? [];

        var esito = new Dictionary<string, List<CellaXlsx?[]>>(StringComparer.OrdinalIgnoreCase);
        foreach (var foglio in workbook.Root?.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
        {
            var nome = (string?)foglio.Attribute("name") ?? "";
            var rid = (string?)foglio.Attribute(R + "id");
            var target = relazioni?.Root?.Elements(Pr + "Relationship").FirstOrDefault(x => (string?)x.Attribute("Id") == rid)?.Attribute("Target")?.Value;
            if (target is null) continue;
            var percorso = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
            var doc = Xml(percorso);
            if (doc is null) continue;
            var righe = new List<CellaXlsx?[]>();
            foreach (var riga in doc.Root?.Element(S + "sheetData")?.Elements(S + "row") ?? [])
            {
                var indice = (int?)riga.Attribute("r") ?? righe.Count + 1;
                if (indice > MassimoRighe) throw new InvalidDataException($"Il foglio {nome} ha più di {MassimoRighe} righe.");
                var celle = new SortedDictionary<int, CellaXlsx>();
                var prossima = 0;
                foreach (var c in riga.Elements(S + "c"))
                {
                    var col = prossima;
                    var rif = (string?)c.Attribute("r");
                    if (rif is not null && RiferimentoCella().Match(rif) is { Success: true } m) col = IndiceColonna(m.Groups[1].Value);
                    prossima = col + 1;
                    if (col > 200) continue;
                    var tipo = (string?)c.Attribute("t");
                    var v = c.Element(S + "v")?.Value;
                    CellaXlsx? cella = tipo switch
                    {
                        "s" when int.TryParse(v, out var i) && i >= 0 && i < condivise.Count => new CellaXlsx(condivise[i], false),
                        "inlineStr" => new CellaXlsx(TestoRicco(c.Element(S + "is")), false),
                        "str" => v is null ? null : new CellaXlsx(v, false),
                        "e" => null, // errore di formula (#VALORE!, #N/D…): cella vuota
                        "b" => v is null ? null : new CellaXlsx(v == "1" ? "si" : "no", false),
                        _ => v is null ? null : new CellaXlsx(v, true),
                    };
                    if (cella is { } x && x.Testo.Trim() != "") celle[col] = x with { Testo = x.Testo.Trim() };
                }
                while (righe.Count < indice - 1) righe.Add([]);
                var arr = new CellaXlsx?[celle.Count == 0 ? 0 : celle.Keys.Max() + 1];
                foreach (var (k, x) in celle) arr[k] = x;
                righe.Add(arr);
            }
            esito[nome.Trim()] = righe;
        }
        return esito;
    }

    private static string TestoRicco(XElement? e) =>
        e is null ? "" : string.Concat(e.Descendants(S + "t").Select(t => t.Value));

    public static int IndiceColonna(string lettere)
    {
        var n = 0;
        foreach (var ch in lettere) n = n * 26 + (ch - 'A' + 1);
        return n - 1;
    }

    public static string LettereColonna(int indice)
    {
        var s = "";
        for (var n = indice + 1; n > 0; n = (n - 1) / 26) s = (char)('A' + (n - 1) % 26) + s;
        return s;
    }

    /// <summary>
    /// Trasforma un foglio letto in righe intestazione → testo, nello stesso formato dei CSV del cruscotto:
    /// intestazioni in minuscolo con _ al posto degli spazi, numeri con il punto decimale, date AAAA-MM-GG.
    /// </summary>
    public static List<Dictionary<string, string>> ComeTabella(List<CellaXlsx?[]> righe, ISet<string>? colonneData = null)
    {
        var prima = righe.FindIndex(r => r.Any(c => c is not null));
        if (prima < 0) return [];
        var testa = righe[prima].Select(c => c is { } x ? ConvertiDatiIfm.NomeColonna(x.Testo) : "").ToList();
        var esito = new List<Dictionary<string, string>>();
        foreach (var r in righe.Skip(prima + 1))
        {
            if (!r.Any(c => c is not null)) continue;
            var o = new Dictionary<string, string>();
            for (var k = 0; k < testa.Count; k++)
            {
                if (testa[k] == "") continue;
                var c = k < r.Length ? r[k] : null;
                o[testa[k]] = c is not { } x ? "" : !x.Numero ? x.Testo : colonneData?.Contains(testa[k]) == true ? DataDaNumero(x.Testo) : NumeroPulito(x.Testo);
            }
            esito.Add(o);
        }
        return esito;
    }

    /// <summary>
    /// Numero Excel (es. "1.5E-2", "75347.92999999999") nel formato con il punto e senza esponente, con le 15 cifre
    /// significative che Excel conserva: così 75347.92999999999 torna 75347.93 come nel foglio.
    /// </summary>
    private static string NumeroPulito(string testo) =>
        double.TryParse(testo, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) && Math.Abs(d) < 7.9e27
            ? Convert.ToDecimal(d).ToString(CultureInfo.InvariantCulture)
            : testo;

    /// <summary>Data Excel (numero di giorni dal 30/12/1899) in AAAA-MM-GG.</summary>
    private static string DataDaNumero(string testo) =>
        double.TryParse(testo, NumberStyles.Float, CultureInfo.InvariantCulture, out var g) && g > 0 && g < 2_958_466
            ? DateTime.FromOADate(Math.Floor(g)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : testo;

    /// <summary>Scrive un file .xlsx con i fogli indicati: prima riga in grassetto, date come date Excel (gg/mm/aaaa).</summary>
    public static byte[] Scrivi(IReadOnlyList<FoglioXlsx> fogli)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Voce(string nome, string contenuto)
            {
                using var w = new StreamWriter(zip.CreateEntry(nome, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                w.Write(contenuto);
            }
            const string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n";
            Voce("[Content_Types].xml", xml + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
                + "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>"
                + string.Concat(fogli.Select((_, i) => $"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"))
                + "</Types>");
            Voce("_rels/.rels", xml + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Voce("xl/workbook.xml", xml + "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>"
                + string.Concat(fogli.Select((f, i) => $"<sheet name=\"{Attr(f.Nome)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>")) + "</sheets></workbook>");
            Voce("xl/_rels/workbook.xml.rels", xml + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + string.Concat(fogli.Select((_, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>"))
                + $"<Relationship Id=\"rId{fogli.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
            // stili: 0 normale, 1 data gg/mm/aaaa, 2 intestazione in grassetto
            Voce("xl/styles.xml", xml + "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">"
                + "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"dd/mm/yyyy\"/></numFmts>"
                + "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>"
                + "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>"
                + "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>"
                + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
                + "<cellXfs count=\"3\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>"
                + "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>"
                + "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs>"
                + "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>");
            for (var i = 0; i < fogli.Count; i++) Voce($"xl/worksheets/sheet{i + 1}.xml", Foglio(fogli[i]));
        }
        return ms.ToArray();
    }

    private static string Foglio(FoglioXlsx f)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
        sb.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
        if (f.Intestazioni.Count > 0) sb.Append($"<cols><col min=\"1\" max=\"{f.Intestazioni.Count}\" width=\"{f.Larghezza.ToString(CultureInfo.InvariantCulture)}\" customWidth=\"1\"/></cols>");
        sb.Append("<sheetData>");
        void Riga(int n, IEnumerable<string> celle) { sb.Append($"<row r=\"{n}\">"); foreach (var c in celle) sb.Append(c); sb.Append("</row>"); }
        Riga(1, f.Intestazioni.Select((h, k) => $"<c r=\"{LettereColonna(k)}1\" t=\"inlineStr\" s=\"2\"><is><t>{Testo(h)}</t></is></c>"));
        for (var i = 0; i < f.Righe.Count; i++)
        {
            var n = i + 2;
            Riga(n, f.Righe[i].Select((v, k) => Cella($"{LettereColonna(k)}{n}", v, f.ColonneData?.Contains(k) == true)).Where(x => x != ""));
        }
        sb.Append("</sheetData></worksheet>");
        return sb.ToString();
    }

    private static string Cella(string rif, object? v, bool data) => v switch
    {
        null or DBNull => "",
        DateTime d when data => $"<c r=\"{rif}\" s=\"1\"><v>{d.Date.ToOADate().ToString(CultureInfo.InvariantCulture)}</v></c>",
        DateTime d => $"<c r=\"{rif}\" t=\"inlineStr\"><is><t>{d:yyyy-MM-dd}</t></is></c>",
        decimal or double or float or int or long or short => $"<c r=\"{rif}\"><v>{Convert.ToString(v, CultureInfo.InvariantCulture)}</v></c>",
        _ => Convert.ToString(v, CultureInfo.InvariantCulture) is { Length: > 0 } s ? $"<c r=\"{rif}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Testo(s)}</t></is></c>" : "",
    };

    /// <summary>Testo per l'XML, senza i caratteri di controllo che Excel rifiuta.</summary>
    private static string Testo(string s) => SecurityElement.Escape(new string(s.Where(ch => ch is '\t' or '\n' or '\r' || ch >= ' ').ToArray())) ?? "";
    private static string Attr(string s) => Testo(s.Length > 31 ? s[..31] : s);
}
