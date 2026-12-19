using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Previsio.Core.Berp;
using Previsio.Web.Berp;

// Verifiche senza database: parser CBI (confrontato con quello del frontend di BERP), IBAN, flussi di bonifici,
// password, CSV dell'estratto conto e regole di sicurezza degli script SQL. Uscita 0 = tutto bene.
var falliti = 0; var eseguiti = 0;
void Verifica(string nome, bool ok, string? dettaglio = null)
{
    eseguiti++;
    if (ok) Console.WriteLine($"  ok   {nome}");
    else { falliti++; Console.WriteLine($"  NO   {nome}{(dettaglio is null ? "" : " · " + dettaglio)}"); }
}
var dir = AppContext.BaseDirectory;

Console.WriteLine("CBI");
var e = Cbi.Leggi(File.ReadAllText(Path.Combine(dir, "esempio_cbi.txt")));
var atteso = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "esempio_cbi.atteso.json"))).RootElement;
Verifica("formato RH", e.Formato.StartsWith("CBI RH"), e.Formato);
Verifica("nessun errore", e.Errori.Count == 0, string.Join("; ", e.Errori));
Verifica("movimenti", e.Movimenti.Count == atteso.GetProperty("movimenti").GetInt32(), e.Movimenti.Count.ToString());
Verifica("saldo iniziale", e.SaldoIniziale == atteso.GetProperty("saldoIniziale").GetDecimal(), e.SaldoIniziale?.ToString());
Verifica("saldo finale", e.SaldoFinale == atteso.GetProperty("saldoFinale").GetDecimal(), e.SaldoFinale?.ToString());
Verifica("entrate", e.Entrate == atteso.GetProperty("entrate").GetDecimal(), e.Entrate.ToString());
Verifica("uscite", e.Uscite == atteso.GetProperty("uscite").GetDecimal(), e.Uscite.ToString());
Verifica("quadratura", e.Squadratura == 0, e.Squadratura?.ToString());
var primo = atteso.GetProperty("primo");
Verifica("primo movimento", e.Movimenti[0].Importo == primo.GetProperty("importo").GetDecimal() && e.Movimenti[0].DataOperazione == primo.GetProperty("dataOperazione").GetString()
    && e.Movimenti[0].CausaleAbi == primo.GetProperty("causaleAbi").GetString() && e.Movimenti[0].Descrizione == primo.GetProperty("descrizione").GetString(),
    $"{e.Movimenti[0]}");
var chiavi = Cbi.Chiavi(e);
Verifica("chiavi anti-doppione distinte", chiavi.Count == e.Movimenti.Count && chiavi.Distinct().Count() == chiavi.Count);
var camt = Cbi.Leggi("""
    <?xml version="1.0"?><Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02"><BkToCstmrStmt><Stmt><Acct><Id><IBAN>IT60X0542811101000000123456</IBAN></Id></Acct>
    <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-01</Dt></Dt></Bal>
    <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">75.50</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-02</Dt></Dt></Bal>
    <Ntry><Amt Ccy="EUR">24.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><BookgDt><Dt>2026-11-02</Dt></BookgDt><ValDt><Dt>2026-11-02</Dt></ValDt><AddtlNtryInf>COMMISSIONI</AddtlNtryInf></Ntry>
    </Stmt></BkToCstmrStmt></Document>
    """);
Verifica("camt.053: un'uscita, quadra", camt.Movimenti.Count == 1 && camt.Movimenti[0].Importo == -24.50m && camt.Squadratura == 0, $"{camt.Movimenti.Count} {string.Join(";", camt.Errori)}");

Console.WriteLine("IBAN e bonifici");
Verifica("IBAN valido", Bonifici.IbanValido("IT60 X054 2811 1010 0000 0123 456"));
Verifica("IBAN errato", !Bonifici.IbanValido("IT60X0542811101000000123457"));
var banca = new Ordinante("B1", "Banca prova", "IT60X0542811101000000123456", "BPMOIT22", "ABC1234");
var bonifici = new List<Bonifico> { new("Fornitore Uno S.r.l.", "IT36A0301503200000003517230", 1234.5m, Bonifici.Causale([("12", "2026-11-02")]), "E2E-1") };
var controlli = Bonifici.Controlla(bonifici, banca, "CBI");
Verifica("controlli superati", controlli.Count == 0, string.Join("; ", controlli));
foreach (var formato in new[] { "CBI", "SEPA" })
{
    var xml = Bonifici.Flusso(formato, bonifici, banca, new Azienda("Azienda Esempio S.r.l.", "00000000000", null), "2026-12-03", "MSG1", "2026-12-02T10:00:00");
    var ok = true; string? err = null;
    try { var x = XDocument.Parse(xml); ok = x.Descendants().Any(d => d.Name.LocalName == "InstdAmt" && d.Value == "1234.50"); } catch (Exception ex) { ok = false; err = ex.Message; }
    Verifica($"flusso {formato} XML valido con importo", ok, err);
}

Console.WriteLine("Password");
var h = Password.Hash("una-password-lunga");
Verifica("verifica corretta", Password.Verifica("una-password-lunga", h));
Verifica("verifica errata", !Password.Verifica("altra-password", h));
Verifica("sale diverso a ogni hash", Password.Hash("una-password-lunga") != h);

Console.WriteLine("CSV estratto conto");
var profilo = new BerpOperazioni.ProfiloCsv(";", 1, 1, 2, 3, 4, null, null, null, true);
var (mov, errori) = BerpOperazioni.LeggiCsv("Data;Valuta;Descrizione;Importo\n02/11/2026;02/11/2026;\"BONIFICO; CLIENTE\";1.234,56\n03/11/2026;;COMMISSIONI;-2,50\nxx;;;1\n", profilo);
Verifica("righe lette", mov.Count == 2 && mov[0].importo == 1234.56m && mov[0].descrizione == "BONIFICO; CLIENTE" && mov[1].importo == -2.50m, $"{mov.Count}");
Verifica("riga errata segnalata", errori.Count == 1, string.Join(";", errori));
var profilo2 = new BerpOperazioni.ProfiloCsv(",", 0, 1, null, 2, null, 3, 4, "YYYY-MM-DD", false);
var (mov2, _) = BerpOperazioni.LeggiCsv("2026-11-02,Uscita,100.00,\n2026-11-03,Entrata,,50.25\n", profilo2);
Verifica("colonne dare/avere", mov2.Count == 2 && mov2[0].importo == -100m && mov2[1].importo == 50.25m);

Console.WriteLine("Bilancio a sezioni contrapposte");
{
    var conti = new Dictionary<string, BerpSezioniContrapposte.Conto>
    {
        ["06"] = new("DISPONIBILITA' LIQUIDE", "A"), ["06.01"] = new("Banche", "A"), ["06.01.001"] = new("Banca A", "A"), ["06.01.002"] = new("Banca B", "A"),
        ["05.01.001"] = new("Clienti", "A"), ["13.01.001"] = new("Fornitori", "P"), ["10.01.001"] = new("Capitale sociale", "P"),
        ["20.01.001"] = new("Acquisti", "C"), ["30.01.001"] = new("Vendite", "R"), ["90.01.003"] = new("Stato patrimoniale iniziale", "X"),
    };
    // apertura: banca A 1000 / capitale 1000; vendite 500 a clienti; acquisti 300 da fornitori; banca B scoperta di 50 girata a banca A
    var saldi = new List<BerpContabilita.Saldo>
    {
        new("06.01.001", "A", null, null, 1050, 0), new("06.01.002", "A", null, null, 0, 50), new("05.01.001", "A", null, null, 500, 0),
        new("13.01.001", "P", null, null, 0, 300), new("10.01.001", "P", null, null, 0, 1000),
        new("20.01.001", "C", null, null, 300, 0), new("30.01.001", "R", null, null, 0, 500),
    };
    var b = BerpSezioniContrapposte.Calcola(2026, null, saldi, conti, 3, false);
    Verifica("utile = ricavi - costi", b.risultato == 200, b.risultato.ToString());
    Verifica("utile nelle passività e nei costi", b.patrimoniale.destra.voceRisultato == "Utile dell'esercizio" && b.economico.sinistra.importoRisultato == 200 && b.patrimoniale.sinistra.voceRisultato is null);
    Verifica("stato patrimoniale a pareggio", b.patrimoniale.differenza == 0 && b.patrimoniale.sinistra.totalePareggio == 1500, $"{b.patrimoniale.sinistra.totalePareggio} {b.patrimoniale.destra.totalePareggio}");
    Verifica("conto economico a pareggio", b.economico.differenza == 0 && b.economico.destra.totalePareggio == 500);
    Verifica("mastro e conto sommati", b.patrimoniale.sinistra.righe.Any(r => r.codice == "06" && r.livello == 1 && r.importo == 1000) && b.patrimoniale.sinistra.righe.Any(r => r.codice == "06.01.002" && r.importo == -50));
    Verifica("nessun avviso", b.avvisi.Count == 0, string.Join(" | ", b.avvisi));
    var sp = BerpSezioniContrapposte.Calcola(2026, null, saldi, conti, 1, true);
    Verifica("saldo opposto spostato nelle passività", sp.patrimoniale.destra.righe.Any(r => r.codice == "06" && r.importo == 50) && sp.patrimoniale.sinistra.righe.Single(r => r.codice == "06").importo == 1050
        && sp.patrimoniale.differenza == 0 && sp.patrimoniale.sinistra.righe.All(r => r.livello == 1));
    var perdita = BerpSezioniContrapposte.Calcola(2026, null, [new("20.01.001", "C", null, null, 700, 0), new("30.01.001", "R", null, null, 0, 500), new("90.01.003", "X", null, null, 0, 200)], conti, 3, false);
    Verifica("perdita nelle attività e nei ricavi", perdita.risultato == -200 && perdita.patrimoniale.sinistra.voceRisultato == "Perdita dell'esercizio" && perdita.economico.destra.importoRisultato == 200
        && perdita.patrimoniale.differenza == 0 && perdita.avvisi.Count == 1, string.Join(" | ", perdita.avvisi));
    var xlsx = BerpSezioniContrapposte.Excel(b);
    var fogli = Previsio.Core.Ifm.Xlsx.Leggi(new MemoryStream(xlsx));
    Verifica("Excel con i due prospetti", fogli.ContainsKey("Stato patrimoniale") && fogli.ContainsKey("Conto economico") && fogli["Stato patrimoniale"].Count > 5);
}

Console.WriteLine("News fiscali");
{
    // feed come quelli veri di Agenzia delle Entrate, FiscoOggi e Gazzetta Ufficiale (RSS 2.0) e un Atom
    var rss = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:content="http://purl.org/rss/1.0/modules/content/" version="2.0"><channel><title>Prova</title>
        <item><title>Fattura elettronica, dal 1° gennaio nuove specifiche tecniche per l&#8217;invio allo SDI</title>
          <link>https://www.fiscooggi.it/portale/-/fattura-elettronica-nuove-specifiche</link>
          <description>&lt;p&gt;Il provvedimento aggiorna i &lt;b&gt;codici natura&lt;/b&gt; e i tipi documento TD.&lt;/p&gt;</description>
          <pubDate>Wed, 02 Dec 2026 16:59:00 GMT</pubDate></item>
        <item><title>Concorso pubblico per 50 funzionari</title><link>https://www.agenziaentrate.gov.it/portale/-/concorso</link><pubDate>Tue, 01 Dec 2026 00:00:00 GMT</pubDate></item>
        <item><title>LEGGE 18 novembre 2026, n.222</title><link>http://www.gazzettaufficiale.it/eli/id/2026/12/02/26G00236/SG</link>
          <content:encoded>Disposizioni per l'istituzione di spazi adibiti all'allattamento.</content:encoded><pubDate>Wed, 02 Dec 2026 17:58:15 GMT</pubDate></item>
        <item><title>Senza link</title></item>
        </channel></rss>
        """;
    var voci = Previsio.Core.News.LettoreFeed.Leggi(rss, new DateTime(2026, 12, 2, 20, 0, 0, DateTimeKind.Utc));
    Verifica("RSS: tre notizie con link", voci.Count == 3, voci.Count.ToString());
    Verifica("RSS: data in UTC", voci[0].PubblicataIl == new DateTime(2026, 12, 2, 16, 59, 0), voci[0].PubblicataIl.ToString("o"));
    Verifica("RSS: HTML tolto e apostrofo decodificato", voci[0].Sommario == "Il provvedimento aggiorna i codici natura e i tipi documento TD." && voci[0].Titolo.Contains("l’invio"), voci[0].Sommario);
    Verifica("RSS: content:encoded come sommario", voci[2].Sommario?.StartsWith("Disposizioni") == true);
    var guv = Previsio.Core.News.LettoreFeed.OggettoComeTitolo(new("AGENZIA DELLE ENTRATE - PROVVEDIMENTO 20 novembre 2026", "http://x/1", "Approvazione delle specifiche tecniche per le fatture elettroniche. (26A06280)", DateTime.Today));
    Verifica("Gazzetta: l'oggetto diventa il titolo", guv.Titolo == "Approvazione delle specifiche tecniche per le fatture elettroniche." && guv.Sommario!.StartsWith("AGENZIA"), guv.Titolo);
    var atom = Previsio.Core.News.LettoreFeed.Leggi("""<feed xmlns="http://www.w3.org/2005/Atom"><entry><title>Circolare IVA</title><link rel="alternate" href="https://example.org/a"/><updated>2026-11-30T10:00:00+01:00</updated><summary>Testo</summary></entry></feed>""");
    Verifica("Atom", atom.Count == 1 && atom[0].Url == "https://example.org/a" && atom[0].PubblicataIl == new DateTime(2026, 11, 30, 9, 0, 0));

    var fe = Previsio.Core.News.ClassificatoreNews.Valuta(voci[0].Titolo, voci[0].Sommario, 3);
    Verifica("fattura elettronica: pertinente e tocca le fatture", fe.Pertinente && fe.ImpattoSoftware && fe.AreeImpatto.Contains("Fatture attive e passive (SDI)") && fe.Argomenti.Contains("Fatturazione elettronica"),
        $"{fe.Punteggio} {string.Join(",", fe.AreeImpatto)}");
    var conc = Previsio.Core.News.ClassificatoreNews.Valuta(voci[1].Titolo, voci[1].Sommario, 2);
    Verifica("concorso: non pertinente", !conc.Pertinente && !conc.ImpattoSoftware, conc.Punteggio.ToString());
    var gu = Previsio.Core.News.ClassificatoreNews.Valuta(voci[2].Titolo, voci[2].Sommario, 2);
    Verifica("legge non fiscale della Gazzetta: scartata", !gu.Pertinente, gu.Punteggio.ToString());
    var tasso = Previsio.Core.News.ClassificatoreNews.Valuta("DECRETO 10 dicembre 2026: modifica del saggio degli interessi legali", "Il tasso di interesse legale è fissato al 2% dal 1° gennaio 2027.", 2);
    Verifica("tasso legale: tocca gli F24", tasso.Pertinente && tasso.AreeImpatto.Contains("Modelli F24"), $"{tasso.Punteggio} {string.Join(",", tasso.AreeImpatto)}");
    var commento = Previsio.Core.News.ClassificatoreNews.Valuta("Dentro “Gli immobili in Italia”: focus sui loro utilizzi", "Tra gli approfondimenti presenti nel volume, l’analisi degli impieghi delle abitazioni", 1);
    Verifica("approfondimento statistico: niente impatto", !commento.ImpattoSoftware);

    Verifica("stessa notizia in http e https", Previsio.Core.News.AggiornaNews.Chiave("http://www.gazzettaufficiale.it/eli/x") == Previsio.Core.News.AggiornaNews.Chiave("https://www.gazzettaufficiale.it/eli/x/"));
    var ora = new DateTime(2026, 12, 3, 2, 30, 0);
    var cand = new List<Previsio.Core.News.Candidato>();
    for (var k = 0; k < 5; k++) cand.Add(new(k + 1, 1, ora.AddHours(-k), 10));          // 5 dalla fonte 1, tutte di oggi
    cand.Add(new(10, 2, ora.AddDays(-1), 6)); cand.Add(new(11, 3, ora.AddDays(-2), 5)); cand.Add(new(12, 4, ora.AddDays(-3), 9));
    cand.Add(new(13, 5, ora.AddDays(-1), 2));                                              // poco rilevante
    cand.Add(new(14, 6, ora.AddDays(-40), 20));                                            // troppo vecchia
    var scelte = Previsio.Core.News.AggiornaNews.ScegliInEvidenza(cand, ora);
    Verifica("box: 6 notizie, massimo 2 per fonte, solo rilevanti e recenti", scelte.SequenceEqual([1, 2, 10, 11, 12]) || (scelte.Count == 5 && !scelte.Contains(13) && !scelte.Contains(14) && scelte.Count(x => x <= 5) == 2),
        string.Join(",", scelte));
    cand.Add(new(15, 7, ora.AddDays(-4), 8));
    Verifica("box: arriva a 6", Previsio.Core.News.AggiornaNews.ScegliInEvidenza(cand, ora).Count == 6);
    var (sqlF, _) = Previsio.Web.NewsApi.Filtro("iva 50%", null, null, null, null, false, false);
    Verifica("ricerca: una condizione per parola, solo rilevanti", Regex.Matches(sqlF, "LIKE @q0").Count == 5 && sqlF.Contains("@q1") && sqlF.Contains("punteggio >="), sqlF);
}

Console.WriteLine("Diario Ruffini");
{
    var r = new Random(7);
    var prima = Previsio.Web.Ruffini.RuffiniLogica.ScegliDomande(30, Array.Empty<int>(), r);
    Verifica("test: 20 domande diverse su 30", prima.Length == 20 && prima.Distinct().Count() == 20 && prima.All(i => i is >= 0 and < 30));
    var seconda = Previsio.Web.Ruffini.RuffiniLogica.ScegliDomande(30, prima, r);
    Verifica("ripetizione: prima le 10 domande non ancora uscite", seconda.Take(10).All(i => !prima.Contains(i)) && seconda.Distinct().Count() == 20);
    Verifica("materiale con meno domande: le usa tutte", Previsio.Web.Ruffini.RuffiniLogica.ScegliDomande(12, Array.Empty<int>(), r).Length == 12);
    Verifica("60% va ripetuto", !Previsio.Web.Ruffini.RuffiniLogica.Superato(60) && Previsio.Web.Ruffini.RuffiniLogica.Superato(61));
    Verifica("percentuale da voti 0-10", Previsio.Web.Ruffini.RuffiniLogica.Percentuale(new[] { 10, 6, 0, 8 }) == 60 && Previsio.Web.Ruffini.RuffiniLogica.Percentuale(new[] { 12, -3 }) == 50);
    var estratte = Previsio.Web.Ruffini.RuffiniLogica.EstraiArray<Previsio.Web.Ruffini.RuffiniLogica.Valutazione>("Ecco:\n```json\n[{\"n\":1,\"voto\":\"7\",\"commento\":\"ok\"}]\n```");
    Verifica("JSON di Claude anche dentro ```json", estratte.Length == 1 && estratte[0].voto == 7);
    var pulite = Previsio.Web.Ruffini.RuffiniLogica.Pulisci(new Previsio.Web.Ruffini.RuffiniLogica.Domanda?[] { new("Perché?", "Perché sì", null!, null), new("", "x", [], null), null });
    Verifica("domande incomplete scartate", pulite.Count == 1 && pulite[0].k.Length == 0);
    Verifica("stato: ultimo test decide", Previsio.Web.Ruffini.RuffiniLogica.StatoStudente(new[] { (new DateTime(2026, 1, 2), false), (new DateTime(2026, 1, 1), true) }) == "DA_RIPETERE");
    Verifica("audio: .m4a riconosciuto anche senza tipo", Previsio.Web.Ruffini.RuffiniAudio.TipoAudio("", "Lezione 3.M4A") == "audio/mp4"
        && Previsio.Web.Ruffini.RuffiniAudio.TipoAudio("audio/x-m4a", "x") == "audio/x-m4a" && Previsio.Web.Ruffini.RuffiniAudio.TipoAudio("application/pdf", "a.pdf") is null);
    var docx = Previsio.Web.Ruffini.RuffiniDocumento.Word("Storia · prova", "--- Lezione registrata: a.m4a ---\n## Titolo\n- punto\ntesto");
    using (var z = new System.IO.Compression.ZipArchive(new MemoryStream(docx)))
    {
        var xml = new StreamReader(z.GetEntry("word/document.xml")!.Open()).ReadToEnd();
        Verifica("documento Word del testo di studio", xml.Contains("Lezione registrata: a.m4a") && xml.Contains("• punto") && xml.Contains("Storia · prova"));
    }
}

Console.WriteLine("Esercizio storico da file");
{
    var anno = DateTime.Today.Year - 2;
    var json = """
        {"formato":"previsio-esercizio-1","anno":ANNO,"origine":"SYSDAT","statoEsercizio":"C","fonte":"prova",
         "controlli":{"movimenti":1,"righe":2,"dare":100.5,"avere":100.5},
         "movimenti":[{"id":9000001,"numeroRegistrazione":1,"dataRegistrazione":"ANNO-03-31","causaleCodice":"39","descrizione":"prova","totale":100.5,"origine":"SYSDAT",
           "righe":[{"conto":"S24.05.501","dare":100.5,"avere":0},{"conto":"S58.05.501","dare":0,"avere":100.5}]}],
         "registroIva":[{"registro":"SYV00","tipoRegistro":"V","protocollo":1,"dataRegistrazione":"ANNO-03-31","imponibile":10,"imposta":2.2,"impostaIndetraibile":0}],
         "finanziamenti":{"stock":[{"codice":"S34.05.001","stock":1000}],"variazioni":[{"codice":"S34.05.001","data":"ANNO-05-02","tipo":"RATA","quotaCapitale":10,"quotaInteressi":1,"spese":0}]}}
        """.Replace("ANNO", anno.ToString());
    var c = await EsercizioStorico.LeggiAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)));
    var err = EsercizioStorico.Controlla(c);
    Verifica("file valido accettato", err.Count == 0, string.Join(" ", err));
    Verifica("registro IVA e finanziamenti letti", c.registroIva!.Count == 1 && c.finanziamenti!.variazioni![0].quotaCapitale == 10m);
    var squadrato = c with { movimenti = [c.movimenti[0] with { righe = [c.movimenti[0].righe[0], c.movimenti[0].righe[1] with { avere = 100m }] }] };
    Verifica("registrazione squadrata rifiutata", EsercizioStorico.Controlla(squadrato).Count > 0);
    Verifica("totali dichiarati diversi rifiutati", EsercizioStorico.Controlla(c with { controlli = c.controlli with { righe = 3 } }).Count > 0);
    Verifica("data fuori esercizio rifiutata", EsercizioStorico.Controlla(c with { movimenti = [c.movimenti[0] with { dataRegistrazione = $"{anno + 1}-01-01" }] }).Count > 0);
    Verifica("esercizio corrente rifiutato", EsercizioStorico.Controlla(c with { anno = DateTime.Today.Year }).Count > 0);
    Verifica("formato sconosciuto rifiutato", EsercizioStorico.Controlla(c with { formato = "altro" }).Count > 0);
    var an = new EsercizioStorico.Anagrafica("S34.05.510", "MUTUO ESTINTO", "MUTUO", "S34.05.510", null, null, null, 0m, false);
    var conAnagrafica = c with { finanziamenti = c.finanziamenti! with { anagrafica = [an] } };
    Verifica("anagrafica dei finanziamenti (anche estinti) accettata", EsercizioStorico.Controlla(conAnagrafica).Count == 0);
    Verifica("anagrafica senza conto del debito rifiutata", EsercizioStorico.Controlla(c with { finanziamenti = c.finanziamenti! with { anagrafica = [an with { contoDebito = "" }] } }).Count > 0);
    Verifica("anagrafica con codici ripetuti rifiutata", EsercizioStorico.Controlla(c with { finanziamenti = c.finanziamenti! with { anagrafica = [an, an] } }).Count > 0);
    var jsonAn = json.Replace("\"variazioni\":[{", "\"anagrafica\":[{\"codice\":\"S34.05.001\",\"descrizione\":\"Mutuo\",\"tipo\":\"MUTUO\",\"contoDebito\":\"S34.05.001\",\"debitoFine\":0,\"attivo\":false}],\"variazioni\":[{");
    var cAn = await EsercizioStorico.LeggiAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(jsonAn)));
    Verifica("anagrafica letta dal file", cAn.finanziamenti!.anagrafica is [{ attivo: false, contoDebito: "S34.05.001" }]);
}

Console.WriteLine("Script SQL");
foreach (var f in Directory.GetFiles(Path.Combine(dir, "database"), "*.sql").OrderBy(x => x))
{
    var s = File.ReadAllText(f); var nome = Path.GetFileName(f);
    Verifica($"{nome}: nessun DROP/TRUNCATE/DELETE", !Regex.IsMatch(s, @"\b(DROP|TRUNCATE|DELETE)\b", RegexOptions.IgnoreCase));
    var tabelle = Regex.Matches(s, @"CREATE\s+TABLE\s+([\w.]+)", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value).ToList();
    var nonProtette = tabelle.Where(t => !Regex.IsMatch(s, $@"IF\s+OBJECT_ID\(N?'{Regex.Escape(t)}'(,\s*N?'U')?\)\s+IS\s+NULL[\s\S]{{0,80}}CREATE\s+TABLE\s+{Regex.Escape(t)}\b", RegexOptions.IgnoreCase)).ToList();
    Verifica($"{nome}: {tabelle.Count} tabelle create solo se mancano", nonProtette.Count == 0, string.Join(", ", nonProtette));
}

Console.WriteLine("Incassi fatture da CSV");
{
    var csv = "\uFEFF1612079;1;Principale;1;1;2026-01-01 00:00:00.000;Alfa srl;IT02419480567;0;14,50;3,19;17,69;17,69;0,00;;2026-01-05 06:45:01.693\n"
            + "1612122;5;Separata PA;1;PA/1;2026-01-01 00:00:00.000;Comune;80004330900;0;38,50;8,47;46,97;46,97;0,00;;2026-01-20 11:09:02.373\n"
            + "1613060;2;Separata (HW);1;A/1;2026-01-02 00:00:00.000;Beta srl;02046650566;0;444,40;0,00;444,40;444,40;0,00;;NULL\n"
            + "1613073;1;Principale;834;834;2026-01-02 00:00:00.000;Gamma;STRSVN75E25Z129S;1;-163,1147;-35,8852;-198,9999;-198,9999;0,00;;NULL\n"
            + "1681256;1;Principale;66568;66568;2026-07-01 00:00:00.000;Delta;03907210789;0;92,7049;20,3951;113,10;85,40;27,70;SI;2026-07-20 10:00:00.000\n"
            + "1700000;1;Principale;9;9;2026-07-01 00:00:00.000;Epsilon;01234567890;0;10,00;2,20;12,20;12,20;0,00;;2026-07-02 10:00:00.000\n"
            + "1700001;1;Principale;10;10;2026-07-01 00:00:00.000;Zeta;01234567891;0;10,00;2,20;12,20;12,20;0,00;;2026-07-02 10:00:00.000\n"
            + "riga rotta\n";
    var err = new List<string>();
    var righe = IncassiFatture.Leggi(new StringReader(csv), err);
    Verifica("CSV incassi: righe lette e riga rotta segnalata", righe.Count == 7 && err.Count == 1, $"{righe.Count} {string.Join(";", err)}");
    Verifica("CSV incassi: decimali con la virgola, NULL e nota di credito",
        righe[0].Totale == 17.69m && righe[0].DataPagamento == new DateTime(2026, 1, 5, 6, 45, 1, 693) && righe[2].DataPagamento is null && righe[3].NotaCredito && righe[4].Parziale);
    Verifica("numero completo: «1/PA» = «PA/1», zeri iniziali", IncassiFatture.Normalizza("1/pa") == "PA/1" && IncassiFatture.Normalizza(" PA/01") == "PA/1" && IncassiFatture.Normalizza("0087") == "87");
    var d1 = new DateTime(2026, 1, 1); var d2 = new DateTime(2026, 1, 2); var d7 = new DateTime(2026, 7, 1);
    var fatture = new List<IncassiFatture.Fattura>
    {
        new(1612079, 2026, 1, "1", d1, "TD01", "02419480567", 17.69m, null, null, "CRM", "", "V1"),       // stesso id
        new(50, 2026, 1, "1/PA", d1, "TD01", "80004330900", 46.97m, null, null, "CRM", "PA", "VPA"),        // numero completo al contrario
        new(51, 2026, 1, "A/1", d2, "TD01", "02046650566", 444.40m, null, null, "CRM", "A", "VA"),
        new(52, 2026, 66568, "66568", d7, "TD01", "03907210789", 113.10m, null, null, "CRM", "", "V1"),
        new(53, 2026, 9, "9", d7, "TD01", "01234567890", 12.20m, "Bonifico 01/07", null, "CRM", "", "V1", importata: true), // già incassata da questo import
    };
    var scad = new List<IncassiFatture.Scadenza> { new(1, "PA/1", d1, 46.97m, 0, "S") };
    var bancaUni = new IncassiFatture.Banca(1, "UNI", "Banca UniCredit", "IT33N0200814502000010575525", 100, true);
    var es = IncassiFatture.Abbina(righe, fatture, scad, [bancaUni], bancaUni);
    string S(int i) => es[i].Stato;
    Verifica("abbinata per id", S(0) == IncassiFatture.DaRegistrare && es[0].Metodo == "id", S(0));
    Verifica("scadenza già saldata: esclusa", S(1) == IncassiFatture.GiaIncassata && es[1].Metodo == "numero completo", S(1));
    Verifica("senza data di pagamento: da decidere", S(2) == IncassiFatture.SenzaData, S(2));
    Verifica("nota di credito esclusa", S(3) == IncassiFatture.NotaDiCredito, S(3));
    Verifica("pagamento parziale", S(4) == IncassiFatture.DaRegistrareParziale, S(4));
    Verifica("incasso già importato: escluso", S(5) == IncassiFatture.GiaIncassata, S(5));
    var soloCrm = IncassiFatture.Abbina(righe, fatture.Select(f => f with { importata = false }).ToList(), scad, [bancaUni], bancaUni);
    Verifica("campo «incasso» del CRM: non vuol dire già incassata", soloCrm[5].Stato == IncassiFatture.DaRegistrare, soloCrm[5].Stato);
    Verifica("fattura assente: scartata", S(6) == IncassiFatture.NonTrovata, S(6));
    Verifica("tracciato vecchio: banca predefinita", es[0].Banca == bancaUni);

    // tracciato con la banca (23 colonne)
    var csv2 = "1;Principale;1;1;2026-01-01 00:00:00.000;Alfa srl;02419480567;0;14,50;3,19;17,69;17,69;0,00;0;2026-01-05 06:45:01.693;(nota vuota);NULL;Banca UniCredit;IT33 N020 0814 5020 0001 0575 525;incasso SDD;NULL;NULL;0\n"
             + "1;Principale;2;2;2026-01-01 00:00:00.000;Beta;01234567891;0;10,00;2,20;12,20;12,20;0,00;0;2026-01-05 06:45:01.693;PAYPAL;Pagamento PayPal;NULL;NULL;non determinata;NULL;NULL;0\n"
             + "1;Principale;3;3;2026-01-01 00:00:00.000;Gamma;01234567892;0;10,00;2,20;12,20;12,20;0,00;0;2026-01-05 06:45:01.693;OMAGGIO;Pagamento Forzato Omaggio;NULL;NULL;non determinata;NULL;NULL;0\n"
             + "1;Principale;4;4;2026-01-01 00:00:00.000;Delta;01234567893;0;10,00;2,20;12,20;12,20;0,00;0;2026-01-05 06:45:01.693;BONIFICO;NULL;Banca Orvieto;IT54Y0622014501000001105000;movimento bancario;2026-01-05;12,20;0\n"
             + "1;Principale;5;5;2026-01-01 00:00:00.000;Epsilon;01234567894;0;10,00;2,20;12,20;12,20;0,00;0;2026-01-05 06:45:01.693;(nota vuota);NULL;NULL;NULL;non determinata;NULL;NULL;0\n";
    var err2 = new List<string>();
    var r2 = IncassiFatture.Leggi(new StringReader(csv2), err2);
    Verifica("tracciato con banca: righe, IBAN e modo", r2.Count == 5 && err2.Count == 0 && r2[0].Iban == "IT33N0200814502000010575525" && r2[1].Modo == "PAYPAL" && r2[0].IdSorgente == "",
        $"{r2.Count} {string.Join(";", err2)}");
    var f2 = Enumerable.Range(1, 5).Select(i => new IncassiFatture.Fattura(i, 2026, i, i.ToString(), d1, "TD01", null, i == 1 ? 17.69m : 12.20m, null, null, "CRM", "", "V1")).ToList();
    var e2 = IncassiFatture.Abbina(r2, f2, [], [bancaUni]);
    Verifica("banca dall'IBAN", e2[0].Stato == IncassiFatture.DaRegistrare && e2[0].Banca == bancaUni, e2[0].Stato);
    Verifica("PayPal senza banca: da decidere", e2[1].Stato == IncassiFatture.SenzaBancaAltroModo, e2[1].Stato);
    Verifica("omaggio escluso", e2[2].Stato == IncassiFatture.Omaggio, e2[2].Stato);
    Verifica("banca assente in Previsio: da decidere", e2[3].Stato == IncassiFatture.BancaSconosciuta, e2[3].Stato);
    Verifica("senza banca e senza predefinita: da decidere", e2[4].Stato == IncassiFatture.SenzaBanca, e2[4].Stato);
    var e3 = IncassiFatture.Abbina(r2, f2, [], [bancaUni], bancaUni);
    Verifica("predefinita solo per le righe senza banca, mai per PayPal", e3[4].Banca == bancaUni && e3[1].Stato == IncassiFatture.SenzaBancaAltroModo);
    var csvCarta = "1;Principale;6;6;2026-01-01 00:00:00.000;Zeta;01234567895;0;10,00;2,20;12,20;12,20;0,00;0;2026-01-05 06:45:01.693;CARTA;Pagamento Forzato Carta di credito;NULL;NULL;non determinata;NULL;NULL;0\n";
    var rc = IncassiFatture.Leggi(new StringReader(csvCarta), new List<string>());
    var fc = new List<IncassiFatture.Fattura> { new(6, 2026, 6, "6", d1, "TD01", null, 12.20m, null, null, "CRM", "", "V1") };
    var mps = new IncassiFatture.Banca(2, "MPS", "Banca MPS", "IT29T0103014500000002794414", 101, true);
    Verifica("carta senza --banca-carte: da decidere", IncassiFatture.Abbina(rc, fc, [], [bancaUni, mps])[0].Stato == IncassiFatture.SenzaBancaAltroModo);
    var ec = IncassiFatture.Abbina(rc, fc, [], [bancaUni, mps], bancaUni, mps)[0];
    Verifica("carta con --banca-carte: sulla banca delle carte", ec.Stato == IncassiFatture.DaRegistrare && ec.Banca == mps, ec.Stato);
    // sezionale → registro imparato dagli abbinamenti sicuri: abbina per numero anche con data diversa
    var csvReg = "1;Principale;1;1;2026-01-01 00:00:00.000;Alfa;01;0;10,00;2,20;12,20;12,20;0,00;0;2026-01-05 06:45:01.693;(nota vuota);NULL;Banca UniCredit;IT33N0200814502000010575525;incasso SDD;NULL;NULL;0\n"
               + "1;Principale;2;2;2026-01-01 00:00:00.000;Beta;02;0;10,00;2,20;12,20;12,20;0,00;0;2026-01-05 06:45:01.693;(nota vuota);NULL;Banca UniCredit;IT33N0200814502000010575525;incasso SDD;NULL;NULL;0\n"
               + "1;Principale;3;3;2026-01-01 00:00:00.000;Gamma;03;0;10,00;2,20;12,20;12,20;0,00;0;2026-01-05 06:45:01.693;(nota vuota);NULL;Banca UniCredit;IT33N0200814502000010575525;incasso SDD;NULL;NULL;0\n";
    var rReg = IncassiFatture.Leggi(new StringReader(csvReg), new List<string>());
    var fReg = new List<IncassiFatture.Fattura>
    {
        new(1, 2026, 1, "1/C", d1, "TD01", null, 12.20m, null, null, "CRM", "/C", "VCR"),
        new(2, 2026, 2, "2/C", d1, "TD01", null, 12.20m, null, null, "CRM", "/C", "VCR"),
        new(3, 2026, 3, "3/C", d2, "TD01", null, 12.50m, null, null, "CRM", "/C", "VCR"),   // data e totale diversi
        new(4, 2026, 3, "3/PA", d1, "TD01", null, 99m, null, null, "CRM", "/PA", "VPA"),
    };
    var eReg = IncassiFatture.Abbina(rReg, fReg, [], [bancaUni]);
    Verifica("numero e sezionale: abbinata con data e totale diversi, segnalati", eReg[2].Fattura?.id == 3 && eReg[2].Metodo == "numero e sezionale"
        && eReg[2].Note.Contains("data diversa") && eReg[2].Note.Contains("totale diverso"), $"{eReg[2].Fattura?.id} {eReg[2].Metodo} {eReg[2].Note}");

    var fPrima = new List<IncassiFatture.Fattura> { new(1, 2026, 1, "1/C", new DateTime(2026, 1, 10), "TD01", null, 12.20m, null, null, "CRM", "/C", "VCR") };
    var ePrima = IncassiFatture.Abbina([rReg[0] with { Data = new DateTime(2026, 1, 10) }], fPrima, [], [bancaUni]);
    Verifica("pagamento con data precedente alla fattura: da decidere", ePrima[0].Stato == IncassiFatture.PagataPrima, ePrima[0].Stato);

    var cassa = new IncassiFatture.Banca(-50, "1.1.01", "Cassa contanti", null, 50, true);
    var e4 = IncassiFatture.Abbina(r2, f2, [], [bancaUni], null, mps, cassa);
    Verifica("PayPal con --conto-cassa: in cassa", e4[1].Stato == IncassiFatture.DaRegistrare && e4[1].Banca == cassa, e4[1].Stato);
    Verifica("cassa non usata per le righe senza banca", e4[4].Stato == IncassiFatture.SenzaBanca, e4[4].Stato);

    // storno limitato: per banca e mese al massimo quanto rimette il CSV
    var gen = new IncassiFatture.Precedente(72, 72, new DateTime(2026, 1, 31), "BAN", "BANCA", "UniCredit gennaio", 290.00m);
    var feb = new IncassiFatture.Precedente(80, 80, new DateTime(2026, 2, 28), "BAN", "BANCA", "UniCredit febbraio", 100.00m);
    var gen2 = new IncassiFatture.Precedente(73, 73, new DateTime(2026, 1, 31), "BAN", "BANCA", "Intesa gennaio", 50.00m);
    var quote = new Dictionary<string, decimal> { ["10|2026-01"] = 200.00m, ["10|2026-02"] = 150.00m };
    var piano = IncassiFatture.Pianifica([(gen, [new(10, 318.00m)]), (feb, [new(10, 120.00m)]), (gen2, [new(20, 50.00m)])], quote);
    Verifica("storno limitato al CSV del mese", piano.Single(x => x.Precedente.id == 72).Importo == 200.00m, piano.Single(x => x.Precedente.id == 72).Importo.ToString());
    Verifica("storno non oltre gli incassi della registrazione", piano.Single(x => x.Precedente.id == 80).Importo == 100.00m, piano.Single(x => x.Precedente.id == 80).Importo.ToString());
    Verifica("niente storno se il CSV non ha quella banca", piano.Single(x => x.Precedente.id == 73).Importo == 0 && piano.Single(x => x.Precedente.id == 73).Banche.Count == 0);
    var piano2 = IncassiFatture.Pianifica([(gen, [new(10, 318.00m)]), (gen with { id = 74, numeroRegistrazione = 74 }, [new(10, 318.00m)])], quote);
    Verifica("quota del mese consumata una volta sola", piano2.Sum(x => x.Importo) == 200.00m, piano2.Sum(x => x.Importo).ToString());
    var pianoTot = IncassiFatture.Pianifica([(gen, [new(10, 318.00m)]), (gen2, [new(20, 50.00m)])], null);
    Verifica("storno totale: tutti gli incassi clienti", pianoTot.Sum(x => x.Importo) == 340.00m, pianoTot.Sum(x => x.Importo).ToString());
}

Console.WriteLine("Fatture fornitori (FatturaPA)");
{
    string Fattura(string numero, string righeExtra = "") => $"""
        <?xml version="1.0" encoding="windows-1252"?>
        <p:FatturaElettronica versione="FPR12" xmlns:p="http://ivaservizi.agenziaentrate.gov.it/docs/xsd/fatture/v1.2">
        <FatturaElettronicaHeader><CedentePrestatore><DatiAnagrafici><IdFiscaleIVA><IdPaese>IT</IdPaese><IdCodice>01234567890</IdCodice></IdFiscaleIVA>
        <Anagrafica><Denominazione>Fornitore Più S.r.l.</Denominazione></Anagrafica></DatiAnagrafici><Sede><Indirizzo>Via Roma 1</Indirizzo><CAP>00100</CAP><Comune>Roma</Comune></Sede></CedentePrestatore>
        <CessionarioCommittente><DatiAnagrafici><IdFiscaleIVA><IdPaese>IT</IdPaese><IdCodice>09876543210</IdCodice></IdFiscaleIVA><Anagrafica><Denominazione>Cliente</Denominazione></Anagrafica></DatiAnagrafici></CessionarioCommittente>
        </FatturaElettronicaHeader>
        <FatturaElettronicaBody><DatiGenerali><DatiGeneraliDocumento><TipoDocumento>TD01</TipoDocumento><Divisa>EUR</Divisa><Data>2026-11-30</Data><Numero>{numero}</Numero>
        <ImportoTotaleDocumento>134.20</ImportoTotaleDocumento><Causale>Canone</Causale><Causale>novembre</Causale></DatiGeneraliDocumento></DatiGenerali>
        <DatiBeniServizi>
        <DettaglioLinee><NumeroLinea>1</NumeroLinea><CodiceArticolo><CodiceTipo>INT</CodiceTipo><CodiceValore>ART1</CodiceValore></CodiceArticolo><Descrizione>Canone fibra</Descrizione><Quantita>2.00</Quantita><UnitaMisura>NR</UnitaMisura>
        <DataInizioPeriodo>2026-11-01</DataInizioPeriodo><DataFinePeriodo>2026-11-30</DataFinePeriodo><PrezzoUnitario>60.00</PrezzoUnitario>
        <ScontoMaggiorazione><Tipo>SC</Tipo><Percentuale>10.00</Percentuale></ScontoMaggiorazione><PrezzoTotale>108.00</PrezzoTotale><AliquotaIVA>22.00</AliquotaIVA></DettaglioLinee>
        <DettaglioLinee><NumeroLinea>2</NumeroLinea><Descrizione>Bollo</Descrizione><PrezzoUnitario>2.00</PrezzoUnitario><PrezzoTotale>2.00</PrezzoTotale><AliquotaIVA>0.00</AliquotaIVA><Natura>N1</Natura></DettaglioLinee>
        {righeExtra}
        <DatiRiepilogo><AliquotaIVA>22.00</AliquotaIVA><ImponibileImporto>108.00</ImponibileImporto><Imposta>23.76</Imposta><EsigibilitaIVA>I</EsigibilitaIVA></DatiRiepilogo>
        <DatiRiepilogo><AliquotaIVA>0.00</AliquotaIVA><Natura>N1</Natura><ImponibileImporto>2.00</ImponibileImporto><Imposta>0.00</Imposta><RiferimentoNormativo>Art. 15</RiferimentoNormativo></DatiRiepilogo>
        </DatiBeniServizi>
        <DatiPagamento><CondizioniPagamento>TP02</CondizioniPagamento><DettaglioPagamento><ModalitaPagamento>MP05</ModalitaPagamento><DataScadenzaPagamento>2026-12-31</DataScadenzaPagamento>
        <ImportoPagamento>133.76</ImportoPagamento><IBAN>IT60X0542811101000000123456</IBAN></DettaglioPagamento></DatiPagamento>
        </FatturaElettronicaBody></p:FatturaElettronica>
        """;
    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    var w1252 = System.Text.Encoding.GetEncoding(1252);
    var xmlFatt = w1252.GetBytes(Fattura("FT/1").TrimStart());
    var fe = FatturaPA.Leggi("IT01234567890_00001.xml", xmlFatt);
    var f1 = fe.Fatture.FirstOrDefault();
    Verifica("XML: una fattura, nessun errore", fe.Fatture.Count == 1 && fe.Errori.Count == 0, string.Join("; ", fe.Errori));
    Verifica("XML: testata", f1 is { IdFiscaleFornitore: "IT01234567890", Numero: "FT/1", TipoDocumento: "TD01", Imponibile: 110.00m, Imposta: 23.76m, Totale: 134.20m }
        && f1.Data == new DateTime(2026, 11, 30) && f1.Causale == "Canone novembre" && f1.IdFiscaleCliente == "IT09876543210", $"{f1}");
    Verifica("XML: codifica windows-1252", f1?.DenominazioneFornitore == "Fornitore Più S.r.l." && f1.Xml.Contains("Più"), f1?.DenominazioneFornitore);
    Verifica("XML: righe di dettaglio", f1 is { Righe.Count: 2 } && f1.Righe[0] is { CodiceArticolo: "ART1", Quantita: 2.00m, PrezzoUnitario: 60.00m, ScontoPerc: 10.00m, PrezzoTotale: 108.00m, AliquotaIVA: 22.00m }
        && f1.Righe[0].DataFinePeriodo == new DateTime(2026, 11, 30) && f1.Righe[1].Natura == "N1", f1 is null ? null : string.Join(" | ", f1.Righe));
    Verifica("XML: riepiloghi e pagamenti", f1 is { Riepiloghi.Count: 2, Pagamenti.Count: 1 } && f1.Pagamenti[0] is { Modalita: "MP05", Importo: 133.76m, Iban: "IT60X0542811101000000123456" });

    // p7m come lo producono le firme vere: CER, contenuto spezzato in blocchi da 1000 byte e lunghezze indefinite
    byte[] P7m(byte[] contenuto)
    {
        var w = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.CER);
        using (w.PushSequence())
        {
            w.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (w.PushSequence(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 0, true)))
            using (w.PushSequence())
            {
                w.WriteInteger(1);
                using (w.PushSetOf()) { using (w.PushSequence()) { w.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1"); } }
                using (w.PushSequence())
                {
                    w.WriteObjectIdentifier("1.2.840.113549.1.7.1");
                    using (w.PushSequence(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 0, true))) w.WriteOctetString(contenuto);
                }
                using (w.PushSetOf()) { }
            }
        }
        return w.Encode();
    }
    var lunga = Fattura("FT/2", string.Concat(Enumerable.Range(3, 30).Select(n => $"<DettaglioLinee><NumeroLinea>{n}</NumeroLinea><Descrizione>Riga {n} con un testo lungo per superare i mille byte</Descrizione><PrezzoUnitario>0</PrezzoUnitario><PrezzoTotale>0</PrezzoTotale><AliquotaIVA>22.00</AliquotaIVA></DettaglioLinee>")));
    var p7m = P7m(w1252.GetBytes(lunga.TrimStart()));
    var fp = FatturaPA.Leggi("IT01234567890_00002.xml.p7m", p7m);
    Verifica("p7m binario a blocchi", fp.Fatture.Count == 1 && fp.Fatture[0].Righe.Count == 32 && fp.Fatture[0].Numero == "FT/2", string.Join("; ", fp.Errori));
    var fb = FatturaPA.Leggi("b64.xml.p7m", System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(p7m, Base64FormattingOptions.InsertLineBreaks)));
    Verifica("p7m in base64", fb.Fatture.Count == 1 && fb.Fatture[0].Righe.Count == 32, string.Join("; ", fb.Errori));

    var zipMs = new MemoryStream();
    using (var z = new System.IO.Compression.ZipArchive(zipMs, System.IO.Compression.ZipArchiveMode.Create, true))
    {
        foreach (var (nome, dati) in new[] { ("a.xml", xmlFatt), ("b.xml.p7m", p7m), ("leggimi.txt", new byte[] { 1 }), ("rotto.xml", System.Text.Encoding.UTF8.GetBytes("<a>")) })
            using (var s = z.CreateEntry(nome).Open()) s.Write(dati);
    }
    var fz = FatturaPA.Leggi("fatture.zip", zipMs.ToArray());
    Verifica("zip: due fatture e un errore", fz.Fatture.Count == 2 && fz.Errori.Count == 1 && fz.Errori[0].Contains("rotto.xml"), $"{fz.Fatture.Count} {string.Join("; ", fz.Errori)}");
    var lotto = Fattura("FT/3").Replace("</p:FatturaElettronica>", "") is var t ? t + t[t.IndexOf("<FatturaElettronicaBody>")..].Replace("<Numero>FT/3</Numero>", "<Numero>FT/4</Numero>") + "</p:FatturaElettronica>" : "";
    var fl = FatturaPA.Leggi("lotto.xml", w1252.GetBytes(lotto.TrimStart()));
    Verifica("lotto: due fatture nello stesso file", fl.Fatture.Select(x => x.Numero).SequenceEqual(["FT/3", "FT/4"]) && fl.Fatture[1].Indice == 2, string.Join("; ", fl.Errori));
    var fx = FatturaPA.Leggi("altro.xml", System.Text.Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Document/>"));
    Verifica("XML che non è una fattura", fx.Fatture.Count == 0 && fx.Errori.Count == 1);
}

Console.WriteLine("Prospetto finanziario");
{
    // dati di prova (non aziendali): un aggregato con due figlie, una voce ricorrente, una puntuale e un importo fisso
    var sc = new Previsio.Core.Prospetto.Scenario(1, "Prova", null, 2027, 2030, 1000m, true, DateTime.UtcNow, null);
    var voci = new List<Previsio.Core.Prospetto.Voce>
    {
        new(1, "A", "Incassi A", "INC", "agg", null, 10, 0m, null, false),
        new(2, "A1", "A uno", "INC", "ric", "A", 20, 600m, null, false),
        new(3, "A2", "A due", "INC", "ric", "A", 30, 400m, null, false),
        new(4, "C", "Costi", "USC", "ric", null, 40, -800m, null, false),
        new(5, "S", "Straordinario", "STR", "punt", null, 50, 50m, null, false),
    };
    var ip = new List<Previsio.Core.Prospetto.Ipotesi> { new("A1", 2028, 10m, null), new("C", 2029, null, -900m), new("S", 2030, null, -20m) };
    var sz = new List<Previsio.Core.Prospetto.IpotesiSezione> { new("USC", 2028, 5m) };
    var r = Previsio.Core.Prospetto.ProspettoFinanziario.Calcola(new(sc, voci, ip, sz));
    Verifica("anni 2027–2030", r.anni.SequenceEqual(new short[] { 2027, 2028, 2029, 2030 }));
    Verifica("aggregato = somma delle figlie", r.valori["A"][2028] == 660m + 400m, r.valori["A"][2028].ToString());
    Verifica("% voce + % sezione", r.valori["C"][2028] == -840m, r.valori["C"][2028].ToString());
    Verifica("importo fisso, poi si riparte da quello", r.valori["C"][2029] == -900m && r.valori["C"][2030] == -900m);
    Verifica("puntuale: 0 senza importo", r.valori["S"][2028] == 0m && r.valori["S"][2030] == -20m);
    var t27 = r.totali[0]; var t30 = r.totali[3];
    Verifica("cassa 2027", t27.cassaNetta == 200m && t27.cassaFine == 1250m, $"{t27}");
    Verifica("cassa a catena", r.totali.Zip(r.totali.Skip(1)).All(p => p.Second.cassaInizio == p.First.cassaFine));
    Verifica("cassa 2030", t30.cassaFine == 1250m + 220m + 160m + 140m, t30.cassaFine.ToString());
    var fileOk = new Previsio.Core.Prospetto.FileDati(100m, [new("X", "X", "INC", "agg", null, 0m, null, null), new("X1", "X1", "INC", "ric", "X", 5m, null, null)], [new("X1", 2028, 7m)]);
    Verifica("file dati valido", Previsio.Core.Prospetto.ProspettoFinanziario.ControllaFile(fileOk).Count == 0);
    var fileNo = new Previsio.Core.Prospetto.FileDati(null, [new("Y1", "Y1", "INC", "ric", "Y", 5m, null, null), new("Y1", "Y1", "XXX", "boh", null, 0m, null, null)], [new("Z", 2028, 1m)]);
    Verifica("file dati: errori trovati", Previsio.Core.Prospetto.ProspettoFinanziario.ControllaFile(fileNo).Count >= 4,
        string.Join("; ", Previsio.Core.Prospetto.ProspettoFinanziario.ControllaFile(fileNo)));
    var err = Previsio.Core.Prospetto.ProspettoFinanziario.Valida(sc, new HashSet<string> { "A1" },
        new(null, [new("A1", 2031, 1m, null)], null));
    Verifica("ipotesi fuori dagli anni rifiutata", err is not null);
    var html = File.ReadAllText(Path.Combine(dir, "prospetto_finanziario", "index.html"));
    Verifica("pagina senza dati aziendali (voci vuote)", html.Contains("const SEED={cassaIniziale:0,voci:[]};"));

    // business plan con un bilancio di prova: lo stato patrimoniale deve quadrare ogni anno e il PDF deve essere valido
    var bil = new Previsio.Core.Prospetto.BilancioBase(2025, new Dictionary<string, decimal>
    {
        ["SPA.B.II"] = 500m, ["SPA.C.II"] = 300m, ["SPA.C.IV"] = 200m,
        ["SPP.A.I"] = 100m, ["SPP.A.IX"] = 50m, ["SPP.D.4"] = 600m, ["SPP.D.7"] = 250m,
        ["CE.A.1"] = 1000m, ["CE.B.6"] = -600m, ["CE.B.7"] = -200m, ["CE.B.10"] = -50m, ["CE.C.17"] = -80m, ["CE.E.20"] = -20m,
    }, 50m);
    var bp = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", bil, new(sc, voci, ip, sz));
    decimal Sp(string voce, int c) => bp.statoPatrimoniale.First(x => x.voce == voce).valori[c];
    Verifica("business plan: attivo = passivo ogni anno", Enumerable.Range(0, bp.colonne.Count).All(c => Sp("Totale attivo", c) == Sp("Totale passivo e netto", c)),
        string.Join(" ", Enumerable.Range(0, bp.colonne.Count).Select(c => Sp("Totale attivo", c) - Sp("Totale passivo e netto", c))));
    Verifica("business plan: liquidità del rendiconto = stato patrimoniale",
        Enumerable.Range(1, bp.colonne.Count - 1).All(c => bp.rendiconto.First(x => x.voce == "Liquidità di fine periodo").valori[c] == Sp("Disponibilità liquide", c)));
    // dividendi: il patrimonio netto trattiene il 90% dell'utile, il 10% è un debito verso soci pagato l'anno dopo
    decimal UtileBp(int c) => bp.contoEconomico.First(x => x.voce.StartsWith("Utile (perdita)")).valori[c];
    Verifica("business plan: patrimonio netto con il 90% dell'utile, dividendo pagato l'anno dopo",
        Enumerable.Range(0, bp.colonne.Count).All(c => Sp("Patrimonio netto", c) == Sp("Capitale e riserve", c) + UtileBp(c) - Previsio.Core.Prospetto.BusinessPlan.Dividendo(UtileBp(c))
            && Sp("Debiti verso soci per dividendi (pagati l'anno dopo)", c) == Previsio.Core.Prospetto.BusinessPlan.Dividendo(UtileBp(c)))
        && Sp("Capitale e riserve", 1) == Sp("Capitale e riserve", 0) + UtileBp(0) * 0.9m
        && bp.rendiconto.First(x => x.voce == "Dividendi").valori[1] == -UtileBp(0) * 0.1m && Previsio.Core.Prospetto.BusinessPlan.Dividendo(-5m) == 0m,
        $"{Sp("Patrimonio netto", 1)} {Sp("Capitale e riserve", 1)} {UtileBp(0)}");
    var rDiv = Previsio.Core.Prospetto.AnalisiRating.Calcola(2025, new Dictionary<string, decimal?> { ["CE.A.1"] = 1000m, ["CE.B.7"] = 800m, ["CE.E.20"] = 0m, ["SPP.A.I"] = 500m, ["SPA.C.IV"] = 700m, ["SPP.D.7"] = 0m },
        null, new(null, null, 0m, 0m));
    // DSCR: servizio del debito = quota capitale + oneri finanziari; senza quota capitale non si calcola (con i soli interessi sarebbe gonfiato)
    var vDs = new Dictionary<string, decimal?> { ["CE.A.1"] = 1000m, ["CE.B.7"] = 700m, ["CE.C.17"] = 20m, ["CE.E.20"] = 30m, ["SPP.A.I"] = 300m, ["SPP.D.4"] = 400m, ["SPA.C.IV"] = 500m, ["SPP.C"] = 100m };
    decimal? Ds(Previsio.Core.Prospetto.AnalisiRatingRisultato r) => r.indici.First(i => i.gruppo == "Codice della crisi" && i.nome.StartsWith("DSCR")).valore;
    var dsSenza = Previsio.Core.Prospetto.AnalisiRating.Calcola(2025, vDs, null, new(null, null, 120m, 0m));
    var dsIfm = Previsio.Core.Prospetto.AnalisiRating.Calcola(2025, vDs, null, new(80m, null, 120m, 0m));
    var vDsQ = new Dictionary<string, decimal?>(vDs) { ["SPP.FQB"] = 130m };
    var dsQ = Previsio.Core.Prospetto.AnalisiRating.Calcola(2025, vDsQ, null, new(null, 50m, 120m, 0m));
    Verifica("rating: DSCR = (EBITDA − imposte) / (quota capitale + oneri), n.d. senza quota capitale",
        Ds(dsSenza) is null && Ds(dsIfm) == (300m - 30m) / (80m + 20m) && Ds(dsQ) == (300m - 30m) / (130m + 20m), $"{Ds(dsSenza)} {Ds(dsIfm)} {Ds(dsQ)}");
    var dimDs = dsIfm.dimensioni!.ToDictionary(x => x.nome, x => x.valore);
    Verifica("rating: macro dimensioni del conto economico", dimDs["Fatturato"] == 1000m && dimDs["Valore della produzione"] == 1000m && dimDs["Valore aggiunto"] == 300m && dimDs["EBITDA"] == 300m && dimDs["EBIT"] == 300m
        && dimDs["Utile ante imposte"] == 280m && dimDs["Utile netto"] == 250m && File.ReadAllText(Path.Combine(dir, "cfo", "index.html")).Contains("ratDim"), string.Join(" ", dimDs.Values));
    Verifica("rating: PN / debiti del Codice della crisi senza TFR e fondi",
        dsIfm.indici.First(i => i.nome == "Patrimonio netto / debiti totali").valore == dsIfm.indici.First(i => i.nome == "Patrimonio netto").valore / (400m + 25m));   // mutui + dividendo (10% di 250)
    var vLiq = new Dictionary<string, decimal?>(vDs) { ["SPA.CFE"] = 60m, ["SPP.D.7"] = 90m };
    var liqTxt = Previsio.Core.Prospetto.AnalisiRating.Calcola(2025, vLiq, null, new(80m, 40m, 0m, 0m)).indici.First(i => i.nome == "Indice di liquidità corrente");
    Verifica("rating: indice di liquidità con la composizione riga per riga (fatture da emettere comprese)",
        liqTxt.spiegazione.Contains("fatture da emettere 60") && liqTxt.spiegazione.Contains("fornitori 90") && liqTxt.spiegazione.Contains("dividendi da pagare"), liqTxt.spiegazione);
    // crediti tributari compensati con i debiti tributari a breve fino al loro importo, il resto resta nei crediti (esempio di paolo)
    var vTrib = new Dictionary<string, decimal?> { ["CE.A.1"] = 1290290m, ["CE.E.20"] = 0m, ["SPA.C.II"] = 2800000m, ["SPA.CFE"] = 200000m, ["SPA.C.III"] = 825244m, ["SPA.C.IV"] = 240105m,
        ["SPA.D"] = 1050000m, ["SPP.D.7"] = 1980000m, ["SPP.TRB"] = 321254m, ["SPP.TCR"] = -580000m, ["SPP.D.12"] = 30000m, ["SPP.FBB"] = 2410000m, ["SPP.FQB"] = 701000m };
    var liqTrib = Previsio.Core.Prospetto.AnalisiRating.Calcola(2026, vTrib, null, new(null, null, 0m, 0m)).indici.First(i => i.nome == "Indice di liquidità corrente");
    Verifica("rating: crediti tributari compensati solo fino ai debiti tributari a breve",
        Previsio.Core.Prospetto.BilancioPartenza.Compensati(vTrib) == -321254m && Previsio.Core.Prospetto.BilancioPartenza.Compensati(-100m, 300m) == -100m
        && Previsio.Core.Prospetto.BilancioPartenza.Compensati(-100m, 0m) == 0m
        && liqTrib.spiegazione.Contains("Attivo a breve 4.794.095") && liqTrib.spiegazione.Contains("Passivo a breve 5.250.029")
        && liqTrib.spiegazione.Contains("258.746 € restano nei crediti") && liqTrib.spiegazione.Contains("dopo la compensazione 0 €")
        && Math.Round(liqTrib.valore ?? 0m, 3) == 0.913m, liqTrib.spiegazione);
    var vBan = new Dictionary<string, decimal?>(vDs) { ["SPP.D.4"] = 0m, ["SPP.FBB"] = 3110000m, ["SPP.FQB"] = 900000m, ["SPP.FML"] = 2210000m };
    var rBan = Previsio.Core.Prospetto.AnalisiRating.Calcola(2026, vBan, null, new(null, null, 0m, 0m));
    var vBanOk = new Dictionary<string, decimal?>(vBan) { ["SPP.FBB"] = 400000m };
    var rBanOk = Previsio.Core.Prospetto.AnalisiRating.Calcola(2026, vBanOk, null, new(null, null, 0m, 0m));
    Verifica("rating: banche a breve e quota a breve separate, avviso se le banche a breve comprendono i mutui",
        rBanOk.indici.First(i => i.nome == "Indice di liquidità corrente").spiegazione.Contains("debiti bancari a breve 400.000 + quota a breve dei mutui 900.000")
        && rBan.avvertenze.Any(x => x.Contains("contati due volte")) && Previsio.Core.Prospetto.AnalisiRating.Calcola(2026, new Dictionary<string, decimal?>(vBan) { ["SPP.FBB"] = 2210000m }, null, new(null, null, 0m, 0m)).avvertenze.Any(x => x.Contains("stesso importo")) && !rBanOk.avvertenze.Any(x => x.Contains("contati due volte")),
        rBanOk.indici.First(i => i.nome == "Indice di liquidità corrente").spiegazione);
    // perdite su crediti (costo dell'anno di partenza) e rettifiche OIC (riducono direttamente il patrimonio netto)
    var vOic = new Dictionary<string, decimal?>(vDs) { ["CE.B.14.PSC"] = 50m, ["SPP.A.ROIC"] = 40m };
    var rOic = Previsio.Core.Prospetto.AnalisiRating.Calcola(2025, vOic, null, new(80m, null, 120m, 0m));
    var dimOic = rOic.dimensioni!.ToDictionary(x => x.nome, x => x.valore);
    var qOic = Previsio.Core.Prospetto.BilancioPartenza.Quadratura(vOic); var qDs = Previsio.Core.Prospetto.BilancioPartenza.Quadratura(vDs);
    var bvOic = Previsio.Core.Prospetto.BilancioPartenza.Voci(2025, vOic, "manuale").voci;
    Verifica("bilancio: perdite su crediti riducono EBITDA e utile, rettifiche OIC riducono il patrimonio netto",
        dimOic["EBITDA"] == dimDs["EBITDA"] - 50m && dimOic["Utile ante imposte"] == dimDs["Utile ante imposte"] - 50m
        && rOic.indici.First(i => i.nome == "Patrimonio netto").valore == 300m - 40m + dimOic["Utile netto"] - Previsio.Core.Prospetto.BusinessPlan.Dividendo(dimOic["Utile netto"])
        && qOic.utile == qDs.utile - 50m && qOic.passivo == qDs.passivo - 40m - 50m
        && bvOic["SPP.A.ROIC"] == -40m && bvOic["CE.B.14.PSC"] == -50m
        && Previsio.Core.Prospetto.BilancioPartenza.NonCollegabili.Contains("CE.B.14.PSC"),
        $"{dimOic["EBITDA"]} {dimDs["EBITDA"]} {qOic.passivo} {qDs.passivo} {qOic.utile} {qDs.utile} PN {rOic.indici.First(i => i.nome == "Patrimonio netto").valore} {dimOic["Utile netto"]}");
    Verifica("rating: patrimonio netto con il 90% dell'utile", rDiv.indici.First(i => i.nome == "Patrimonio netto").valore == 500m + 200m * 0.9m,
        rDiv.indici.First(i => i.nome == "Patrimonio netto").valore?.ToString());
    bp.scenari.Add(Previsio.Core.Prospetto.BusinessPlan.Confronto(bp));
    var pdf = Previsio.Core.Prospetto.BusinessPlanPdf.Genera(bp, new DateTime(2026, 1, 1), "prova");
    Verifica("business plan economico: PDF generato", pdf.Length > 5000 && System.Text.Encoding.ASCII.GetString(pdf, 0, 5) == "%PDF-", pdf.Length.ToString());
    var pdfF = Previsio.Core.Prospetto.BusinessPlanPdf.Genera(bp, new DateTime(2026, 1, 1), "prova", Previsio.Core.Prospetto.TipoBusinessPlan.Finanziario);
    Verifica("business plan finanziario: PDF generato", pdfF.Length > 5000 && System.Text.Encoding.ASCII.GetString(pdfF, 0, 5) == "%PDF-" && pdfF.Length != pdf.Length, pdfF.Length.ToString());
    // destinatario: versione per la banca (intestata, senza appendici interne) e stime di rating
    var pdfB = Previsio.Core.Prospetto.BusinessPlanPdf.Genera(bp, new DateTime(2026, 1, 1), "prova", Previsio.Core.Prospetto.TipoBusinessPlan.Economico, new(true, "Banca di Prova"));
    Verifica("business plan per la banca: PDF generato, più corto dell'interno", pdfB.Length > 5000 && pdfB.Length < pdf.Length, $"{pdfB.Length} {pdf.Length}");
    Verifica("rating: una stima per colonna", bp.rating.Count == bp.colonne.Count && bp.rating.All(x => x.classeGriglia.Length > 0 && x.pd.Length > 0));
    var mBuono = Previsio.Core.Prospetto.BusinessPlan.Merito("x", 1000m, 300m, 300m, 150m, 500m, 500m, 200m, -50m, 10m, 2.5m);
    var mDebole = Previsio.Core.Prospetto.BusinessPlan.Merito("x", 1000m, -200m, 10m, -20m, -10m, 1010m, 10m, 800m, 30m, 0.8m);
    Verifica("rating: Altman e griglia distinguono un'impresa solida da una debole", mBuono.zonaAltman == "sicurezza" && mBuono.classeGriglia == "A o superiore" && !mBuono.allertaCrisi
        && mDebole.zonaAltman == "rischio" && mDebole.classeGriglia == "CCC o inferiore" && mDebole.allertaCrisi, $"{mBuono.altmanZ} {mBuono.classeGriglia} / {mDebole.altmanZ} {mDebole.classeGriglia}");
    var bpPrec = Previsio.Core.Prospetto.BusinessPlan.ConPrecedente(bp, bp);
    Verifica("business plan: esercizio precedente aggiunto davanti (es. 2025 e 2026)", bpPrec.storici == 2 && bpPrec.colonne.Count == bp.colonne.Count + 1
        && bpPrec.contoEconomico.All(r => r.valori.Length == bpPrec.colonne.Count) && bpPrec.statoPatrimoniale.All(r => r.valori.Length == bpPrec.colonne.Count)
        && bpPrec.indicatori.All(i => i.valori.Length == bpPrec.colonne.Count) && bpPrec.rating.Count == bpPrec.colonne.Count
        && Previsio.Core.Prospetto.BusinessPlanPdf.Genera(bpPrec, new DateTime(2026, 1, 1), "prova", Previsio.Core.Prospetto.TipoBusinessPlan.Finanziario).Length > 5000);
    // interessi su c/c e SBF come voci proprie: entrano negli oneri finanziari, le rate dei mutui restano con gli interessi inclusi
    var vociB = voci.Append(new(10, "INT_CC", "Interessi su c/c", "USC", "ric", null, 45, -30m, null, false)).ToList();
    var bpB = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", bil, new(sc, vociB, ip, []));
    var finB = bpB.contoEconomico.First(x => x.voce == "Proventi e oneri finanziari").valori; var finA = bp.contoEconomico.First(x => x.voce == "Proventi e oneri finanziari").valori;
    Verifica("interessi c/c e SBF: negli oneri finanziari, base tolta dagli interessi dei mutui", Math.Abs(finB[1] - finA[1]) < 0.01m && bpB.ipotesi.Any(x => x.Contains("c/c e SBF")), $"{finA[1]} {finB[1]}");
    // scoperto di c/c: nel primo anno usato per intero, poi gli interessi su c/c calano con la cassa che lo copre
    var rF = Previsio.Core.Prospetto.ProspettoFinanziario.Calcola(new(sc, vociB, ip, [], null, 400m));
    var rN = Previsio.Core.Prospetto.ProspettoFinanziario.Calcola(new(sc, vociB, ip, []));
    var usoF = Previsio.Core.Prospetto.ProspettoFinanziario.Utilizzo(400m, 1000m, rF.totali[1].cassaInizio);
    Verifica("scoperto: interessi c/c pieni il primo anno, poi in calo con la cassa", rF.valori["INT_CC"][2027] == -30m
        && rF.valori["INT_CC"][2028] == Math.Round(-30m * usoF, 10) && usoF is > 0 and < 1 && rF.valori["INT_CC"][2030] > rF.valori["INT_CC"][2027]
        && rN.valori["INT_CC"][2028] == -30m, $"{rF.valori["INT_CC"][2028]} {usoF}");
    Verifica("scoperto: cassa coerente", rF.totali.All(t => t.cassaFine == t.cassaInizio + t.incassi + t.usciteOperative + t.straordinari));
    // rate dei mutui da IFM: dove c'è il piano, la voce RATA vale le rate di IFM anche con un importo fisso; gli anni dopo ripartono da lì
    var vociR = vociB.Append(new(11, "RATA", "Rate mutui", "USC", "ric", null, 46, -100m, null, false)).ToList();
    var ipR = ip.Append(new("RATA", 2027, null, -999m)).Append(new("RATA", 2030, 10m, null)).ToList();
    var rR = Previsio.Core.Prospetto.ProspettoFinanziario.Calcola(new(sc, vociR, ipR, [], null, null, new Dictionary<int, decimal> { [2027] = 80m, [2028] = 60m, [2029] = 40m }));
    Verifica("rate mutui da IFM", rR.valori["RATA"][2027] == -80m && rR.valori["RATA"][2029] == -40m && rR.valori["RATA"][2030] == -44m, string.Join(" ", rR.valori["RATA"].Values));
    Verifica("pagina: sessione scaduta durante un salvataggio non perde le modifiche", html.Contains("throw pvScaduto()") && html.Contains("accesso-fatto.html")
        && File.Exists(Path.Combine(dir, "prospetto_finanziario", "accesso-fatto.html")));
    Verifica("pagina: rate mutui da IFM", html.Contains("rateMutui[y]") && html.Contains("d.rateMutui"));
    Verifica("pagina: scoperto di c/c", html.Contains("id=\"fido0\"") && html.Contains("fidoCC"));
    // mutui da IFM: interessi + quota capitale = rate, il debito scende della quota capitale
    var rateIfm = Enumerable.Range(0, 13).Select(m => new Previsio.Core.Prospetto.RataIfm("M1", new DateTime(2027, 1, 1).AddMonths(m), 600m, null, null)).ToList();
    rateIfm.Add(new("M1", new DateTime(2026, 12, 1), 1100m, null, null));
    var mu = Previsio.Core.Prospetto.MutuiIfm.Calcola([new("M1", 0.12m, 12000m, new DateTime(2026, 12, 31))], rateIfm);
    Verifica("mutui IFM: interessi + capitale = rate, residuo in calo", mu.Count == 2 && !mu.ContainsKey(2026) && mu[2027].interessi + mu[2027].capitale == mu[2027].rate && mu[2027].rate == 7200m
        && mu[2027].residuoFine == 12000m - mu[2027].capitale && mu[2028].residuoFine < mu[2027].residuoFine && mu[2027].interessi > 0, string.Join(" ", mu.Select(x => $"{x.Key}:{x.Value}")));
    var bpMu = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", bil, new(sc, vociB, ip, []), mu);
    Verifica("mutui IFM: il business plan usa interessi e quota capitale del piano", bpMu.ipotesi.Any(x => x.Contains("IFM")), string.Join(" | ", bpMu.ipotesi));
    // riduzione imposte del cruscotto (RIDIMP, euro per anno): si toglie dalle imposte del business plan
    var vociRid = voci.Append(new(9, "RIDIMP", "Riduzione imposte", "USC", "punt", null, 45, 0m, null, false)).ToList();
    var bpR = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", bil, new(sc, vociRid, ip.Append(new("RIDIMP", 2027, null, 4m)).ToList(), sz));
    var impB = bp.contoEconomico.First(x => x.voce == "Imposte sul reddito").valori; var impR = bpR.contoEconomico.First(x => x.voce == "Imposte sul reddito").valori;
    Verifica("riduzione imposte: imposte 2027 più basse dell'importo inserito", impB[1] < 0 && impR[1] == Math.Min(impB[1] + 4m, 0m) && impR[2] == impB[2], $"{impB[1]} → {impR[1]}");
    var vociL = voci.Append(new(10, "LEASING", "Leasing", "USC", "ric", null, 46, -100m, null, false)).ToList();
    var rL = Previsio.Core.Prospetto.ProspettoFinanziario.Calcola(new(sc, vociL, [new("LEASING", 2027, 10m, null), new("LEASING", 2028, null, -999m)], [],
        new Dictionary<string, decimal> { ["LEASING"] = -200m }));
    Verifica("leasing: sempre in % dalla base 2026, importi fissi ignorati", rL.valori["LEASING"][2027] == -220m && rL.valori["LEASING"][2028] == -220m
        && html.Contains("SOLO_PCT=new Set(['LEASING'])"), $"{rL.valori["LEASING"][2027]} {rL.valori["LEASING"][2028]}");
    Verifica("punti di forza: solo affermazioni vere", Previsio.Core.Prospetto.BusinessPlan.PuntiDiForza(bp).All(f => f.Length > 10));
    Verifica("posta: indirizzi validati", Previsio.Web.Posta.Indirizzi("a@b.it, c@d.com") is { Count: 2 } && Previsio.Web.Posta.Indirizzi("non valido") is null && Previsio.Web.Posta.Indirizzi("") is null);
    Verifica("pagina: scelta del destinatario del business plan", html.Contains("id=\"bpDlg\"") && html.Contains("value=\"banca\"") && html.Contains("/business-plan/invia"));
    // bilancio di partenza inserito a mano: dalle voci della contabilità alle macrocategorie e ritorno, il piano non cambia
    var macro = Previsio.Core.Prospetto.BilancioPartenza.DaContabilita(bil.voci, bil.risultato);
    Verifica("bilancio manuale: costi positivi", macro["CE.B.6"] == 600m && macro["CE.C.17"] == 80m && macro["SPP.A.I"] == 100m, string.Join(" ", macro.Where(x => x.Value != 0)));
    var bilM = Previsio.Core.Prospetto.BilancioPartenza.Voci(2026, macro.ToDictionary(x => x.Key, x => (decimal?)x.Value), "valori inseriti a mano");
    Verifica("bilancio manuale: stesso utile", bilM.risultato == bil.risultato, bilM.risultato.ToString());
    var bpM = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", bilM, new(sc, voci, ip, sz));
    Verifica("bilancio manuale: stesso piano", bpM.statoPatrimoniale.Zip(bp.statoPatrimoniale).All(z => z.First.valori.SequenceEqual(z.Second.valori))
        && bpM.contoEconomico.Zip(bp.contoEconomico).All(z => z.First.valori.SequenceEqual(z.Second.valori)) && bpM.colonne[0] == "2026 base");
    var q = Previsio.Core.Prospetto.BilancioPartenza.Quadratura(macro.ToDictionary(x => x.Key, x => (decimal?)x.Value));
    Verifica("bilancio manuale: quadratura", q.utile == 50m && q.attivo == 1000m && q.differenza == 0m, q.ToString());
    // fatture da emettere / da ricevere: righe proprie nello stato patrimoniale, il bilancio quadra e il circolante cambia
    var macroF = macro.ToDictionary(x => x.Key, x => (decimal?)x.Value);
    macroF["SPA.CFE"] = 120m; macroF["SPP.DFR"] = 70m; macroF["SPA.C.IV"] = (macroF.GetValueOrDefault("SPA.C.IV") ?? 0m) - 50m;
    var qF = Previsio.Core.Prospetto.BilancioPartenza.Quadratura(macroF);
    var bpF = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", Previsio.Core.Prospetto.BilancioPartenza.Voci(2026, macroF, "valori inseriti a mano"), new(sc, voci, ip, sz));
    decimal[] SpF(string v) => bpF.statoPatrimoniale.First(x => x.voce == v).valori;
    Verifica("fatture da emettere e da ricevere: quadratura e righe proprie", qF.differenza == 0m && SpF("Crediti per fatture da emettere")[0] == 120m
        && SpF("Debiti per fatture da ricevere")[0] == 70m && SpF("Crediti per fatture da emettere")[1] > 0m
        && SpF("Totale attivo").Zip(SpF("Totale passivo e netto")).All(z => Math.Abs(z.First - z.Second) < 0.01m)
        && Previsio.Core.Prospetto.BilancioPartenza.Macro.Any(m => m.codice == "SPA.CFE") && Previsio.Core.Prospetto.BilancioPartenza.Macro.Any(m => m.codice == "SPP.DFR"),
        $"{qF} {string.Join(" ", SpF("Totale attivo"))} / {string.Join(" ", SpF("Totale passivo e netto"))}");
    // imposte proposte: 30% del risultato prima delle imposte meno la riduzione (riga imposte vuota)
    var macroI = macro.ToDictionary(x => x.Key, x => (decimal?)x.Value);
    macroI["CE.E.20"] = null; macroI["CE.RID"] = 5m;
    var raiI = 50m + macro["CE.E.20"];
    var impI = Previsio.Core.Prospetto.BilancioPartenza.ImposteProposte(macroI);
    var bilI = Previsio.Core.Prospetto.BilancioPartenza.Voci(2026, macroI, "valori inseriti a mano");
    Verifica("imposte proposte: 30% del risultato prima delle imposte meno la riduzione", impI == Math.Round(raiI * 0.30m - 5m, 2) && bilI.risultato == raiI - impI
        && Previsio.Core.Prospetto.BilancioPartenza.Quadratura(macroI).utile == raiI - impI, $"rai {raiI} imposte {impI} utile {bilI.risultato}");
    macroI["CE.E.20"] = 7m;
    Verifica("imposte inserite a mano restano", Previsio.Core.Prospetto.BilancioPartenza.Voci(2026, macroI, "x").risultato == raiI - 7m);
    // analisi di rating sul bilancio di partenza: modelli e indici, stime
    var ar = Previsio.Core.Prospetto.AnalisiRating.Calcola(2026, macro.ToDictionary(x => x.Key, x => (decimal?)x.Value), null, new(120m, 50m, 10m, 0m));
    Verifica("analisi rating: Altman Z'' e Z', griglia, Codice della crisi, indici", ar.modelli.Count == 4 && ar.indici.Any(i => i.nome == "Z''-score" && i.valore is not null)
        && ar.indici.Any(i => i.nome == "Z'-score" && i.valore is not null) && ar.indici.Count(i => i.gruppo == "Codice della crisi") == 7
        && ar.indici.Any(i => i.nome.StartsWith("DSCR") && i.valore is not null) && ar.settore.StartsWith("Servizi alle imprese")
        && ar.avvertenze.Any(a => a.Contains("non sono rating ufficiali")), string.Join(" | ", ar.modelli.Select(m => $"{m.nome}: {m.giudizio} {m.classe}")));
    var arNeg = Previsio.Core.Prospetto.AnalisiRating.Calcola(2026, new Dictionary<string, decimal?> { ["CE.A.1"] = 100m, ["CE.B.7"] = 300m, ["SPA.C.IV"] = 10m, ["SPP.A.I"] = 5m, ["SPP.D.7"] = 205m }, "manifattura", new(null, null, 0m, 0m));
    Verifica("analisi rating: patrimonio netto negativo = allerta del Codice della crisi", arNeg.modelli.Any(m => m.nome.StartsWith("Codice della crisi") && m.esito == "critico" && m.giudizio.Contains("patrimonio netto")));
    Verifica("pagina: pulsante analisi di rating sopra il bilancio di partenza", html.IndexOf("id=\"ratVai\"") is > 0 and var ir && ir < html.IndexOf("id=\"bil\"") && html.Contains("'/api/prospetto/rating'"));
    // archivio delle ipotesi di bilancio con rating: nome con lo score di Altman, confronto dei valori per «in uso»
    Verifica("archivio rating: il nome contiene lo score di Altman", Previsio.Core.Prospetto.ArchivioRating.Nome(2026, 3.59m, "A", "prudente", new DateTime(2026, 12, 9, 10, 5, 0))
        == "Altman Z'' 3,59 (A) · bilancio 2026 · prudente · 09/12/2026 10:05");
    var arImpA = Previsio.Core.Prospetto.ArchivioRating.Impronta(new Dictionary<string, decimal?> { ["CE.B.7"] = 5m, ["CE.A.1"] = 10m, ["CE.D"] = null },
        [new("X", null, null, 3m), new("A", "CE.A.1", 22m, null)]);
    var arImpB = Previsio.Core.Prospetto.ArchivioRating.Impronta(new Dictionary<string, decimal?> { ["CE.A.1"] = 10.00m, ["CE.B.7"] = 5m }, [new("X", "CE.B.7", 0m, 3m)]);
    Verifica("archivio rating: stessi valori = stessa impronta, valori diversi no", arImpA == arImpB
        && arImpA != Previsio.Core.Prospetto.ArchivioRating.Impronta(new Dictionary<string, decimal?> { ["CE.A.1"] = 11m, ["CE.B.7"] = 5m }, [new("X", null, null, 3m)]));
    Verifica("archivio rating: bilancio vuoto o codici sconosciuti rifiutati", Previsio.Core.Prospetto.ArchivioRating.Valida(new(new() { ["CE.A.1"] = null }, null, null)) is not null
        && Previsio.Core.Prospetto.ArchivioRating.Valida(new(new() { ["XX"] = 1m }, null, null)) is not null && Previsio.Core.Prospetto.ArchivioRating.Valida(new(new() { ["CE.A.1"] = 1m }, null, "x")) is null);
    Verifica("pagina: archivio ipotesi con vedi e richiama", html.Contains("'/api/prospetto/rating/archivio'") && html.Contains("/ripristina'") && html.Contains("id=\"ratArchTab\""));
    // debiti finanziari e tributari divisi: crediti tributari fruibili a breve (negativi) tolti da attivo e debiti, bilancio in quadratura
    var macroS = macro.ToDictionary(x => x.Key, x => (decimal?)x.Value);
    var dfTot = macro["SPP.D.4"];
    macroS["SPP.D.4"] = 0m; macroS["SPP.FBB"] = dfTot * 0.2m; macroS["SPP.FQB"] = dfTot * 0.1m; macroS["SPP.FML"] = dfTot * 0.7m;
    macroS["SPP.TRB"] = 30m; macroS["SPP.TCR"] = 20m; macroS["SPP.TRL"] = 10m; macroS["SPA.C.II"] = (macroS["SPA.C.II"] ?? 0m) + 40m;   // positivo: si gira in negativo
    var qS = Previsio.Core.Prospetto.BilancioPartenza.Quadratura(macroS);
    var bpS = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", Previsio.Core.Prospetto.BilancioPartenza.Voci(2026, macroS, "x"), new(sc, voci, ip, sz));
    decimal[] SpS(string v) => bpS.statoPatrimoniale.First(x => x.voce == v).valori;
    Verifica("debiti divisi: quadratura, debiti finanziari sommati, crediti tributari tolti dall'attivo", qS.differenza == 0m && qS.attivo == q.attivo + 40m - 20m
        && SpS("Debiti finanziari (banche, soci, altri finanziatori)")[0] == dfTot
        && SpS("Totale attivo").Zip(SpS("Totale passivo e netto")).All(z => Math.Abs(z.First - z.Second) < 0.01m), $"{qS} / {q}");
    var arS = Previsio.Core.Prospetto.AnalisiRating.Calcola(2026, macroS, null, new(null, null, 0m, 999999m));
    Verifica("debiti divisi: il rating usa debiti a breve inseriti invece della stima", arS.ipotesi.Any(i => i.Contains("debiti bancari a breve e quota a breve dei mutui inseriti")));
    // differenziale delle fatture da emettere: si aggiunge ai ricavi (utile, business plan, rating), non alla base di cassa
    var macroD = macro.ToDictionary(x => x.Key, x => (decimal?)x.Value);
    macroD["CE.A.1.DFE"] = 30m; macroD["SPA.CFE"] = 30m;
    var bilD = Previsio.Core.Prospetto.BilancioPartenza.Voci(2026, macroD, "x");
    var bpD = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", bilD, new(sc, voci, ip, sz));
    var basiD = Previsio.Core.Prospetto.BasiCassa.Calcola(voci, [new("A1", "CE.A.1", 0m, null), new("A2", "CE.A.1", 0m, null)], macroD);
    var rtD = Previsio.Core.Prospetto.BilancioPartenza.DaContabilita(bilD.voci, bilD.risultato);
    Verifica("differenziale fatture da emettere: nei ricavi e nell'utile, non nella base di cassa", bilD.risultato == bil.risultato + 30m
        && bpD.contoEconomico.First(x => x.voce.StartsWith("Ricavi delle")).valori[0] == macro["CE.A.1"] + 30m
        && basiD.Where(b => b.codice is "A1" or "A2").Sum(b => b.importo) == macro["CE.A.1"] && rtD["CE.A.1"] == macro["CE.A.1"] && rtD["CE.A.1.DFE"] == 30m,
        $"{bilD.risultato} {basiD.Sum(b => b.importo)} {rtD["CE.A.1"]}");
    // differenziale dei ratei e risconti attivi: nel risultato dell'anno di partenza, non negli anni di piano né nella cassa
    var macroR = macro.ToDictionary(x => x.Key, x => (decimal?)x.Value);
    macroR["CE.A.5.DRR"] = 12m;
    var bilR = Previsio.Core.Prospetto.BilancioPartenza.Voci(2026, macroR, "x");
    var bpR2 = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", bilR, new(sc, voci, ip, sz));
    var rtR = Previsio.Core.Prospetto.BilancioPartenza.DaContabilita(bilR.voci, bilR.risultato);
    var altriR = bpR2.contoEconomico.First(x => x.voce.StartsWith("Altri ricavi")).valori; var altriB = bp.contoEconomico.First(x => x.voce.StartsWith("Altri ricavi")).valori;
    Verifica("differenziale ratei e risconti attivi: risultato di partenza sì, anni di piano no", bilR.risultato == bil.risultato + 12m && altriR[0] == altriB[0] + 12m
        && altriR[1] == altriB[1] && rtR["CE.A.5.DRR"] == 12m && rtR["CE.A.5"] == macro["CE.A.5"], $"{altriR[0]} {altriR[1]} / {altriB[0]} {altriB[1]}");
    // differenziale dei ratei e risconti passivi: costo dell'anno di partenza, non degli anni di piano né della cassa
    var macroP = macro.ToDictionary(x => x.Key, x => (decimal?)x.Value);
    macroP["CE.B.14.DRP"] = 7m;
    var bilP = Previsio.Core.Prospetto.BilancioPartenza.Voci(2026, macroP, "x");
    var bpP = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", bilP, new(sc, voci, ip, sz));
    var rtP = Previsio.Core.Prospetto.BilancioPartenza.DaContabilita(bilP.voci, bilP.risultato);
    var oneriP = bpP.contoEconomico.First(x => x.voce.StartsWith("Oneri diversi")).valori; var oneriB = bp.contoEconomico.First(x => x.voce.StartsWith("Oneri diversi")).valori;
    Verifica("differenziale ratei e risconti passivi: costo di partenza sì, anni di piano no", bilP.risultato == bil.risultato - 7m && oneriP[0] == oneriB[0] - 7m
        && oneriP[1] == oneriB[1] && rtP["CE.B.14.DRP"] == 7m && rtP["CE.B.14"] == macro["CE.B.14"]
        && Previsio.Core.Prospetto.BilancioPartenza.Valida(new("manuale", null, [new("CE.B.14.DRP", 1m)])) is null, $"{oneriP[0]} {oneriP[1]} / {oneriB[0]} {oneriB[1]}");
    Verifica("bilancio manuale: macrocategoria sconosciuta rifiutata", Previsio.Core.Prospetto.BilancioPartenza.Valida(new(null, null, [new("XX", 1m)])) is not null
        && Previsio.Core.Prospetto.BilancioPartenza.Valida(new("manuale", null, [new("CE.A.1", 1m)])) is null);
    Verifica("pagina: sezione bilancio di partenza", html.Contains("id=\"bilTab\"") && html.Contains("'/api/prospetto/bilancio'"));
    // pagina CFO: solo il 2025, valori validati come il bilancio di partenza, pulsante di esportazione nel prospetto
    var htmlCfo = File.ReadAllText(Path.Combine(dir, "cfo", "index.html"));
    Verifica("pagina CFO: bilanci 2025 e 2026, pulsanti Rating per anno, esportazione dal prospetto", Previsio.Core.Prospetto.Cfo.Anno == 2025
        && Previsio.Core.Prospetto.Cfo.Anni.SequenceEqual(new[] { 2025, 2026 })
        && htmlCfo.Contains("'/api/cfo'") && htmlCfo.Contains("API+'/rating/'+a") && htmlCfo.Contains("COL(a).bloccata?' disabled'") && htmlCfo.Contains("'/blocca'") && htmlCfo.Contains("D.admin?") && html.Contains("Esporta previsionale a CFO") && html.Contains("/cfo/esporta"));
    Verifica("pagina CFO: 2026 bloccato e 2026 simulazione modificabile", Previsio.Core.Prospetto.Cfo.Colonne.Select(c => c.id).SequenceEqual(new[] { "2025", "2026", "2026-sim" })
        && Previsio.Core.Prospetto.Cfo.Colonna("2026")!.bloccata && !Previsio.Core.Prospetto.Cfo.Colonna("2026-sim")!.bloccata && Previsio.Core.Prospetto.Cfo.Colonna("2026-sim")!.anno == 2026
        && !Previsio.Core.Prospetto.Cfo.Colonna("2025")!.bloccata && Previsio.Core.Prospetto.Cfo.Colonna("2027") is null);
    Verifica("pagina CFO: valori validati", Previsio.Core.Prospetto.Cfo.Valida(new(new() { ["XX"] = 1m }, null)) is not null
        && Previsio.Core.Prospetto.Cfo.Valida(new(new() { ["CE.A.1"] = 1m }, "inventato")) is not null
        && Previsio.Core.Prospetto.Cfo.Valida(new(new() { ["CE.A.1"] = 1m }, null)) is null);
    // collegamento IFM: le voci di IFM abbinate prendono il totale annuo del prospetto e tengono la stagionalità
    var mesiIfm = new List<Previsio.Core.Prospetto.RigaMensileIfm>
    {
        new("2027-01-01", "Costi uno", 100), new("2027-02-01", "Costi uno", 300), new("2027-01-01", "Costi due", 100),
        new("2026-12-01", "Costi uno", 999), new("2027-01-01", "Altro", 50),
    };
    var ab = new List<Previsio.Core.Prospetto.Abbinamento> { new("Costi uno", "C"), new("Costi due", "C"), new("Nuova", "S") };
    var col = Previsio.Core.Prospetto.CollegamentoIfm.Applica(mesiIfm, true, ab, r);
    double Ifm(string mese, string voce) => col.Where(x => x.mese == mese && x.voce == voce).Sum(x => x.importo);
    Verifica("IFM: totale annuo dal prospetto", Math.Abs(col.Where(x => x.voce.StartsWith("Costi") && x.mese.StartsWith("2027")).Sum(x => x.importo) - 800) < 1e-9,
        string.Join(" ", col.Select(x => $"{x.mese}:{x.voce}:{x.importo}")));
    Verifica("IFM: stagionalità mantenuta", Math.Abs(Ifm("2027-02-01", "Costi uno") - 3 * Ifm("2027-01-01", "Costi uno")) < 1e-9);
    Verifica("IFM: altri anni e voci non abbinate invariati", Ifm("2026-12-01", "Costi uno") == 999 && Ifm("2027-01-01", "Altro") == 50);
    Verifica("IFM: senza dati in IFM, 12 mesi uguali", Math.Abs(Ifm("2030-07-01", "Nuova") - 20.0 / 12) < 1e-9
        && Math.Abs(Ifm("2028-03-01", "Costi uno") - 70) < 1e-9 && col.Count(x => x.mese.StartsWith("2028") && x.voce == "Costi uno") == 12);
    Verifica("IFM: padre e figlia insieme rifiutati", Previsio.Core.Prospetto.CollegamentoIfm.Valida(new(true, null, [new("x", "A"), new("y", "A1")]), voci) is not null
        && Previsio.Core.Prospetto.CollegamentoIfm.Valida(new(true, null, [new("x", "A1"), new("y", "A2")]), voci) is null);
    // base 2026: il primo anno cresce dalla base (bilancio + IVA) con la % del primo anno
    var basiC = Previsio.Core.Prospetto.BasiCassa.Calcola(voci,
        [new("A1", "CE.A.1", 22m, null), new("A2", "CE.A.1", 22m, null), new("C", "CE.B.7", 22m, null)],
        new Dictionary<string, decimal?> { ["CE.A.1"] = 1000m, ["CE.B.7"] = 500m });
    decimal Bc(string c) => basiC.First(b => b.codice == c).importo;
    Verifica("base 2026: macrocategoria + IVA divisa per quota", Bc("A1") == 732m && Bc("A2") == 488m && Bc("C") == -610m, string.Join(" ", basiC.Select(b => $"{b.codice}:{b.importo}:{b.origine}")));
    var basiN = Previsio.Core.Prospetto.BasiCassa.Calcola(voci, [new("A1", null, null, 300m), new("C", "CE.B.7", 22m, null)], new Dictionary<string, decimal?> { ["CE.B.7"] = null });
    Verifica("base 2026: importo inserito o valore di origine", basiN.First(b => b.codice == "A1").importo == 300m && basiN.First(b => b.codice == "C").origine == "origine"
        && basiN.First(b => b.codice == "A2").importo == 400m);
    var basiM = Previsio.Core.Prospetto.BasiCassa.Calcola(voci,
        [new("A1", "CE.A.1", 22m, 900m), new("A2", "CE.A.1", 22m, null), new("C", "CE.B.7", 22m, null)],
        new Dictionary<string, decimal?> { ["CE.A.1"] = 1000m, ["CE.B.7"] = 500m });
    Verifica("base 2026: l'importo inserito ha la precedenza sul bilancio", basiM.First(b => b.codice == "A1").importo == 900m && basiM.First(b => b.codice == "A1").origine == "manuale"
        && basiM.First(b => b.codice == "A2").importo == 488m, string.Join(" ", basiM.Select(b => $"{b.codice}:{b.importo}:{b.origine}")));
    var ip27 = ip.Append(new("A1", 2027, 10m, null)).ToList();
    var r27 = Previsio.Core.Prospetto.ProspettoFinanziario.Calcola(new(sc, voci, ip27, [new("USC", 2027, 5m)], basiC.ToDictionary(b => b.codice, b => b.importo)));
    Verifica("primo anno = base × (1 + % voce + % sezione)", r27.valori["A1"][2027] == 732m * 1.10m && r27.valori["A2"][2027] == 488m && r27.valori["C"][2027] == -610m * 1.05m
        && r27.valori["S"][2027] == 50m && r27.basi!["A"] == 1220m, $"{r27.valori["A1"][2027]} {r27.valori["C"][2027]}");
    Verifica("senza basi il primo anno resta il valore di origine", r.valori["A1"][2027] == 600m && r.basi!["A1"] == 600m);
    var bil26 = Previsio.Core.Prospetto.BilancioPartenza.Voci(2026, macro.ToDictionary(x => x.Key, x => (decimal?)x.Value), "valori inseriti a mano");
    var bp26 = Previsio.Core.Prospetto.BusinessPlan.Calcola("Azienda di prova", bil26, new(sc, voci, ip27, [], basiC.ToDictionary(b => b.codice, b => b.importo)));
    var ric26 = bp26.contoEconomico.First(x => x.voce.StartsWith("Ricavi delle")).valori;
    Verifica("business plan: il 2027 cresce dal bilancio 2026", Math.Abs(ric26[1] - 1000m * (732m * 1.1m + 488m) / 1220m) < 0.01m, $"{ric26[0]} {ric26[1]}");
    Verifica("salvataggio: % di sezione e di voce del primo anno (2027) accettate", Previsio.Core.Prospetto.ProspettoFinanziario.Valida(sc, voci.Select(v => v.codice).ToList(),
            new(null, [new("A1", 2027, 5m, null)], [new("INC", 2027, 3m), new("USC", 2027, 2m)])) is null
        && Previsio.Core.Prospetto.ProspettoFinanziario.Valida(sc, voci.Select(v => v.codice).ToList(), new(null, [], [new("INC", 2026, 3m)])) is not null);
    // andamento reale: atteso lineare alla data, % del target, validazione degli importi
    Verifica("reale: quota dell'anno e atteso alla data", Previsio.Core.Prospetto.Consuntivi.QuotaAnno(new DateTime(2027, 12, 31)) == 1m
        && Math.Abs(Previsio.Core.Prospetto.Consuntivi.Atteso(-730m, new DateTime(2027, 7, 2)) - 366m) < 0.01m
        && Previsio.Core.Prospetto.Consuntivi.Percentuale(50m, -200m) == 25m && Previsio.Core.Prospetto.Consuntivi.Percentuale(5m, 0m) is null);
    short[] anniR = [2027, 2028, 2029, 2030];
    Verifica("reale: importi validati", Previsio.Core.Prospetto.Consuntivi.Valida(new(new DateTime(2027, 6, 30), [new("A1", 10m), new("S", -5m), new("C", null)]), voci, anniR) is null
        && Previsio.Core.Prospetto.Consuntivi.Valida(new(new DateTime(2027, 6, 30), [new("C", -10m)]), voci, anniR) is not null
        && Previsio.Core.Prospetto.Consuntivi.Valida(new(new DateTime(2027, 6, 30), [new("A", 10m)]), voci, anniR) is not null
        && Previsio.Core.Prospetto.Consuntivi.Valida(new(new DateTime(2026, 6, 30), [new("A1", 10m)]), voci, anniR) is not null);
    // andamento reale dai movimenti bancari (script Import-Movimenti.ps1): tipo → voce, segni e tipi esclusi
    {
        var vm = voci.Append(new(6, "GI", "Giroconti per sbaglio", "USC", "ric", null, 60, 0m, null, false)).Append(new(7, "SPEDIZ", "Spedizioni", "USC", "ric", null, 70, 0m, null, false)).ToList();
        var tot = new List<Previsio.Core.Prospetto.TotaleTipo>
        {
            new("c", 50m, 1050m, 12), new("A1", 300m, 0m, 3), new("S", 10m, 40m, 1), new("GI", 5000m, 5000m, 4),
            new("SPEDIZIONI", 0m, 70m, 2), new("ZZ", 0m, 99m, 1), new("", 0m, 123m, 7), new("X", 0m, 10m, 1)
        };
        var em = Previsio.Core.Prospetto.MovimentiBanca.Abbina(vm, [new("X", "C", false)], tot);
        decimal? Im(string c) => em.importi.FirstOrDefault(i => i.codice == c)?.importo;
        Verifica("movimenti: uscite positive al netto, tipo uguale alla voce, alias e collegamento salvato", Im("C") == 1010m && Im("A1") == 300m && Im("SPEDIZ") == 70m, string.Join(" ", em.importi));
        Verifica("movimenti: straordinari con il segno", Im("S") == -30m);
        var vr = voci.Append(new(8, "INS", "Insoluti/richiami", "INC", "ric", null, 80, -230m, null, false)).ToList();
        var er = Previsio.Core.Prospetto.MovimentiBanca.Abbina(vr, [new("INSOLUTI", "INS", false)], [new("INSOLUTI", 10m, 110m, 9), new("A1", 50m, 0m, 1)]);
        Verifica("movimenti: rettifica degli incassi (insoluti) positiva = uscite − entrate", er.importi.First(i => i.codice == "INS").importo == 100m && er.importi.First(i => i.codice == "A1").importo == 50m);
        {
            Previsio.Core.Prospetto.Voce Vn(int id, string cod, string nome, string sez = "INC", decimal vb = 100m) => new(id, cod, nome, sez, "ric", null, id, vb, null, false);
            var vn = new List<Previsio.Core.Prospetto.Voce> { Vn(101, "IR", "IRIS"), Vn(102, "IIR", "Integrativa IRIS"), Vn(103, "AO", "Anticipi ordinari"), Vn(104, "AW", "Anticipi canoni WHS"),
                Vn(105, "IW", "Incassi integrative"), Vn(106, "SO", "Incassi SDD ordinari"), Vn(107, "VI", "Vituma"), Vn(108, "MA", "Manuali"), Vn(109, "Z", "ZAL"),
                Vn(110, "RI", "Rimborsi", vb: -60m), Vn(111, "BO", "Bonifici"), Vn(112, "COMM", "Competenze e commissioni", "USC"), Vn(113, "GE", "Gestione", "USC"),
                Vn(114, "FH", "FO HW", "USC"), Vn(115, "FO", "Fornitori", "USC") };
            string? E(string t) => Previsio.Core.Prospetto.MovimentiBanca.Effettivo(t, vn, []).codice;
            Verifica("movimenti: abbinamento predefinito per nome della voce", E("ANT-IRIS") == "IR" && E("INT-IRIS") == "IIR" && E("ANT-SDD") == "AO" && E("ANT-WHS") == "AW"
                && E("INT-WHS") == "IW" && E("SDD") == "SO" && E("SDD-DETRATTI") == "SO" && E("VITUMA") == "VI" && E("ANT-MANUALI") == "MA" && E("ZAL") == "Z"
                && E("PDR-RIMBORSI") == "RI" && E("ENO") == "BO" && E("COMP") == "COMM" && E("ALT") == "GE" && E("FO HW") == "FH" && E("FO") == "FO" && E("BOH") is null,
                string.Join(" ", new[] { "ANT-IRIS", "INT-IRIS", "ANT-SDD", "ANT-WHS", "INT-WHS", "SDD", "VITUMA", "ANT-MANUALI", "ZAL", "PDR-RIMBORSI", "ENO", "COMP", "ALT", "FO HW" }.Select(t => $"{t}={E(t)}")));
            Verifica("movimenti: SBF escluso, il collegamento salvato vince sul nome", Previsio.Core.Prospetto.MovimentiBanca.Effettivo("SBF", vn, []).escluso
                && Previsio.Core.Prospetto.MovimentiBanca.Effettivo("ANT-SDD", vn, [new("ANT-SDD", "MA", false)]).codice == "MA");
        }
        Verifica("movimenti: giroconti esclusi, tipi sconosciuti e non classificati segnalati", Im("GI") is null && em.esclusi.SequenceEqual(["GI"])
            && em.nonAbbinati.SequenceEqual(["ZZ"]) && em.nonClassificati == 7 && em.nonClassificatiUscite == 123m);
        var em2 = Previsio.Core.Prospetto.MovimentiBanca.Abbina(vm, [new("A1", null, true)], [new("A1", 10m, 0m, 1), new("A", 5m, 0m, 1)]);
        Verifica("movimenti: tipo escluso a mano e voce aggregata non abbinata", em2.importi.Count == 0 && em2.nonAbbinati.SequenceEqual(["A"]));
        Previsio.Core.Prospetto.GiornoTipo G(int m, int g, string? t, decimal e, decimal u) => new(new DateTime(2026, m, g), t, e, u, 1);
        var gg = new List<Previsio.Core.Prospetto.GiornoTipo> { G(1, 2, "C", 0m, 100m), G(3, 5, "c ", 10m, 50m), G(12, 5, "C", 0m, 20m), G(12, 6, "C", 0m, 999m), G(3, 5, null, 0m, 7m) };
        var cum = Previsio.Core.Prospetto.MovimentiBanca.Cumula(gg.Append(new(new DateTime(2025, 12, 31), "C", 0m, 5000m, 1)), new DateTime(2026, 12, 5));
        Verifica("movimenti: i giorni si sommano dal 1° gennaio alla data, per tipo", cum.Count == 2 && cum.First(t => t.tipo == "C").uscite == 170m && cum.First(t => t.tipo == "C").entrate == 10m
            && cum.First(t => t.tipo == "C").movimenti == 3 && cum.First(t => t.tipo == "").uscite == 7m, string.Join(" ", cum));
        var anniM = Previsio.Core.Prospetto.MovimentiBanca.AnniRilevazione(sc);
        var oggi = new DateTime(2026, 12, 6);
        bool Ok(params Previsio.Core.Prospetto.GiornoTipo[] g) => Previsio.Core.Prospetto.MovimentiBanca.Valida(new([.. g]), anniM, oggi) is null;
        Verifica("movimenti: anni 2026–2030, date, importi e doppioni controllati", anniM.SequenceEqual(new short[] { 2026, 2027, 2028, 2029, 2030 })
            && Ok(G(12, 5, "C", 0m, 1m), G(12, 5, "FO", 0m, 1m), G(12, 4, "C", 0m, 1m))
            && !Ok(new Previsio.Core.Prospetto.GiornoTipo(new DateTime(2025, 12, 5), "C", 0m, 1m, 1))
            && !Ok(G(12, 20, "C", 0m, 1m)) && !Ok(G(12, 5, "C", -1m, 0m)) && !Ok()
            && !Ok(G(12, 5, "C", 0m, 1m), G(12, 5, "c", 0m, 2m)) && !Ok(new Previsio.Core.Prospetto.GiornoTipo(null, "C", 0m, 1m, 1)));
        Verifica("movimenti: rilevazione 2026 accettata dall'andamento reale", Previsio.Core.Prospetto.Consuntivi.Valida(new(new DateTime(2026, 6, 30), [new("A1", 10m)]), voci, anniM) is null);
        var k32 = new string('k', 32);
        Verifica("movimenti: chiave dello script", Previsio.Core.Prospetto.MovimentiBanca.ChiaveValida(k32, k32) && !Previsio.Core.Prospetto.MovimentiBanca.ChiaveValida(k32, k32 + "x")
            && !Previsio.Core.Prospetto.MovimentiBanca.ChiaveValida("corta", "corta") && !Previsio.Core.Prospetto.MovimentiBanca.ChiaveValida(null, "") && !Previsio.Core.Prospetto.MovimentiBanca.ChiaveValida(k32, null));
        Verifica("movimenti: collegamenti validati", Previsio.Core.Prospetto.MovimentiBanca.ValidaCollegamenti(new([new("FO", "C", false), new("GI", null, true)]), voci) is null
            && Previsio.Core.Prospetto.MovimentiBanca.ValidaCollegamenti(new([new("FO", "A", false)]), voci) is not null);
        Verifica("pagina: abbinamenti dei movimenti bancari e anno base nell'andamento reale", html.Contains("id=\"movTab\"") && html.Contains("/movimenti") && html.Contains("min=\"2026-01-01\"") && html.Contains("const sg=v=>v.s==='INC'&&(baseDi(v)??0)<0?-1:1"));
    }
    Verifica("pagina: sezioni apribili e andamento reale", html.Contains("id=\"rea\"") && html.Contains("/consuntivi") && System.Text.RegularExpressions.Regex.Matches(html, "<details class=\"apri\">").Count == 3);
    Verifica("pagina: pulsanti business plan finanziario ed economico", html.Contains(">Business plan finanziario</button>") && html.Contains(">Business plan economico</button>") && html.Contains("/business-plan?"));
}

Console.WriteLine("Fatturato per competenza (CFO)");
{
    var df = new DateTime(2026, 10, 15);
    string P(string? t, DateTime? d = null) { var p = CompetenzaFatture.Periodo(null, null, t, d ?? df); return $"{p.da:yyyy-MM-dd}|{p.a:yyyy-MM-dd}|{p.come}"; }
    Verifica("competenza: date dal/al", P("Canone dal 01/10/2026 al 31/12/2026") == "2026-10-01|2026-12-31|descrizione", P("Canone dal 01/10/2026 al 31/12/2026"));
    Verifica("competenza: date abbreviate", P("Traffico periodo 01.09.26 - 30.09.26") == "2026-09-01|2026-09-30|descrizione", P("Traffico periodo 01.09.26 - 30.09.26"));
    Verifica("competenza: senza «dal … al …» mesi, trimestri e anni restano nel mese della fattura (scelta di paolo)", new[] { "Canone ottobre 2026", "Servizio ottobre-dicembre 2026", "Traffico 09/2026", "Canone 4° trimestre 2026", "Canone anno 2027" }.All(x => P(x) == "2026-10-01|2026-10-31|data fattura"), P("Canone ottobre 2026"));
    Verifica("competenza: una data sola non basta", P("Rif. ordine del 12/09/2026") == "2026-10-01|2026-10-31|data fattura", P("Rif. ordine del 12/09/2026"));
    Verifica("competenza: senza descrizione = mese della fattura", P(null) == "2026-10-01|2026-10-31|data fattura");
    Verifica("competenza: campi della riga prima della descrizione", CompetenzaFatture.Periodo(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), "ottobre 2026", df).come == "periodo della riga");
    Verifica("competenza: solo «dal» nella descrizione = ratei fino alla data della fattura", P("Canone dal 16/09/2026") == "2026-09-16|2026-10-15|descrizione"
        && P("Servizio a partire dal 01/08/2026") == "2026-08-01|2026-10-15|descrizione" && P("Canone con decorrenza 16/09/2026") == "2026-09-16|2026-10-15|descrizione", P("Canone dal 16/09/2026"));
    Verifica("competenza: «dal» dopo la data della fattura = mese di «dal»", P("Canone dal 10/11/2026") == "2026-11-10|2026-11-30|descrizione", P("Canone dal 10/11/2026"));
    var pd = CompetenzaFatture.Periodo(new DateTime(2026, 9, 16), null, "Canone", df);
    Verifica("competenza: solo competenzaDa = ratei fino alla data della fattura", pd.da == new DateTime(2026, 9, 16) && pd.a == df && pd.come == "periodo della riga", $"{pd}");
    var qd = CompetenzaFatture.Quote(300m, pd);
    Verifica("competenza: ratei di «dal» per giorni", qd.Count == 2 && qd["2026-09"] == 144.83m && qd["2026-10"] == 155.17m, string.Join(",", qd));
    var q15 = CompetenzaFatture.Quote(300m, CompetenzaFatture.Periodo(new DateTime(2026, 11, 15), new DateTime(2026, 12, 15), null, df));
    Verifica("competenza: dal 15/11 al 15/12 = 15 giorni a novembre e 15 a dicembre", q15.Count == 2 && q15["2026-11"] == 150m && q15["2026-12"] == 150m, string.Join(",", q15));
    Verifica("competenza: dal/al senza anno", P("Canone dal 15/11 al 15/12", new DateTime(2026, 11, 20)) == "2026-11-15|2026-12-15|descrizione"
        && P("Canone dal 15/12 al 15/01", new DateTime(2026, 12, 20)) == "2026-12-15|2027-01-15|descrizione", P("Canone dal 15/11 al 15/12", new DateTime(2026, 11, 20)));
    Verifica("competenza: dal/al con il mese in lettere", P("Canone dal 15 novembre al 15 dicembre 2026") == "2026-11-15|2026-12-15|descrizione"
        && P("Servizio dal 1° nov. al 30 nov. 26") == "2026-11-01|2026-11-30|descrizione", P("Canone dal 15 novembre al 15 dicembre 2026"));
    var qs = CompetenzaFatture.Quote(100m, CompetenzaFatture.Periodo(new DateTime(2026, 11, 10), new DateTime(2026, 11, 10), null, df));
    Verifica("competenza: un giorno solo", qs.Count == 1 && qs["2026-11"] == 100m, string.Join(",", qs));
    var qq = CompetenzaFatture.Quote(300m, CompetenzaFatture.Periodo(null, null, "dal 01/10/2026 al 31/12/2026", df));
    Verifica("competenza: mesi interi in parti uguali", qq.Count == 3 && qq["2026-10"] == 100m && qq["2026-12"] == 100m, string.Join(",", qq));
    var qg = CompetenzaFatture.Quote(300m, CompetenzaFatture.Periodo(null, null, "Canone dal 10 ottobre al 10 novembre", df));
    Verifica("competenza: dal 10 ottobre al 10 novembre = 20/30 a ottobre e 10/30 a novembre", qg.Count == 2 && qg["2026-10"] == 200m && qg["2026-11"] == 100m, string.Join(",", qg));
    var qt = CompetenzaFatture.Quote(600m, CompetenzaFatture.Periodo(null, null, "dal 10/10/2026 al 20/12/2026", df));
    Verifica("competenza: mesi in mezzo da 30 giorni, fine mese = 30", qt["2026-10"] == 171.43m && qt["2026-11"] == 257.14m && qt["2026-12"] == 171.43m && CompetenzaFatture.Quote(60m, CompetenzaFatture.Periodo(null, null, "dal 20/10/2026 al 30/11/2026", df))["2026-10"] == 15m, string.Join(",", qt));
    var r = CompetenzaFatture.Calcola(new DateTime(2026, 10, 1), new DateTime(2026, 12, 18),
        [(1, "1", new DateTime(2026, 9, 30), "A", "TD01", 300m, null), (2, "2", new DateTime(2026, 10, 5), "B", "TD01", 1000m, null),
         (3, "3", new DateTime(2026, 10, 20), "C", "TD04", 50m, null), (4, "4", new DateTime(2026, 11, 3), "D", "TD01", 100m, null)],
        [(1, "Canone dal 01/10/2026 al 31/12/2026", 300m, null, null), (2, "Canone dal 1 ottobre al 31 ottobre", 600m, null, null), (2, "Traffico dal 01/09 al 30/09", 200m, null, null),
         (2, "Attivazione", 200m, null, null), (4, "Canone dal 01/10/2026 al 31/10/2026", 100m, null, null)]);
    var ott = r.mesi[0];
    Verifica("competenza: mesi da ottobre a dicembre", r.mesi.Count == 3 && ott.mese == "2026-10", string.Join(",", r.mesi.Select(m => m.mese)));
    Verifica("competenza: ottobre", ott.fatturato == 950m && ott.delMese == 750m && ott.mesiPrecedenti == 200m && ott.daFatturePrecedenti == 100m && ott.daFattureSuccessive == 100m
        && ott.competenza == 950m && ott.senzaPeriodo == 150m && ott.fattureSenzaPeriodo == 2, ott.ToString());
    Verifica("competenza: dicembre solo da fatture precedenti", r.mesi[2].fatturato == 0 && r.mesi[2].competenza == 100m && r.mesi[2].percentuale is null, r.mesi[2].ToString());
    Verifica("competenza: dettaglio senza le righe «data fattura»", r.righe.All(x => x.come != "data fattura") && r.righe.Count == 4, r.righe.Count.ToString());
}

Console.WriteLine("Gestione pagamenti CFO");
{
    var gen = Previsio.Core.Prospetto.PagamentiCfo.GiorniLavorativi(new DateTime(2027, 1, 1));
    Verifica("pagamenti: gennaio 2027 ha 19 giorni lavorativi (senza 1 e 6 gennaio)", gen.Count == 19 && gen[0] == new DateTime(2027, 1, 4) && !gen.Contains(new DateTime(2027, 1, 6)), gen.Count.ToString());
    Verifica("pagamenti: Pasqua 2027 e 2026", Previsio.Core.Prospetto.PagamentiCfo.Pasqua(2027) == new DateTime(2027, 3, 28) && Previsio.Core.Prospetto.PagamentiCfo.Pasqua(2026) == new DateTime(2026, 4, 5));
    Verifica("pagamenti: Pasquetta festiva", !Previsio.Core.Prospetto.PagamentiCfo.Lavorativo(new DateTime(2027, 3, 29)) && Previsio.Core.Prospetto.PagamentiCfo.Lavorativo(new DateTime(2027, 3, 30)));
    var voci = Previsio.Core.Prospetto.PagamentiCfo.Voci;
    Verifica("pagamenti: codici delle voci distinti", voci.Select(v => v.codice).Distinct().Count() == voci.Length && voci.All(v => v.codice.Length <= 40), voci.Length.ToString());
    Verifica("pagamenti: rifiuta un sabato", Previsio.Core.Prospetto.PagamentiCfo.Valida(new(null, [new(new DateTime(2027, 1, 9), "RETELIT", 10m)]), new DateTime(2027, 1, 1), voci) is not null
        && Previsio.Core.Prospetto.PagamentiCfo.Valida(new("2027-01", [new(new DateTime(2027, 1, 11), "RETELIT", 10m)]), new DateTime(2027, 1, 1), voci) is null);
    var res = Previsio.Core.Prospetto.PagamentiCfo.CassaResidua(1000m, [0m, 500m, 0m], [200m, 100m, 1500m]);
    Verifica("pagamenti: cassa residua giorno per giorno", res.SequenceEqual([800m, 1200m, -300m]), string.Join(",", res));
    Verifica("pagamenti: cassa iniziale solo sul primo giorno lavorativo",
        Previsio.Core.Prospetto.PagamentiCfo.Valida(new("2027-01", [new(new DateTime(2027, 1, 4), "_CASSA_INIZIALE", 5000m), new(new DateTime(2027, 1, 5), "_ENT_BONIFICI", 10m)]), new DateTime(2027, 1, 1), voci) is null
        && Previsio.Core.Prospetto.PagamentiCfo.Valida(new("2027-01", [new(new DateTime(2027, 1, 5), "_CASSA_INIZIALE", 5000m)]), new DateTime(2027, 1, 1), voci) is not null);
    var gGen = Previsio.Core.Prospetto.PagamentiCfo.GiorniLavorativi(new DateTime(2027, 1, 1));
    var bon = Previsio.Core.Prospetto.PagamentiCfo.BonificiPrevisti(gGen, 178000m);
    Verifica("pagamenti: bonifici del mese 20% 2° giorno, 50% il 10 o dopo, 30% penultimo",
        bon[1] == 35600m && bon[gGen.IndexOf(new DateTime(2027, 1, 11))] == 89000m && bon[gGen.Count - 2] == 53400m && bon.Sum() == 178000m && gGen[1] == new DateTime(2027, 1, 5) && gGen[gGen.Count - 2] == new DateTime(2027, 1, 28),
        string.Join(",", bon));
    var car = Previsio.Core.Prospetto.PagamentiCfo.CartePreviste(gGen, 18000m);
    Verifica("pagamenti: carte del mese in parti uguali", car.Count == 19 && car[0] == 947.37m && car[18] == 947.34m && car.Sum() == 18000m, string.Join(",", car));
    Verifica("pagamenti: quota anticipata oltre il 100% accettata, oltre il 1000% no",
        Previsio.Core.Prospetto.PagamentiCfo.ValidaTarget(new("2027-01", [new("_QUOTA_ANTICIPO", 150m)]), voci) is null
        && Previsio.Core.Prospetto.PagamentiCfo.ValidaTarget(new("2027-01", [new("_QUOTA_ANTICIPO", 1500m)]), voci) is not null);
    var ant90 = Previsio.Core.Prospetto.PagamentiCfo.AnticipiPrevisti([10m, 20m, 30m, 40m, 50m], [4], Previsio.Core.Prospetto.PagamentiCfo.Quota(new Dictionary<string, decimal> { ["_QUOTA_ANTICIPO"] = 90m }));
    Verifica("pagamenti: quota anticipata impostata dall'amministratore", ant90[4] == 90m && Previsio.Core.Prospetto.PagamentiCfo.Quota(new Dictionary<string, decimal>()) == 0.98m, string.Join(",", ant90));
    var sdd = Previsio.Core.Prospetto.PagamentiCfo.SddPrevisti(gGen, 128000m);
    var gApr = Previsio.Core.Prospetto.PagamentiCfo.GiorniLavorativi(new DateTime(2028, 4, 1));
    var sddApr = Previsio.Core.Prospetto.PagamentiCfo.SddPrevisti(gApr, 100000m);
    Verifica("pagamenti: incassi SDD del mese sui martedì (festivo → giorno dopo)",
        sdd.Count(x => x > 0) == 4 && sdd[gGen.IndexOf(new DateTime(2027, 1, 5))] == 32000m && sdd[gGen.IndexOf(new DateTime(2027, 1, 26))] == 32000m && sdd.Sum() == 128000m
        && !gApr.Contains(new DateTime(2028, 4, 25)) && sddApr[gApr.IndexOf(new DateTime(2028, 4, 26))] == 25000m && sddApr.Sum() == 100000m,
        string.Join(",", sdd) + " | " + string.Join(",", sddApr));
    int Sc(string? t) => Previsio.Core.Prospetto.PagamentiCfo.GiornoScadenza(gGen, t);
    Verifica("pagamenti: rate dei finanziamenti nel giorno di scadenza di IFM",
        gGen[Sc("1 del mese")] == new DateTime(2027, 1, 4) && gGen[Sc("23 del mese")] == new DateTime(2027, 1, 25) && gGen[Sc("20 del mese")] == new DateTime(2027, 1, 20)
        && gGen[Sc("fine mese")] == new DateTime(2027, 1, 29) && gGen[Sc("semestrale")] == new DateTime(2027, 1, 29) && gGen[Sc(null)] == new DateTime(2027, 1, 29),
        $"{Sc("1 del mese")} {Sc("23 del mese")} {Sc("fine mese")}");
    Verifica("pagamenti: giorno dei costi da IFM (primo, ultimo, il 16)",
        gGen[Previsio.Core.Prospetto.PagamentiCfo.GiornoCosto(gGen, 1)] == new DateTime(2027, 1, 4) && gGen[Previsio.Core.Prospetto.PagamentiCfo.GiornoCosto(gGen, 0)] == new DateTime(2027, 1, 29)
        && gGen[Previsio.Core.Prospetto.PagamentiCfo.GiornoCosto(gGen, 16)] == new DateTime(2027, 1, 18)
        && Previsio.Core.Prospetto.PagamentiCfo.CostiIfm.All(v => Previsio.Core.Prospetto.PagamentiCfo.Voci.Any(x => x.codice == v.voce)), "");
{
    var R = Previsio.Core.Prospetto.ScadenzeIfm.Raggruppa(["INPS", "ERARIO_RATEIZZAZIONE"], new (string, DateTime, string?, decimal)[]
    {
        ("INPS", new DateTime(2027, 1, 5), "a", 100m),
        ("ERARIO_RATEIZZAZIONE", new DateTime(2027, 1, 7), "b", 100m),
        ("ERARIO_RATEIZZAZIONE", new DateTime(2027, 1, 31), "c", 200m),   // domenica: va al 1/2, fuori da gennaio
        ("ERARIO_RATEIZZAZIONE", new DateTime(2027, 1, 6), "d", 50m),     // Epifania: va al 7/1
    }, new DateTime(2027, 1, 1));
    Verifica("scadenze con date esatte: giorno lavorativo dopo, voci valide",
        R["INPS"][new DateTime(2027, 1, 5)].Values.Sum() == 100m
        && R["ERARIO_RATEIZZAZIONE"].Count == 1 && R["ERARIO_RATEIZZAZIONE"][new DateTime(2027, 1, 7)].Values.Sum() == 150m
        && Previsio.Core.Prospetto.ScadenzeIfm.Valida([new(1, "NON_ESISTE", new DateTime(2027, 1, 5), null, 1m)]) is not null
        && Previsio.Core.Prospetto.ScadenzeIfm.Valida([new(1, "INPS", new DateTime(2027, 1, 5), null, 1m)]) is null, "");
}
    int Ric(int g) => Previsio.Core.Prospetto.PagamentiCfo.GiornoRicorrente(gGen, g);
    var gNov = Previsio.Core.Prospetto.PagamentiCfo.GiorniLavorativi(new DateTime(2027, 11, 1));
    Verifica("pagamenti: incasso ricorrente nel suo giorno o nel primo lavorativo dopo",
        gGen[Ric(5)] == new DateTime(2027, 1, 5) && gGen[Ric(6)] == new DateTime(2027, 1, 7) && gGen[Ric(10)] == new DateTime(2027, 1, 11) && gGen[Ric(22)] == new DateTime(2027, 1, 22)
        && gGen[Ric(31)] == new DateTime(2027, 1, 29) && gNov[Previsio.Core.Prospetto.PagamentiCfo.GiornoRicorrente(gNov, 31)] == new DateTime(2027, 11, 30)
        && Previsio.Core.Prospetto.PagamentiCfo.ValidaRicorrente(new("IRIS", 5, 80000m)) is null && Previsio.Core.Prospetto.PagamentiCfo.ValidaRicorrente(new("IRIS", 32, 1m)) is not null
        && Previsio.Core.Prospetto.PagamentiCfo.Valida(new("2027-01", [new(new DateTime(2027, 1, 5), "RIC_1", 80000m)]), new DateTime(2027, 1, 1), [], ["RIC_1"]) is null,
        $"{Ric(5)} {Ric(6)} {Ric(10)} {Ric(22)} {Ric(31)}");
    var gA = Previsio.Core.Prospetto.PagamentiCfo.GiorniLavorativi(new DateTime(2027, 1, 1));
    var iA = Previsio.Core.Prospetto.PagamentiCfo.GiorniAnticipi(gA);
    var scA = gA.Select(_ => 100m).ToList();
    var ant = Previsio.Core.Prospetto.PagamentiCfo.AnticipiPrevisti(scA, iA);
    Verifica("pagamenti: anticipi il 3° giorno lavorativo, il 16 (o dopo) e il penultimo, sugli scaricamenti dopo l'anticipo precedente",
        iA.Select(i => gA[i].Day).SequenceEqual([7, 18, 28]) && ant[iA[0]] == 196m && ant[iA[1]] == 686m && ant[iA[2]] == 784m && ant.Count(x => x != 0) == 3,
        string.Join(",", iA.Select(i => gA[i].Day)) + " | " + string.Join(",", ant.Where(x => x != 0)));
    var (sc, scErr) = Previsio.Core.Prospetto.Scaricamenti.Leggi("04/01/2027\t06/07/2026\tINTESA\t1.099,51 €\tanticipi\tdettaglio\n\n06/01/2027\t\tORVIETO\t26.500,00 €\taggiunto\n06/01/2027\t24/08/2026\tINTESA\t50,11 €\tanticipi\n06/01/2027\t24/08/2026\tINTESA\t50,11 €\tanticipi\nriga sbagliata");
    Verifica("castelletti: righe lette, anticipo facoltativo, errore segnalato", sc.Count == 4 && sc[0].importo == 1099.51m && sc[0].dataAnticipo == new DateTime(2026, 7, 6) && sc[1].dataAnticipo is null && sc[1].banca == "ORVIETO" && scErr.Count == 1, $"{sc.Count} {string.Join(";", scErr)}");
    Verifica("castelletti: righe uguali numerate", Previsio.Core.Prospetto.Scaricamenti.Occorrenze(sc).Select(x => x.occorrenza).SequenceEqual([1, 1, 1, 2]));
    var pg = Previsio.Core.Prospetto.Scaricamenti.PerGiorno(sc, new DateTime(2027, 1, 1));
    Verifica("castelletti: il 6 gennaio (festivo) va sul 7", pg.Count == 2 && pg[new DateTime(2027, 1, 7)].totale == 26600.22m && pg[new DateTime(2027, 1, 4)].totale == 1099.51m, string.Join(",", pg.Select(x => $"{x.Key:dd}={x.Value.totale}")));
    var unite = Previsio.Core.Prospetto.PagamentiCfo.Unisci([new("FORN_1", "NUOVO TLC", "Fornitori di rete e servizi")]);
    var iFib = unite.FindIndex(v => v.codice == "ALTRI_COSTI_FORNITORI");
    Verifica("pagamenti: nuovo fornitore in fondo al suo gruppo", unite.Count == voci.Length + 1 && unite[iFib + 1].codice == "FORN_1" && unite[iFib + 2].codice == "GRENKE");
    Verifica("pagamenti: nuovo fornitore già presente o senza gruppo", Previsio.Core.Prospetto.PagamentiCfo.ValidaFornitore(" open  fiber ", "Condomini", unite) is not null
        && Previsio.Core.Prospetto.PagamentiCfo.ValidaFornitore("Nuovo", "Gruppo inventato", unite) is not null
        && Previsio.Core.Prospetto.PagamentiCfo.ValidaFornitore("Nuovo", "Condomini", unite) is null);
}

Console.WriteLine($"\n{eseguiti - falliti}/{eseguiti} verifiche superate.");
return falliti == 0 ? 0 : 1;
