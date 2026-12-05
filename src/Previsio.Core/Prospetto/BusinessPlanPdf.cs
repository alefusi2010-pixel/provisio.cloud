using System.Globalization;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Shapes.Charts;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace Previsio.Core.Prospetto;

/// <summary>Il PDF del business plan (MigraDoc). Testi in italiano, importi in euro.</summary>
public static class BusinessPlanPdf
{
    static readonly CultureInfo It = CultureInfo.GetCultureInfo("it-IT");
    static readonly Color Blu = Color.FromRgb(10, 92, 255), Rosso = Color.FromRgb(230, 38, 31), Verde = Color.FromRgb(0, 160, 90),
        Ambra = Color.FromRgb(255, 180, 0), Inchiostro = Color.FromRgb(11, 11, 16), Grigio = Color.FromRgb(91, 97, 112), Fondo = Color.FromRgb(240, 243, 248);
    const string Font = "PrevisioSans";
    static readonly object Blocco = new();

    static string Eur(decimal v) => Math.Round(v).ToString("N0", It).Replace("-", "−");
    static string Mln(decimal v) => (v / 1_000_000m).ToString("N2", It).Replace("-", "−") + " mln €";
    static string Ind(decimal? v, string formato) => v is null ? "n.d." : formato switch
    {
        "%" => (v.Value * 100).ToString("N1", It).Replace("-", "−") + "%",
        "x" => v.Value.ToString("N2", It).Replace("-", "−") + "x",
        _ => Eur(v.Value)
    };

    public static byte[] Genera(Piano p, DateTime generatoIl, string utente)
    {
        lock (Blocco) { GlobalFontSettings.FontResolver ??= new CaratteriSistema(); }
        var doc = new Document();
        doc.Info.Title = $"Business plan {p.azienda} {p.anni[0]}–{p.anni[^1]}";
        doc.Info.Author = "Previsio";
        doc.Info.Subject = $"Scenario {p.scenario}";
        Stili(doc);

        var sec = doc.AddSection();
        var ps = doc.DefaultPageSetup.Clone();
        ps.PageFormat = PageFormat.A4;
        ps.TopMargin = Unit.FromCentimeter(2.2); ps.BottomMargin = Unit.FromCentimeter(2);
        ps.LeftMargin = Unit.FromCentimeter(2); ps.RightMargin = Unit.FromCentimeter(2);
        ps.DifferentFirstPageHeaderFooter = true;
        sec.PageSetup = ps;
        var h = sec.Headers.Primary.AddParagraph($"{p.azienda} · Business plan {p.anni[0]}–{p.anni[^1]} · scenario {p.scenario}");
        h.Style = "Piede";
        var f = sec.Footers.Primary.AddParagraph();
        f.Style = "Piede";
        f.AddText("Documento riservato · generato da Previsio · pagina ");
        f.AddPageField(); f.AddText(" di "); f.AddNumPagesField();

        Copertina(sec, p, generatoIl, utente);

        // 1. Sintesi
        Titolo(sec, "1. Sintesi", nuovaPagina: true);
        sec.AddParagraph($"Questo documento descrive l'evoluzione economica, finanziaria e patrimoniale prevista di {p.azienda} dal {p.anni[0]} al {p.anni[^1]}. " +
            $"Parte dal bilancio {p.annoBilancio} registrato nella contabilità di Previsio e lo proietta con le ipotesi del prospetto finanziario (scenario \"{p.scenario}\").");
        foreach (var s in p.sintesi) Punto(sec, s);
        Sottotitolo(sec, "Numeri chiave");
        var u = p.colonne.Count - 1;
        var kpi = Tabella(sec, ["", p.colonne[0], p.colonne[1], p.colonne[u]], [6.5, 3.5, 3.5, 3.5]);
        void K(string nome, IReadOnlyList<RigaPiano> righe, string voce)
        {
            var r = righe.First(x => x.voce == voce);
            Riga(kpi, [nome, Mln(r.valori[0]), Mln(r.valori[1]), Mln(r.valori[u])], false, false);
        }
        K("Ricavi", p.contoEconomico, "Ricavi delle vendite e delle prestazioni");
        K("EBITDA", p.contoEconomico, "EBITDA (margine operativo lordo)");
        K("Utile netto", p.contoEconomico, "Utile (perdita) dell'esercizio");
        K("Disponibilità liquide", p.statoPatrimoniale, "Disponibilità liquide");
        K("Debiti finanziari", p.statoPatrimoniale, "Debiti finanziari (banche, soci, altri finanziatori)");
        K("Patrimonio netto", p.statoPatrimoniale, "Patrimonio netto");
        if (p.avvisi.Count > 0)
        {
            Sottotitolo(sec, "Avvisi sui dati");
            foreach (var a in p.avvisi) Punto(sec, a);
        }

        // 2. Metodo
        Titolo(sec, "2. Fonti dei dati e ipotesi", nuovaPagina: true);
        foreach (var s in p.ipotesi) Punto(sec, s);

        // 3. Economico
        Titolo(sec, "3. Evoluzione economica", nuovaPagina: true);
        var ce = p.contoEconomico;
        decimal V(IReadOnlyList<RigaPiano> righe, string voce, int c) => righe.First(x => x.voce == voce).valori[c];
        var ricU = V(ce, "Ricavi delle vendite e delle prestazioni", u); var ric1 = V(ce, "Ricavi delle vendite e delle prestazioni", 1);
        sec.AddParagraph($"Il valore della produzione passa da {Mln(V(ce, "Valore della produzione", 0))} nel {p.annoBilancio} a {Mln(V(ce, "Valore della produzione", u))} nel {p.anni[^1]}. " +
            $"Dal {p.anni[0]} al {p.anni[^1]} i ricavi variano del {Ind(ric1 == 0 ? null : (ricU - ric1) / ric1, "%")}, i costi operativi del " +
            $"{Ind(Costi(ce, 1) == 0 ? null : (Costi(ce, u) - Costi(ce, 1)) / Costi(ce, 1), "%")}: l'EBITDA passa da {Mln(V(ce, "EBITDA (margine operativo lordo)", 1))} a {Mln(V(ce, "EBITDA (margine operativo lordo)", u))}.");
        Grafico(sec, "Ricavi, EBITDA e utile netto (euro)", p.colonne, [
            ("Ricavi", Blu, ce.First(x => x.voce.StartsWith("Ricavi delle")).valori),
            ("EBITDA", Verde, ce.First(x => x.voce.StartsWith("EBITDA")).valori),
            ("Utile netto", Ambra, ce.First(x => x.voce.StartsWith("Utile")).valori)]);
        Sottotitolo(sec, "Conto economico riclassificato (euro)");
        Prospetto(sec, p.colonne, ce);
        var costoMax = ce.Skip(3).Take(5).OrderBy(x => x.valori[u]).First();
        Nota(sec, $"La voce di costo più pesante nel {p.anni[^1]} è \"{costoMax.voce}\" con {Mln(-costoMax.valori[u])}, il {Ind(V(ce, "Valore della produzione", u) == 0 ? null : -costoMax.valori[u] / V(ce, "Valore della produzione", u), "%")} del valore della produzione.");

        // 4. Flussi di cassa
        Titolo(sec, "4. Flussi di cassa", nuovaPagina: true);
        var cf = p.flussi;
        var rf = p.rendiconto;
        List<RigaPiano> Anni(IReadOnlyList<RigaPiano> r) => r.Select(x => x with { valori = x.valori.Skip(1).ToArray() }).ToList();
        sec.AddParagraph($"Il rendiconto finanziario del piano parte dall'utile, aggiunge gli ammortamenti (costi senza uscita di cassa) e la variazione del capitale circolante, poi sottrae investimenti, rimborsi e dividendi. " +
            $"Così la liquidità passa da {Mln(V(rf, "Liquidità di inizio periodo", 1))} all'inizio del {p.anni[0]} a {Mln(V(rf, "Liquidità di fine periodo", u))} alla fine del {p.anni[^1]}; " +
            $"nel prospetto di cassa, che lavora con incassi e pagamenti IVA compresa, la cassa di fine periodo arriva a {Mln(V(cf, "Cassa di fine periodo (prospetto)", u))}.");
        Grafico(sec, "Flusso della gestione corrente e liquidità di fine periodo (euro)", p.colonne.Skip(1).ToList(), [
            ("Flusso della gestione corrente", Blu, rf.First(x => x.voce == "Flusso della gestione corrente").valori.Skip(1).ToArray()),
            ("Liquidità di fine periodo", Verde, rf.First(x => x.voce == "Liquidità di fine periodo").valori.Skip(1).ToArray()),
            ("Cassa di fine periodo (prospetto)", Ambra, cf.First(x => x.voce == "Cassa di fine periodo (prospetto)").valori.Skip(1).ToArray())]);
        Sottotitolo(sec, "Rendiconto finanziario del piano, metodo indiretto (euro)");
        Prospetto(sec, p.colonne.Skip(1).ToList(), Anni(rf));
        Sottotitolo(sec, "Prospetto di cassa e confronto con il piano (euro)");
        Prospetto(sec, p.colonne.Skip(1).ToList(), Anni(cf));
        Nota(sec, "La differenza tra la cassa del prospetto e la liquidità del piano nasce dal fatto che il prospetto conta incassi e pagamenti (IVA compresa, con i loro tempi), mentre il piano parte dalle grandezze di competenza e dai saldi patrimoniali della contabilità. Una differenza che cresce indica ipotesi di incasso o di pagamento da verificare.");
        Sottotitolo(sec, "Dettaglio per voce (euro)");
        var det = Tabella(sec, ["Voce", .. p.anni.Select(a => a.ToString())], [7.4, 2.4, 2.4, 2.4, 2.4]);
        string? sezione = null;
        foreach (var vv in p.dati.voci)
        {
            if (vv.sezione != sezione)
            {
                sezione = vv.sezione;
                Riga(det, [vv.sezione switch { "INC" => "Incassi", "USC" => "Uscite operative", _ => "Gestione straordinaria" }, .. p.anni.Select(_ => "")], true, true);
            }
            Riga(det, [(vv.padre is null ? "" : "   ") + vv.nome, .. p.anni.Select(a => Eur(p.prospetto.valori[vv.codice][(short)a]))], vv.tipo == "agg", false);
        }

        // 5. Patrimoniale
        Titolo(sec, "5. Evoluzione patrimoniale", nuovaPagina: true);
        var sp = p.statoPatrimoniale;
        sec.AddParagraph($"Lo stato patrimoniale parte dal bilancio al 31/12/{p.annoBilancio} della contabilità di Previsio. Il patrimonio netto passa da {Mln(V(sp, "Patrimonio netto", 0))} a {Mln(V(sp, "Patrimonio netto", u))}; " +
            $"i debiti finanziari da {Mln(V(sp, "Debiti finanziari (banche, soci, altri finanziatori)", 0))} a {Mln(V(sp, "Debiti finanziari (banche, soci, altri finanziatori)", u))}; il totale attivo da {Mln(V(sp, "Totale attivo", 0))} a {Mln(V(sp, "Totale attivo", u))}.");
        Grafico(sec, "Patrimonio netto, debiti finanziari e liquidità (euro)", p.colonne, [
            ("Patrimonio netto", Blu, sp.First(x => x.voce == "Patrimonio netto").valori),
            ("Debiti finanziari", Rosso, sp.First(x => x.voce.StartsWith("Debiti finanziari")).valori),
            ("Disponibilità liquide", Verde, sp.First(x => x.voce == "Disponibilità liquide").valori)]);
        Sottotitolo(sec, "Stato patrimoniale riclassificato (euro)");
        Prospetto(sec, p.colonne, sp);
        Nota(sec, $"Le disponibilità liquide degli anni di piano vengono dal rendiconto finanziario della sezione 4, così attivo e passivo quadrano. La riga \"Squadratura della contabilità {p.annoBilancio}\" riporta, costante, l'eventuale differenza tra attivo e passivo del bilancio di partenza.");

        // 6. Indicatori
        Titolo(sec, "6. Indicatori", nuovaPagina: true);
        var ti = Tabella(sec, ["Indicatore", .. p.colonne], [5.2, .. p.colonne.Select(_ => 11.8 / p.colonne.Count)]);
        foreach (var i in p.indicatori) Riga(ti, [i.nome, .. i.valori.Select(x => Ind(x, i.formato))], false, false);
        sec.AddParagraph().Format.SpaceAfter = Unit.FromPoint(4);
        foreach (var i in p.indicatori) Punto(sec, $"{i.nome}: {i.spiegazione}");

        // 7. Scenari
        if (p.scenari.Count > 1)
        {
            Titolo(sec, "7. Scenari a confronto");
            sec.AddParagraph($"Stessi dati di partenza, ipotesi diverse: valori del {p.anni[^1]} per ogni scenario salvato nel prospetto.");
            var ts = Tabella(sec, ["Scenario", "Ricavi", "EBITDA", "Utile netto", "Cassa prospetto", "PFN"], [4.5, 2.5, 2.5, 2.5, 2.5, 2.5]);
            foreach (var s in p.scenari) Riga(ts, [s.nome, Mln(s.ricaviUltimo), Mln(s.ebitdaUltimo), Mln(s.utileUltimo), Mln(s.cassaUltimo), Mln(s.pfnUltimo)], s.nome == p.scenario, false);
        }

        // 8. Rischi
        Titolo(sec, $"{(p.scenari.Count > 1 ? 8 : 7)}. Rischi e punti di attenzione");
        foreach (var r in p.rischi) Punto(sec, r);

        // Appendice: ipotesi salvate
        Titolo(sec, "Appendice · Ipotesi di variazione dello scenario", nuovaPagina: true);
        var nomi = p.dati.voci.ToDictionary(x => x.codice, x => x.nome);
        var ip = p.dati.ipotesi.Where(x => x.anno > p.anni[0] || x.importoManuale is not null).GroupBy(x => x.codice).ToList();
        if (ip.Count == 0 && p.dati.sezioni.Count == 0) sec.AddParagraph("Nessuna ipotesi salvata: gli anni di piano ripetono i valori del primo anno.");
        else
        {
            var ta = Tabella(sec, ["Voce", .. p.anni.Select(a => a.ToString())], [7.4, 2.4, 2.4, 2.4, 2.4]);
            foreach (var g in p.dati.sezioni.GroupBy(x => x.sezione))
                Riga(ta, [$"Scenario su tutte le voci {(g.Key == "INC" ? "di incasso" : "di uscita")}", .. p.anni.Select(a => g.FirstOrDefault(x => x.anno == a)?.variazionePct is { } v ? v.ToString("N1", It) + "%" : "")], true, false);
            foreach (var g in ip)
                Riga(ta, [nomi.GetValueOrDefault(g.Key, g.Key), .. p.anni.Select(a => g.FirstOrDefault(x => x.anno == a) is { } x
                    ? x.importoManuale is { } m ? Eur(m) + " €" : x.variazionePct is { } pc ? pc.ToString("N1", It) + "%" : "" : "")], false, false);
            Nota(sec, "Percentuale = variazione sull'anno precedente; importo in euro = valore fissato per l'anno.");
        }

        var rend = new PdfDocumentRenderer { Document = doc };
        rend.RenderDocument();
        using var ms = new MemoryStream();
        rend.PdfDocument.Save(ms, false);
        return ms.ToArray();
    }

    static decimal Costi(IReadOnlyList<RigaPiano> ce, int c) => -ce.Skip(3).Take(5).Sum(r => r.valori[c]);

    static void Stili(Document doc)
    {
        var n = doc.Styles[StyleNames.Normal]!;
        n.Font.Name = Font; n.Font.Size = 9.5; n.Font.Color = Inchiostro;
        n.ParagraphFormat.SpaceAfter = Unit.FromPoint(5); n.ParagraphFormat.LineSpacingRule = LineSpacingRule.Multiple; n.ParagraphFormat.LineSpacing = 1.15;
        var h1 = doc.Styles.AddStyle("Titolo1", StyleNames.Normal);
        h1.Font.Size = 17; h1.Font.Bold = true; h1.ParagraphFormat.SpaceBefore = Unit.FromPoint(6); h1.ParagraphFormat.SpaceAfter = Unit.FromPoint(8);
        h1.ParagraphFormat.Borders.Bottom.Width = 1.5; h1.ParagraphFormat.Borders.Bottom.Color = Inchiostro; h1.ParagraphFormat.Borders.DistanceFromBottom = Unit.FromPoint(3);
        h1.ParagraphFormat.KeepWithNext = true;
        var h2 = doc.Styles.AddStyle("Titolo2", StyleNames.Normal);
        h2.Font.Size = 11.5; h2.Font.Bold = true; h2.ParagraphFormat.SpaceBefore = Unit.FromPoint(10); h2.ParagraphFormat.SpaceAfter = Unit.FromPoint(4); h2.ParagraphFormat.KeepWithNext = true;
        var pt = doc.Styles.AddStyle("Punto", StyleNames.Normal);
        pt.ParagraphFormat.LeftIndent = Unit.FromCentimeter(0.5); pt.ParagraphFormat.FirstLineIndent = Unit.FromCentimeter(-0.4); pt.ParagraphFormat.SpaceAfter = Unit.FromPoint(3);
        var nt = doc.Styles.AddStyle("Nota", StyleNames.Normal);
        nt.Font.Size = 8.5; nt.Font.Color = Grigio; nt.ParagraphFormat.SpaceBefore = Unit.FromPoint(4);
        var pd = doc.Styles.AddStyle("Piede", StyleNames.Normal);
        pd.Font.Size = 7.5; pd.Font.Color = Grigio;
        var tb = doc.Styles.AddStyle("Tab", StyleNames.Normal);
        tb.Font.Size = 8.5; tb.ParagraphFormat.SpaceAfter = 0; tb.ParagraphFormat.LineSpacing = 1;
    }

    static void Copertina(Section sec, Piano p, DateTime generatoIl, string utente)
    {
        var fascia = sec.AddTable();
        fascia.AddColumn(Unit.FromCentimeter(17));
        var r = fascia.AddRow();
        r.Shading.Color = Blu; r.Height = Unit.FromCentimeter(7); r.VerticalAlignment = VerticalAlignment.Bottom;
        var t = r.Cells[0].AddParagraph($"Business plan {p.anni[0]}–{p.anni[^1]}");
        t.Format.Font.Size = 30; t.Format.Font.Bold = true; t.Format.Font.Color = Colors.White; t.Format.LeftIndent = Unit.FromCentimeter(0.6);
        var a = r.Cells[0].AddParagraph(p.azienda);
        a.Format.Font.Size = 16; a.Format.Font.Color = Colors.White; a.Format.LeftIndent = Unit.FromCentimeter(0.6); a.Format.SpaceAfter = Unit.FromCentimeter(0.6);
        sec.AddParagraph().Format.SpaceAfter = Unit.FromCentimeter(1);
        foreach (var (k, v) in new[]
        {
            ("Scenario", p.scenario),
            ("Bilancio di partenza", $"esercizio {p.annoBilancio}, contabilità di Previsio (schema CEE)"),
            ("Flussi di cassa", $"prospetto finanziario {p.anni[0]}–{p.anni[^1]}"),
            ("Generato il", generatoIl.ToString("d MMMM yyyy, HH:mm", It) + $" da {utente}"),
        })
        {
            var pr = sec.AddParagraph();
            pr.AddFormattedText(k + ": ", TextFormat.Bold);
            pr.AddText(v);
        }
        var rs = sec.AddParagraph("Documento riservato. Contiene dati aziendali: non diffonderlo fuori dall'azienda e dai suoi consulenti.");
        rs.Style = "Nota"; rs.Format.SpaceBefore = Unit.FromCentimeter(1);
    }

    static void Titolo(Section sec, string testo, bool nuovaPagina = false)
    {
        var p = sec.AddParagraph(testo, "Titolo1");
        p.Format.PageBreakBefore = nuovaPagina;
    }
    static void Sottotitolo(Section sec, string testo) => sec.AddParagraph(testo, "Titolo2");
    static void Punto(Section sec, string testo) { var p = sec.AddParagraph("•\u00A0\u00A0" + testo, "Punto"); }
    static void Nota(Section sec, string testo) => sec.AddParagraph(testo, "Nota");

    static Table Tabella(Section sec, IReadOnlyList<string> intestazioni, IReadOnlyList<double> larghezze)
    {
        var t = sec.AddTable();
        t.Style = "Tab";
        t.Borders.Width = 0;
        t.TopPadding = Unit.FromPoint(2.2); t.BottomPadding = Unit.FromPoint(2.2);
        t.LeftPadding = Unit.FromPoint(3); t.RightPadding = Unit.FromPoint(3);
        for (var i = 0; i < intestazioni.Count; i++)
        {
            var c = t.AddColumn(Unit.FromCentimeter(larghezze[i]));
            c.Format.Alignment = i == 0 ? ParagraphAlignment.Left : ParagraphAlignment.Right;
        }
        var h = t.AddRow();
        h.HeadingFormat = true; h.Format.Font.Bold = true; h.Format.Font.Color = Grigio;
        h.Borders.Bottom.Width = 1; h.Borders.Bottom.Color = Inchiostro;
        for (var i = 0; i < intestazioni.Count; i++) h.Cells[i].AddParagraph(intestazioni[i]);
        return t;
    }

    static void Riga(Table t, IReadOnlyList<string> celle, bool totale, bool sezione)
    {
        var r = t.AddRow();
        r.Borders.Bottom.Width = 0.25; r.Borders.Bottom.Color = Color.FromRgb(220, 223, 230);
        if (totale) r.Format.Font.Bold = true;
        if (sezione) r.Shading.Color = Fondo;
        for (var i = 0; i < celle.Count && i < t.Columns.Count; i++) r.Cells[i].AddParagraph(celle[i]);
    }

    static void Prospetto(Section sec, IReadOnlyList<string> colonne, IReadOnlyList<RigaPiano> righe)
    {
        var w = 11.0 / colonne.Count;
        var t = Tabella(sec, ["", .. colonne], [6.0, .. colonne.Select(_ => w)]);
        foreach (var r in righe)
        {
            Riga(t, [r.voce, .. r.valori.Select(Eur)], r.totale, r.evidenza);
            if (r.totale) t.Rows[t.Rows.Count - 1].Borders.Top.Width = 0.75;
        }
    }

    static void Grafico(Section sec, string titolo, IReadOnlyList<string> colonne, IReadOnlyList<(string nome, Color colore, decimal[] valori)> serie)
    {
        var c = new Chart(ChartType.Column2D);
        c.Width = Unit.FromCentimeter(17); c.Height = Unit.FromCentimeter(6.5);
        c.Format.Font.Size = 7.5;
        foreach (var (nome, colore, valori) in serie)
        {
            var s = c.SeriesCollection.AddSeries();
            s.Name = nome;
            s.Add(valori.Select(x => (double)Math.Round(x)).ToArray());
            s.FillFormat.Color = colore;
            s.LineFormat.Color = colore;
        }
        c.XValues.AddXSeries().Add(colonne.ToArray());
        c.XAxis.MajorTickMark = TickMarkType.Outside;
        c.YAxis.MajorTickMark = TickMarkType.Outside;
        c.YAxis.HasMajorGridlines = true;
        c.YAxis.MajorGridlines.LineFormat.Color = Color.FromRgb(225, 228, 234);
        c.YAxis.TickLabels.Format = "#,##0";
        c.PlotArea.LineFormat.Width = 0;
        c.BottomArea.AddLegend();
        c.TopArea.AddParagraph(titolo).Format.Font.Bold = true;
        c.TopArea.Height = Unit.FromCentimeter(0.6);
        c.BottomArea.Height = Unit.FromCentimeter(0.8);
        sec.Add(c);
        sec.AddParagraph().Format.SpaceAfter = Unit.FromPoint(2);
    }

    /// <summary>Caratteri dal sistema: Arial su Windows (il server), Liberation o DejaVu su Linux (le verifiche).</summary>
    sealed class CaratteriSistema : IFontResolver
    {
        static readonly string[][] Candidati =
        [
            [@"C:\Windows\Fonts\arial.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"],
            [@"C:\Windows\Fonts\arialbd.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"],
            [@"C:\Windows\Fonts\ariali.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Italic.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Oblique.ttf"],
            [@"C:\Windows\Fonts\arialbi.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-BoldItalic.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-BoldOblique.ttf"],
        ];
        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) =>
            new($"previsio-{(bold ? 1 : 0) + (italic ? 2 : 0)}");
        public byte[]? GetFont(string faceName)
        {
            var i = int.Parse(faceName["previsio-".Length..]);
            var file = Candidati[i].FirstOrDefault(File.Exists) ?? Candidati[0].FirstOrDefault(File.Exists)
                ?? throw new FileNotFoundException("Nessun carattere TrueType trovato (Arial, Liberation Sans o DejaVu Sans) per il PDF.");
            return File.ReadAllBytes(file);
        }
    }
}
