using System.Globalization;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Shapes.Charts;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace Previsio.Core.Prospetto;

/// <summary>Quale dei due documenti: economico (conto economico, patrimonio, indicatori) o finanziario (cassa, debiti).</summary>
public enum TipoBusinessPlan { Economico, Finanziario }

/// <summary>
/// Destinatario del documento. Interno: tutto il dettaglio delle voci e delle ipotesi. Banca: intestato alla banca, senza il dettaglio interno,
/// con i punti di forza e le stime di rating in evidenza; numeri e rischi rilevanti restano.
/// </summary>
public sealed record DestinatarioBp(bool banca, string? nomeBanca = null)
{
    public static readonly DestinatarioBp Interno = new(false);
}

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

    public static byte[] Genera(Piano p, DateTime generatoIl, string utente, TipoBusinessPlan tipo = TipoBusinessPlan.Economico, DestinatarioBp? dest = null, CartaIntestata? carta = null)
    {
        var economico = tipo == TipoBusinessPlan.Economico;
        dest ??= DestinatarioBp.Interno;
        var banca = dest.banca;
        var nomeBanca = string.IsNullOrWhiteSpace(dest.nomeBanca) ? "la banca" : dest.nomeBanca.Trim();
        var nomeTipo = economico ? "economico" : "finanziario";
        lock (Blocco) { GlobalFontSettings.FontResolver ??= new CaratteriSistema(); }
        var doc = new Document();
        doc.Info.Title = $"Business plan {nomeTipo} {p.azienda} {p.anni[0]}–{p.anni[^1]}";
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
        var titoloDoc = $"Business plan {nomeTipo} {p.anni[0]}–{p.anni[^1]} · " + (banca ? $"per {nomeBanca}" : $"scenario {p.scenario}");
        var riservato = banca ? $"Documento riservato destinato a {nomeBanca}" : "Documento riservato · uso interno · generato da Previsio";
        if (carta is null)
        {
            var h = sec.Headers.Primary.AddParagraph($"{p.azienda} · " + titoloDoc);
            h.Style = "Piede";
            var f = sec.Footers.Primary.AddParagraph();
            f.Style = "Piede";
            f.AddText(riservato + " · pagina ");
            f.AddPageField(); f.AddText(" di "); f.AddNumPagesField();
        }
        else
        {
            // carta intestata su ogni pagina, copertina compresa: logo e società in alto, dati legali in basso
            var sp = sec.PageSetup;
            sp.TopMargin = Unit.FromCentimeter(4); sp.HeaderDistance = Unit.FromCentimeter(0.9);
            sp.BottomMargin = Unit.FromCentimeter(2.4); sp.FooterDistance = Unit.FromCentimeter(0.8);
            foreach (var hf in new[] { sec.Headers.Primary, sec.Headers.FirstPage }) Intestazione(hf, carta, titoloDoc);
            foreach (var hf in new[] { sec.Footers.Primary, sec.Footers.FirstPage }) PiedeCarta(hf, carta, riservato);
        }

        Copertina(sec, p, generatoIl, utente, nomeTipo, banca ? nomeBanca : null);

        var n = 0;
        void Sez(string titolo, bool nuovaPagina = true) => Titolo(sec, $"{++n}. {titolo}", nuovaPagina);
        var u = p.colonne.Count - 1;
        decimal V(IReadOnlyList<RigaPiano> righe, string voce, int c) => righe.First(x => x.voce == voce).valori[c];
        var k1 = p.storici;   // indice della prima colonna di piano
        List<RigaPiano> Anni(IEnumerable<RigaPiano> r) => r.Select(x => x with { valori = x.valori.Skip(k1).ToArray() }).ToList();
        var anniCol = p.colonne.Skip(k1).ToList();
        var cf = p.flussi;
        var rf = p.rendiconto;

        // Sintesi
        Sez("Sintesi");
        sec.AddParagraph(economico
            ? $"Questo documento descrive l'evoluzione economica e patrimoniale prevista di {p.azienda} dal {p.anni[0]} al {p.anni[^1]}: ricavi, costi, margini, utile, patrimonio e indebitamento. " +
              $"Parte dal bilancio {p.annoBilancio} ({p.fonteBilancio}) e lo proietta con le ipotesi del prospetto finanziario (scenario \"{p.scenario}\"). Il documento finanziario, accanto, descrive incassi, pagamenti e cassa."
            : $"Questo documento descrive l'evoluzione finanziaria prevista di {p.azienda} dal {p.anni[0]} al {p.anni[^1]}: incassi, pagamenti, cassa disponibile, debiti e loro rimborso. " +
              $"Si basa sul prospetto finanziario (scenario \"{p.scenario}\") e, per i debiti, sul bilancio {p.annoBilancio} ({p.fonteBilancio}). Il documento economico, accanto, descrive ricavi, margini, utile e patrimonio.");
        if (banca)
        {
            var forza = BusinessPlan.PuntiDiForza(p);
            if (forza.Count > 0) { Sottotitolo(sec, "Punti di forza"); foreach (var s in forza) Punto(sec, s); }
            else foreach (var s in economico ? p.sintesi : p.sintesiFinanziaria) Punto(sec, s);
        }
        else foreach (var s in economico ? p.sintesi : p.sintesiFinanziaria) Punto(sec, s);
        Sottotitolo(sec, "Numeri chiave");
        if (economico)
        {
            int[] kc = [.. Enumerable.Range(0, k1), k1, u];
            var kpi = Tabella(sec, ["", .. kc.Select(c => p.colonne[c])], [6.5, .. kc.Select(_ => 10.5 / kc.Length)]);
            void K(string nome, IReadOnlyList<RigaPiano> righe, string voce)
            {
                var r = righe.First(x => x.voce == voce);
                Riga(kpi, [nome, .. kc.Select(c => Mln(r.valori[c]))], false, false);
            }
            K("Ricavi", p.contoEconomico, "Ricavi delle vendite e delle prestazioni");
            K("EBITDA", p.contoEconomico, "EBITDA (margine operativo lordo)");
            K("Utile netto", p.contoEconomico, "Utile (perdita) dell'esercizio");
            K("Patrimonio netto", p.statoPatrimoniale, "Patrimonio netto");
            K("Debiti finanziari", p.statoPatrimoniale, "Debiti finanziari (banche, soci, altri finanziatori)");
            K("Disponibilità liquide (piano)", p.statoPatrimoniale, "Disponibilità liquide");
        }
        else
        {
            var kpi = Tabella(sec, ["", .. anniCol], [5.4, .. anniCol.Select(_ => 11.6 / anniCol.Count)]);
            void K(string nome, IReadOnlyList<RigaPiano> righe, string voce, bool tot = false) =>
                Riga(kpi, [nome, .. Enumerable.Range(k1, u - k1 + 1).Select(c => Mln(V(righe, voce, c)))], tot, false);
            K("Incassi", cf, "Incassi");
            K("Uscite operative", cf, "Uscite operative");
            K("Cassa netta della gestione", cf, "Cassa netta generata dalla gestione", true);
            K("Gestione straordinaria e finanziaria", cf, "Gestione straordinaria e finanziaria");
            K("Cassa di fine periodo", cf, "Cassa di fine periodo (prospetto)", true);
            K("Debiti finanziari", p.statoPatrimoniale, "Debiti finanziari (banche, soci, altri finanziatori)");
        }
        if (p.avvisi.Count > 0 && !banca)
        {
            Sottotitolo(sec, "Avvisi sui dati");
            foreach (var a in p.avvisi) Punto(sec, a);
        }

        // Fonti e ipotesi
        if (banca)
        {
            Sottotitolo(sec, "Base del piano");
            foreach (var s in p.ipotesi.Take(economico ? 3 : 2)) Punto(sec, s);
        }
        else
        {
            Sez("Fonti dei dati e ipotesi");
            foreach (var s in economico ? p.ipotesi : p.ipotesi.Where(x => !x.StartsWith("Ammortamenti") && !x.StartsWith("Imposte") && !x.StartsWith("Stato patrimoniale") && !x.StartsWith("Conto economico"))) Punto(sec, s);
        }

        if (economico)
        {
        Sez("Evoluzione economica");
        var ce = p.contoEconomico;
        var ricU = V(ce, "Ricavi delle vendite e delle prestazioni", u); var ric1 = V(ce, "Ricavi delle vendite e delle prestazioni", k1);
        sec.AddParagraph($"Il valore della produzione passa da {Mln(V(ce, "Valore della produzione", k1 - 1))} nel {p.annoBilancio} a {Mln(V(ce, "Valore della produzione", u))} nel {p.anni[^1]}. " +
            $"Dal {p.anni[0]} al {p.anni[^1]} i ricavi variano del {Ind(ric1 == 0 ? null : (ricU - ric1) / ric1, "%")}, i costi operativi del " +
            $"{Ind(Costi(ce, k1) == 0 ? null : (Costi(ce, u) - Costi(ce, k1)) / Costi(ce, k1), "%")}: l'EBITDA passa da {Mln(V(ce, "EBITDA (margine operativo lordo)", k1))} a {Mln(V(ce, "EBITDA (margine operativo lordo)", u))}.");
        Grafico(sec, "Ricavi, EBITDA e utile netto (euro)", p.colonne, [
            ("Ricavi", Blu, ce.First(x => x.voce.StartsWith("Ricavi delle")).valori),
            ("EBITDA", Verde, ce.First(x => x.voce.StartsWith("EBITDA")).valori),
            ("Utile netto", Ambra, ce.First(x => x.voce.StartsWith("Utile")).valori)]);
        Sottotitolo(sec, "Conto economico riclassificato (euro)");
        Prospetto(sec, p.colonne, ce);
        var costoMax = ce.Skip(3).Take(5).OrderBy(x => x.valori[u]).First();
        Nota(sec, $"La voce di costo più pesante nel {p.anni[^1]} è \"{costoMax.voce}\" con {Mln(-costoMax.valori[u])}, il {Ind(V(ce, "Valore della produzione", u) == 0 ? null : -costoMax.valori[u] / V(ce, "Valore della produzione", u), "%")} del valore della produzione.");


            // Rendiconto finanziario indiretto: dalla competenza alla liquidità
            Sez("Dall'utile alla liquidità");
            sec.AddParagraph($"Il rendiconto finanziario del piano parte dall'utile, aggiunge gli ammortamenti (costi senza uscita di cassa) e la variazione del capitale circolante, poi sottrae investimenti, rimborsi e dividendi. " +
                $"Così la liquidità passa da {Mln(V(rf, "Liquidità di inizio periodo", k1))} all'inizio del {p.anni[0]} a {Mln(V(rf, "Liquidità di fine periodo", u))} alla fine del {p.anni[^1]}.");
            Grafico(sec, "Flusso della gestione corrente e liquidità di fine periodo (euro)", anniCol, [
                ("Flusso della gestione corrente", Blu, rf.First(x => x.voce == "Flusso della gestione corrente").valori.Skip(k1).ToArray()),
                ("Liquidità di fine periodo", Verde, rf.First(x => x.voce == "Liquidità di fine periodo").valori.Skip(k1).ToArray())]);
            Sottotitolo(sec, "Rendiconto finanziario del piano, metodo indiretto (euro)");
            Prospetto(sec, anniCol, Anni(rf));
            if (!banca) Nota(sec, $"La cassa del prospetto, che conta incassi e pagamenti IVA compresa, è nel business plan finanziario: a fine {p.anni[^1]} indica {Mln(V(cf, "Cassa di fine periodo (prospetto)", u))}.");

        Sez("Evoluzione patrimoniale");
        var sp = p.statoPatrimoniale;
        sec.AddParagraph($"Lo stato patrimoniale parte dal bilancio al 31/12/{p.annoBilancio} ({p.fonteBilancio}). Il patrimonio netto passa da {Mln(V(sp, "Patrimonio netto", k1 - 1))} a {Mln(V(sp, "Patrimonio netto", u))}; " +
            $"i debiti finanziari da {Mln(V(sp, "Debiti finanziari (banche, soci, altri finanziatori)", k1 - 1))} a {Mln(V(sp, "Debiti finanziari (banche, soci, altri finanziatori)", u))}; il totale attivo da {Mln(V(sp, "Totale attivo", k1 - 1))} a {Mln(V(sp, "Totale attivo", u))}.");
        Grafico(sec, "Patrimonio netto, debiti finanziari e liquidità (euro)", p.colonne, [
            ("Patrimonio netto", Blu, sp.First(x => x.voce == "Patrimonio netto").valori),
            ("Debiti finanziari", Rosso, sp.First(x => x.voce.StartsWith("Debiti finanziari")).valori),
            ("Disponibilità liquide", Verde, sp.First(x => x.voce == "Disponibilità liquide").valori)]);
        Sottotitolo(sec, "Stato patrimoniale riclassificato (euro)");
        Prospetto(sec, p.colonne, banca ? sp.Where(x => !x.voce.StartsWith("Squadratura") || x.valori.Any(v => Math.Abs(v) >= 1)).ToList() : sp);
        Nota(sec, banca ? "Le disponibilità liquide degli anni di piano vengono dal rendiconto finanziario, così attivo e passivo quadrano."
            : $"Le disponibilità liquide degli anni di piano vengono dal rendiconto finanziario, così attivo e passivo quadrano. La riga \"Squadratura della contabilità {p.annoBilancio}\" riporta, costante, l'eventuale differenza tra attivo e passivo del bilancio di partenza.");


        Sez("Indicatori");
        var ti = Tabella(sec, ["Indicatore", .. p.colonne], [5.2, .. p.colonne.Select(_ => 11.8 / p.colonne.Count)]);
        foreach (var i in p.indicatori) Riga(ti, [i.nome, .. i.valori.Select(x => Ind(x, i.formato))], false, false);
        sec.AddParagraph().Format.SpaceAfter = Unit.FromPoint(4);
        foreach (var i in p.indicatori) Punto(sec, $"{i.nome}: {i.spiegazione}");

        }
        else
        {
            // Flussi di cassa del prospetto
            Sez("Flussi di cassa");
            sec.AddParagraph($"Nel {p.anni[0]} gli incassi sono {Mln(V(cf, "Incassi", k1))} e le uscite operative {Mln(-V(cf, "Uscite operative", k1))}; nel {p.anni[^1]} diventano {Mln(V(cf, "Incassi", u))} e {Mln(-V(cf, "Uscite operative", u))}. " +
                $"Con la gestione straordinaria e finanziaria la cassa passa da {Mln(V(cf, "Cassa di inizio periodo (prospetto)", k1))} a inizio {p.anni[0]} a {Mln(V(cf, "Cassa di fine periodo (prospetto)", u))} a fine {p.anni[^1]}.");
            Grafico(sec, "Incassi, uscite operative e cassa di fine periodo (euro)", anniCol, [
                ("Incassi", Blu, cf.First(x => x.voce == "Incassi").valori.Skip(k1).ToArray()),
                ("Uscite operative", Rosso, cf.First(x => x.voce == "Uscite operative").valori.Skip(k1).Select(x => -x).ToArray()),
                ("Cassa di fine periodo", Verde, cf.First(x => x.voce == "Cassa di fine periodo (prospetto)").valori.Skip(k1).ToArray())]);
            Sottotitolo(sec, "Prospetto di cassa (euro)");
            Prospetto(sec, anniCol, Anni(cf.Take(6)));

            // Dettaglio per voce (solo uso interno)
            if (!banca)
            {
            Sez("Incassi e pagamenti per voce");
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
            }

            // Debito e sostenibilità
            Sez("Indebitamento e sostenibilità");
            var sp = p.statoPatrimoniale;
            sec.AddParagraph($"I debiti finanziari partono da {Mln(V(sp, "Debiti finanziari (banche, soci, altri finanziatori)", k1 - 1))} a fine {p.annoBilancio} ({p.fonteBilancio}) e arrivano a {Mln(V(sp, "Debiti finanziari (banche, soci, altri finanziatori)", u))} a fine {p.anni[^1]}, " +
                "con i rimborsi ricavati dalla voce delle rate dei mutui (quota capitale = rata meno interessi) e i nuovi finanziamenti e le chiusure della gestione straordinaria.");
            Grafico(sec, "Debiti finanziari e cassa di fine periodo (euro)", anniCol, [
                ("Debiti finanziari", Rosso, sp.First(x => x.voce.StartsWith("Debiti finanziari")).valori.Skip(k1).ToArray()),
                ("Cassa di fine periodo", Verde, cf.First(x => x.voce == "Cassa di fine periodo (prospetto)").valori.Skip(k1).ToArray())]);
            var td = Tabella(sec, ["", .. p.colonne], [5.2, .. p.colonne.Select(_ => 11.8 / p.colonne.Count)]);
            Riga(td, ["Debiti finanziari (euro)", .. sp.First(x => x.voce.StartsWith("Debiti finanziari")).valori.Select(Eur)], true, false);
            foreach (var nome in new[] { "Posizione finanziaria netta", "PFN / EBITDA", "DSCR (copertura del servizio del debito)" })
                if (p.indicatori.FirstOrDefault(i => i.nome == nome) is { } i) Riga(td, [i.nome, .. i.valori.Select(x => Ind(x, i.formato))], false, false);
            sec.AddParagraph().Format.SpaceAfter = Unit.FromPoint(4);
            foreach (var i in p.indicatori.Where(i => i.nome is "Posizione finanziaria netta" or "PFN / EBITDA" or "DSCR (copertura del servizio del debito)")) Punto(sec, $"{i.nome}: {i.spiegazione}");
            Nota(sec, "La posizione finanziaria netta usa la liquidità del piano economico (coerente con il bilancio), non la cassa del prospetto.");

            // Coerenza con il piano economico (solo uso interno)
            if (!banca)
            {
            Sez("Coerenza con il piano economico", nuovaPagina: false);
            Prospetto(sec, anniCol, Anni(cf.Skip(5)));
            Nota(sec, "La differenza tra la cassa del prospetto e la liquidità del piano economico nasce dal fatto che il prospetto conta incassi e pagamenti (IVA compresa, con i loro tempi), mentre il piano parte dalle grandezze di competenza e dai saldi patrimoniali della contabilità. Una differenza che cresce indica ipotesi di incasso o di pagamento da verificare.");
            }
        }

        // Merito creditizio (stime)
        if (p.rating.Count == p.colonne.Count) Rating(sec, p, Sez, banca);

        // Scenari (solo uso interno)
        if (p.scenari.Count > 1 && !banca)
        {
            Sez("Scenari a confronto", nuovaPagina: !economico);
            sec.AddParagraph($"Stessi dati di partenza, ipotesi diverse: valori del {p.anni[^1]} per ogni scenario salvato nel prospetto.");
            if (economico)
            {
                var ts = Tabella(sec, ["Scenario", "Ricavi", "EBITDA", "Utile netto", "PFN"], [5, 3, 3, 3, 3]);
                foreach (var s in p.scenari) Riga(ts, [s.nome, Mln(s.ricaviUltimo), Mln(s.ebitdaUltimo), Mln(s.utileUltimo), Mln(s.pfnUltimo)], s.nome == p.scenario, false);
            }
            else
            {
                var ts = Tabella(sec, ["Scenario", "Incassi", "Uscite operative", "Cassa netta", "Cassa fine", "Cassa minima"], [3.8, 2.64, 2.64, 2.64, 2.64, 2.64]);
                foreach (var s in p.scenari) Riga(ts, [s.nome, Mln(s.incassiUltimo), Mln(-s.usciteUltimo), Mln(s.cassaNettaUltimo), Mln(s.cassaUltimo), Mln(s.cassaMinima)], s.nome == p.scenario, false);
                Nota(sec, "Cassa minima = il valore più basso della cassa di fine anno nel periodo del piano.");
            }
        }

        // Rischi
        if (banca)
        {
            // per la banca restano i rischi finanziari rilevanti (liquidità, leva, servizio del debito), senza le note di lavoro interne
            Sez("Rischi e presìdi", nuovaPagina: false);
            var rilevanti = (economico ? p.rischi : p.rischiFinanziari).Where(r => r.Contains("liquidità di fine periodo è negativa") || r.StartsWith("Leva finanziaria") || r.StartsWith("Servizio del debito")).Distinct().ToList();
            if (rilevanti.Count == 0)
                sec.AddParagraph("Con le ipotesi del piano la cassa resta positiva in ogni anno, la leva finanziaria resta sotto la soglia di attenzione di 3 volte l'EBITDA e la copertura del servizio del debito sopra 1,2.");
            foreach (var r in rilevanti) Punto(sec, r);
            Nota(sec, "Le proiezioni sono stime basate sulle ipotesi descritte e possono differire dai risultati effettivi. L'azienda monitora l'andamento reale rispetto al piano a date intermedie dell'anno.");
        }
        else
        {
            Sez("Rischi e punti di attenzione", nuovaPagina: false);
            foreach (var r in economico ? p.rischi : p.rischiFinanziari) Punto(sec, r);
        }

        if (!banca) Appendice(sec, p);

        var rend = new PdfDocumentRenderer { Document = doc };
        rend.RenderDocument();
        using var ms = new MemoryStream();
        rend.PdfDocument.Save(ms, false);
        return ms.ToArray();
    }

    /// <summary>Stime del merito creditizio anno per anno (Altman Z'', griglia bancaria, Codice della crisi), con le avvertenze.</summary>
    static void Rating(Section sec, Piano p, Action<string, bool> sez, bool banca)
    {
        sez("Evoluzione del merito creditizio (stime)", true);
        var r0 = p.rating[0]; var ru = p.rating[^1];
        sec.AddParagraph($"Tre letture del merito creditizio, calcolate da Previsio sui numeri del piano per {string.Join(" e ", p.colonne.Take(p.storici))} e per ogni anno di piano. " +
            $"Secondo la griglia bancaria la classe indicativa passa da {r0.classeGriglia} a {ru.classeGriglia}; secondo il modello di Altman da {r0.classeAltman} a {ru.classeAltman}.");
        var w = 11.6 / p.colonne.Count;
        var t = Tabella(sec, ["", .. p.colonne], [5.4, .. p.colonne.Select(_ => w)]);
        Riga(t, ["Altman Z''-score", .. p.rating.Select(x => x.altmanZ?.ToString("N2", It).Replace("-", "−") ?? "n.d.")], false, false);
        Riga(t, ["   zona", .. p.rating.Select(x => x.zonaAltman)], false, false);
        Riga(t, ["   classe equivalente", .. p.rating.Select(x => x.classeAltman)], true, false);
        Riga(t, ["EBITDA / oneri finanziari", .. p.rating.Select(x => x.icr is null ? "nessun onere" : x.icr.Value.ToString("N1", It).Replace("-", "−") + "x")], false, false);
        Riga(t, ["Griglia bancaria (1 = ottimo, 5 = debole)", .. p.rating.Select(x => x.griglia?.ToString("N2", It) ?? "n.d.")], false, false);
        Riga(t, ["   classe indicativa", .. p.rating.Select(x => x.classeGriglia)], true, false);
        Riga(t, ["   probabilità di default a 1 anno (ordine di grandezza)", .. p.rating.Select(x => x.pd)], false, false);
        Riga(t, ["Codice della crisi: segnali di allerta", .. p.rating.Select(x => x.allertaCrisi ? "sì" : "nessuno")], false, false);
        sec.AddParagraph().Format.SpaceAfter = Unit.FromPoint(4);
        Punto(sec, "Altman Z''-score (versione per imprese non manifatturiere e non quotate): 6,56 × capitale circolante netto / attivo + 3,26 × riserve / attivo + 6,72 × EBIT / attivo + 1,05 × patrimonio netto / debiti. " +
            "Sopra 2,6 zona di sicurezza, tra 1,1 e 2,6 zona grigia, sotto 1,1 zona di rischio. La classe equivalente usa la scala di Altman per lo score EM (Z'' + 3,25). Le riserve comprendono il capitale sociale, che il bilancio di partenza non separa.");
        Punto(sec, "Griglia bancaria: media dei punteggi da 1 a 5 su PFN/EBITDA, PFN/patrimonio netto, EBITDA/oneri finanziari e DSCR, con le soglie usate di solito nelle istruttorie di fido (es. PFN/EBITDA sotto 3, DSCR sopra 1,2).");
        Punto(sec, "Codice della crisi d'impresa: segnale di allerta se il patrimonio netto è negativo o il DSCR è sotto 1.");
        Punto(sec, "Altri rating che la banca può usare: il rating interno della banca (modelli IRB, con i dati della Centrale Rischi e l'andamento del rapporto), il modello del Fondo di Garanzia per le PMI (bilanci e Centrale Rischi), il rating di legalità (AGCM, su domanda) e le valutazioni ESG. Richiedono dati che il piano non contiene e non sono stimati qui.");
        Nota(sec, "Stime indicative calcolate sui dati del piano: non sono rating emessi da agenzie autorizzate né valutazioni della banca. Le probabilità di default sono medie storiche arrotondate per classe.");
    }

    /// <summary>Appendice dei documenti interni: dettaglio di ogni voce di cassa (base, ipotesi e valori) e bilancio di partenza.</summary>
    static void Appendice(Section sec, Piano p)
    {
        Titolo(sec, "Appendice A · Dettaglio delle voci di cassa", nuovaPagina: true);
        sec.AddParagraph("Per ogni voce: la base dell'anno prima del prospetto e da dove viene, poi per ogni anno l'importo risultante e l'ipotesi che lo produce (variazione % della voce, % di sezione, importo fisso).");
        var basi = p.basiDettaglio.ToDictionary(b => b.codice);
        var sezPct = p.dati.sezioni.Where(x => x.variazionePct is not null).ToDictionary(x => (x.sezione, (int)x.anno), x => x.variazionePct!.Value);
        var ip = p.dati.ipotesi.ToDictionary(x => (x.codice, (int)x.anno));
        var t = Tabella(sec, ["Voce", $"Base {p.anni[0] - 1}", .. p.anni.Select(a => a.ToString())], [4.4, 2.6, .. p.anni.Select(_ => 10.0 / p.anni.Count)]);
        string? sezione = null;
        foreach (var v in p.dati.voci)
        {
            if (v.sezione != sezione)
            {
                sezione = v.sezione;
                Riga(t, [v.sezione switch { "INC" => "Incassi", "USC" => "Uscite operative", _ => "Gestione straordinaria" }, "", .. p.anni.Select(a => sezPct.TryGetValue((v.sezione, a), out var g) ? $"sezione {Pct(g)}" : "")], true, true);
            }
            var b = basi.GetValueOrDefault(v.codice);
            var baseTxt = v.tipo == ProspettoFinanziario.Puntuale ? "" : p.prospetto.basi is { } pb && pb.TryGetValue(v.codice, out var bv) ? Eur(bv) : "";
            var orig = b is null ? "" : b.origine switch
            {
                "bilancio" => $"{b.macro} + IVA {b.aliquotaIva.ToString("N0", It)}%" + (b.quota is { } q && q < 1 ? $", quota {(q * 100).ToString("N1", It)}%" : ""),
                "manuale" => "inserita",
                _ => "valore di origine"
            };
            var r = t.AddRow();
            r.Borders.Bottom.Width = 0.25; r.Borders.Bottom.Color = Color.FromRgb(220, 223, 230);
            if (v.tipo == ProspettoFinanziario.Aggregato) r.Format.Font.Bold = true;
            r.Cells[0].AddParagraph((v.padre is null ? "" : "   ") + v.nome);
            Cella(r.Cells[1], baseTxt, orig);
            for (var i = 0; i < p.anni.Count; i++)
            {
                var a = p.anni[i];
                var val = Eur(p.prospetto.valori[v.codice][(short)a]);
                string sotto = "";
                if (v.tipo == ProspettoFinanziario.Aggregato) sotto = "somma";
                else if (ip.TryGetValue((v.codice, a), out var h) && h.importoManuale is not null) sotto = "fisso";
                else if (v.tipo == ProspettoFinanziario.Puntuale) sotto = i == 0 ? "valore di origine" : "";
                else
                {
                    var pv = ip.TryGetValue((v.codice, a), out var h2) ? h2.variazionePct ?? 0 : 0;
                    var pg = sezPct.GetValueOrDefault((v.sezione, a));
                    sotto = pv == 0 && pg == 0 ? "come anno prima" : Pct(pv + pg) + (pg != 0 ? $" (voce {Pct(pv)})" : "");
                }
                Cella(r.Cells[2 + i], val, sotto);
            }
        }
        Nota(sec, "Importi in euro, IVA inclusa, con il segno di cassa (uscite negative). Variazione % = sull'importo dell'anno prima (per il primo anno: sulla base); include la % di sezione.");

        if (p.bilancio is { } bil)
        {
            Titolo(sec, $"Appendice B · Bilancio di partenza {bil.anno}", nuovaPagina: true);
            sec.AddParagraph($"Macrocategorie usate dal piano ({bil.fonte}). Costi positivi; IVA esclusa.");
            var mv = BilancioPartenza.DaContabilita(bil.voci, bil.risultato);
            var tb = Tabella(sec, ["Macrocategoria", "Codice", "Importo"], [10, 3, 4]);
            string? pr = null;
            foreach (var m in BilancioPartenza.Macro)
            {
                if (m.prospetto != pr) { pr = m.prospetto; Riga(tb, [m.prospetto switch { "CE" => "Conto economico", "SPA" => "Stato patrimoniale · attivo", _ => "Stato patrimoniale · passivo" }, "", ""], true, true); }
                Riga(tb, [m.nome, m.codice, Eur(mv.GetValueOrDefault(m.codice))], false, false);
            }
            Riga(tb, ["Utile (perdita) dell'esercizio", "", Eur(bil.risultato)], true, false);
        }
    }

    static string Pct(decimal x) => (x > 0 ? "+" : "") + x.ToString("N1", It).Replace("-", "−") + "%";

    static void Cella(Cell c, string sopra, string sotto)
    {
        c.AddParagraph(sopra);
        if (sotto.Length == 0) return;
        var q = c.AddParagraph(sotto);
        q.Format.Font.Size = 7; q.Format.Font.Color = Grigio;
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

    /// <summary>Intestazione della carta: logo a sinistra (alto al massimo 1,6 cm), ragione sociale, sede e contatti a destra, filetto blu sotto.</summary>
    static void Intestazione(HeaderFooter hf, CartaIntestata c, string titoloDoc)
    {
        var t = hf.AddTable();
        t.AddColumn(Unit.FromCentimeter(6)); t.AddColumn(Unit.FromCentimeter(11));
        t.Borders.Bottom.Width = 1; t.Borders.Bottom.Color = Blu;
        var r = t.AddRow(); r.VerticalAlignment = VerticalAlignment.Bottom; r.BottomPadding = Unit.FromCentimeter(0.15);
        if (c.logo is { } logo && CartaIntestata.TipoImmagine(logo) is not null)
        {
            var img = r.Cells[0].AddParagraph().AddImage("base64:" + Convert.ToBase64String(logo));
            img.LockAspectRatio = true; img.Height = Unit.FromCentimeter(1.6);
        }
        else
        {
            var nome = r.Cells[0].AddParagraph(c.ragioneSociale);
            nome.Format.Font.Size = 14; nome.Format.Font.Bold = true; nome.Format.Font.Color = Blu;
        }
        var d = r.Cells[1];
        d.Format.Alignment = ParagraphAlignment.Right;
        var rs = d.AddParagraph(c.ragioneSociale); rs.Format.Font.Size = 10; rs.Format.Font.Bold = true; rs.Format.Font.Color = Inchiostro;
        foreach (var riga in new[] { c.sede, c.contatti })
            if (riga is not null) { var pr = d.AddParagraph(riga); pr.Format.Font.Size = 7.5; pr.Format.Font.Color = Grigio; }
        var td = hf.AddParagraph(titoloDoc);
        td.Format.Font.Size = 7.5; td.Format.Font.Color = Grigio; td.Format.Alignment = ParagraphAlignment.Right; td.Format.SpaceBefore = Unit.FromPoint(3);
    }

    static void PiedeCarta(HeaderFooter hf, CartaIntestata c, string riservato)
    {
        var l = hf.AddParagraph(c.datiLegali ?? c.ragioneSociale);
        l.Format.Font.Size = 7; l.Format.Font.Color = Grigio; l.Format.Alignment = ParagraphAlignment.Center;
        l.Format.Borders.Top.Width = 0.5; l.Format.Borders.Top.Color = Grigio; l.Format.Borders.DistanceFromTop = Unit.FromPoint(3);
        var f = hf.AddParagraph();
        f.Format.Font.Size = 7; f.Format.Font.Color = Grigio; f.Format.Alignment = ParagraphAlignment.Center;
        f.AddText(riservato + " · pagina "); f.AddPageField(); f.AddText(" di "); f.AddNumPagesField();
    }

    static void Copertina(Section sec, Piano p, DateTime generatoIl, string utente, string nomeTipo, string? banca = null)
    {
        var fascia = sec.AddTable();
        fascia.AddColumn(Unit.FromCentimeter(17));
        var r = fascia.AddRow();
        r.Shading.Color = Blu; r.Height = Unit.FromCentimeter(7); r.VerticalAlignment = VerticalAlignment.Bottom;
        var t = r.Cells[0].AddParagraph($"Business plan {nomeTipo}");
        t.Format.Font.Size = 30; t.Format.Font.Bold = true; t.Format.Font.Color = Colors.White; t.Format.LeftIndent = Unit.FromCentimeter(0.6);
        t = r.Cells[0].AddParagraph($"{p.anni[0]}–{p.anni[^1]}");
        t.Format.Font.Size = 30; t.Format.Font.Bold = true; t.Format.Font.Color = Colors.White; t.Format.LeftIndent = Unit.FromCentimeter(0.6);
        var a = r.Cells[0].AddParagraph(p.azienda);
        a.Format.Font.Size = 16; a.Format.Font.Color = Colors.White; a.Format.LeftIndent = Unit.FromCentimeter(0.6); a.Format.SpaceAfter = Unit.FromCentimeter(0.6);
        sec.AddParagraph().Format.SpaceAfter = Unit.FromCentimeter(1);
        if (banca is not null)
        {
            var att = sec.AddParagraph();
            att.Format.Font.Size = 13; att.Format.SpaceAfter = Unit.FromCentimeter(0.6);
            att.AddText("Alla cortese attenzione di ");
            att.AddFormattedText(banca, TextFormat.Bold);
        }
        foreach (var (k, v) in banca is null ? new[]
        {
            ("Scenario", p.scenario),
            ("Bilancio di partenza", $"esercizio {p.annoBilancio}, {p.fonteBilancio} (schema CEE)"),
            ("Esercizi a confronto", string.Join(", ", p.colonne.Take(p.storici))),
            ("Flussi di cassa", $"prospetto finanziario {p.anni[0]}–{p.anni[^1]}"),
            ("Generato il", generatoIl.ToString("d MMMM yyyy, HH:mm", It) + $" da {utente}"),
        } : new[]
        {
            ("Periodo del piano", $"{p.anni[0]}–{p.anni[^1]}"),
            ("Bilancio di partenza", $"esercizio {p.annoBilancio} (schema CEE)"),
            ("Data", generatoIl.ToString("d MMMM yyyy", It)),
        })
        {
            var pr = sec.AddParagraph();
            pr.AddFormattedText(k + ": ", TextFormat.Bold);
            pr.AddText(v);
        }
        var rs = sec.AddParagraph(banca is null ? "Documento riservato a uso interno. Contiene il dettaglio dei dati aziendali: non diffonderlo fuori dall'azienda e dai suoi consulenti."
            : $"Documento riservato, predisposto da {p.azienda} per {banca} ai fini della valutazione del merito creditizio. Le proiezioni sono stime basate su ipotesi; le classi di rating indicate sono stime calcolate sui dati del piano, non rating ufficiali.");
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
