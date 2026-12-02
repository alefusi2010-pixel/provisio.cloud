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

Console.WriteLine("Script SQL");
foreach (var f in Directory.GetFiles(Path.Combine(dir, "database"), "*.sql").OrderBy(x => x))
{
    var s = File.ReadAllText(f); var nome = Path.GetFileName(f);
    Verifica($"{nome}: nessun DROP/TRUNCATE/DELETE", !Regex.IsMatch(s, @"\b(DROP|TRUNCATE|DELETE)\b", RegexOptions.IgnoreCase));
    var tabelle = Regex.Matches(s, @"CREATE\s+TABLE\s+([\w.]+)", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value).ToList();
    var nonProtette = tabelle.Where(t => !Regex.IsMatch(s, $@"IF\s+OBJECT_ID\(N?'{Regex.Escape(t)}'(,\s*N?'U')?\)\s+IS\s+NULL[\s\S]{{0,80}}CREATE\s+TABLE\s+{Regex.Escape(t)}\b", RegexOptions.IgnoreCase)).ToList();
    Verifica($"{nome}: {tabelle.Count} tabelle create solo se mancano", nonProtette.Count == 0, string.Join(", ", nonProtette));
}

Console.WriteLine($"\n{eseguiti - falliti}/{eseguiti} verifiche superate.");
return falliti == 0 ? 0 : 1;
