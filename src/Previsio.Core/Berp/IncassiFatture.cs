using System.Globalization;
using System.Text;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Berp;

/// <summary>
/// Incassi delle fatture attive da un file CSV estratto dal gestionale (una riga per fattura, con importo pagato e data
/// del pagamento) sulla banca indicata con --banca. Per ora c'è solo la SIMULAZIONE: legge il file e il database, abbina ogni riga a una fattura di Previsio
/// e scrive un report, senza scrivere nulla nel database.
///
/// Tracciato (separatore «;», senza intestazione, decimali con la virgola, UTF-8):
///   0 id fattura nel gestionale · 1 id sezionale · 2 nome sezionale · 3 numero · 4 numero completo (es. «PA/1», «A/1», «87»)
///   5 data fattura · 6 ragione sociale · 7 partita IVA / codice fiscale · 8 nota di credito (1 = sì) · 9 imponibile · 10 IVA
///   11 totale · 12 pagato · 13 residuo · 14 pagamento parziale («SI») · 15 data pagamento (o «NULL»)
/// </summary>
public static class IncassiFatture
{
    public sealed record Riga(int NumeroRiga, string IdSorgente, string SezionaleId, string Sezionale, int? Numero, string NumeroCompleto,
        DateTime Data, string Cliente, string PartitaIva, bool NotaCredito, decimal Imponibile, decimal Iva, decimal Totale,
        decimal Pagato, decimal Residuo, bool Parziale, DateTime? DataPagamento);

    public sealed record Fattura(int id, int anno, int? numero, string numeroCompleto, DateTime data, string tipoDocumento, string? partitaIVA,
        decimal totale, string? incasso, int? movimentoId, string? origine, string? sezionale, string? registro);

    public sealed record Scadenza(int id, string? numeroDocumento, DateTime? dataDocumento, decimal importo, decimal residuo, string stato);

    public sealed record Esito(Riga Riga, string Stato, string? Metodo, Fattura? Fattura, int Scadenze, string? StatoScadenze, string Note);

    // esiti: le righe «da registrare» sono quelle che un import vero trasformerebbe in incasso
    public const string DaRegistrare = "da registrare";
    public const string DaRegistrareParziale = "da registrare (parziale)";
    public const string NotaDiCredito = "esclusa: nota di credito";
    public const string ImportoZero = "esclusa: niente da incassare";
    public const string NonTrovata = "scartata: fattura non trovata in Previsio";
    public const string Ambigua = "scartata: più fatture possibili";
    public const string GiaIncassata = "esclusa: già incassata in Previsio";
    public const string SenzaData = "da decidere: pagata ma senza data di pagamento";
    public const string OltreTotale = "da decidere: pagato superiore al totale";

    static readonly CultureInfo It = CultureInfo.GetCultureInfo("it-IT");

    static decimal Num(string s) => decimal.Parse(s.Trim(), NumberStyles.Number, It);

    static DateTime? Data(string s)
    {
        s = s.Trim();
        if (s.Length == 0 || s.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return null;
        return DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal);
    }

    /// <summary>Legge il CSV. Le righe che non si leggono finiscono in <paramref name="errori"/> e non fermano la lettura.</summary>
    public static List<Riga> Leggi(TextReader testo, List<string> errori)
    {
        var righe = new List<Riga>();
        var n = 0;
        while (testo.ReadLine() is { } linea)
        {
            n++;
            linea = linea.TrimStart('﻿');
            if (string.IsNullOrWhiteSpace(linea)) continue;
            var c = linea.Split(';');
            if (c.Length < 16) { errori.Add($"riga {n}: {c.Length} colonne invece di 16"); continue; }
            try
            {
                righe.Add(new Riga(n, c[0].Trim(), c[1].Trim(), c[2].Trim(), int.TryParse(c[3].Trim(), out var num) ? num : null, c[4].Trim(),
                    Data(c[5]) ?? throw new FormatException("manca la data della fattura"), c[6].Trim(), c[7].Trim(), c[8].Trim() == "1",
                    Num(c[9]), Num(c[10]), Num(c[11]), Num(c[12]), Num(c[13]), c[14].Trim().Equals("SI", StringComparison.OrdinalIgnoreCase), Data(c[15])));
            }
            catch (FormatException ex) { errori.Add($"riga {n}: {ex.Message}"); }
        }
        return righe;
    }

    /// <summary>Numero completo confrontabile: maiuscolo, senza spazi, «1/PA» e «PA/1» diventano uguali.</summary>
    public static string Normalizza(string? numero)
    {
        var s = new string((numero ?? "").ToUpperInvariant().Where(ch => !char.IsWhiteSpace(ch)).ToArray());
        var p = s.Split('/', '-');
        if (p.Length == 2 && p[0].All(char.IsDigit) && !p[1].All(char.IsDigit)) return $"{p[1]}/{p[0].TrimStart('0')}";
        if (p.Length == 2 && p[1].All(char.IsDigit)) return $"{p[0]}/{p[1].TrimStart('0')}";
        return s.All(char.IsDigit) ? s.TrimStart('0') : s;
    }

    static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
    static bool Uguali(decimal a, decimal b) => Math.Abs(R2(a) - R2(b)) <= 0.02m;
    static string Pi(string? s)
    {
        var x = new string((s ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        return x.Length == 13 && x.StartsWith("IT") && x[2..].All(char.IsDigit) ? x[2..] : x;
    }

    /// <summary>
    /// Abbina ogni riga del file a una fattura e decide cosa ne farebbe l'import. Funzione pura: la usano la simulazione e le verifiche.
    /// Ordine di abbinamento: stesso id del gestionale (con data e totale uguali), poi numero completo e anno, poi numero, data e totale.
    /// </summary>
    public static List<Esito> Abbina(IReadOnlyList<Riga> righe, IReadOnlyList<Fattura> fatture, IReadOnlyList<Scadenza> scadenze)
    {
        var perId = fatture.ToDictionary(f => f.id);
        var perNumeroCompleto = fatture.ToLookup(f => (f.anno, Normalizza(f.numeroCompleto)));
        var perNumeroData = fatture.Where(f => f.numero is not null).ToLookup(f => (f.numero!.Value, f.data.Date));
        var scadenzePerDoc = scadenze.Where(s => s.dataDocumento is not null).ToLookup(s => (Normalizza(s.numeroDocumento), s.dataDocumento!.Value.Date));
        var giaUsate = new Dictionary<int, int>();
        var esiti = new List<Esito>();

        foreach (var r in righe)
        {
            if (r.NotaCredito || r.Totale < 0) { esiti.Add(new(r, NotaDiCredito, null, null, 0, null, "le note di credito non si incassano")); continue; }
            if (r.Totale == 0 || r.Pagato <= 0) { esiti.Add(new(r, ImportoZero, null, null, 0, null, "")); continue; }

            Fattura? f = null; string? metodo = null; var candidati = 0;
            if (int.TryParse(r.IdSorgente, out var idS) && perId.TryGetValue(idS, out var fi) && fi.data.Date == r.Data.Date && Uguali(fi.totale, r.Totale))
                (f, metodo) = (fi, "id");
            if (f is null)
            {
                var c = perNumeroCompleto[(r.Data.Year, Normalizza(r.NumeroCompleto))].Where(x => x.data.Date == r.Data.Date).ToList();
                if (c.Count == 1) (f, metodo) = (c[0], "numero completo");
                candidati = Math.Max(candidati, c.Count);
            }
            if (f is null && r.Numero is int numero)
            {
                var c = perNumeroData[(numero, r.Data.Date)].Where(x => Uguali(x.totale, r.Totale)).ToList();
                if (c.Count > 1) c = c.Where(x => Pi(x.partitaIVA) == Pi(r.PartitaIva)).ToList();
                if (c.Count == 1) (f, metodo) = (c[0], "numero, data e totale");
                candidati = Math.Max(candidati, c.Count);
            }
            if (f is null) { esiti.Add(new(r, candidati > 1 ? Ambigua : NonTrovata, null, null, 0, null, candidati > 1 ? $"{candidati} fatture con stesso numero e data" : "")); continue; }

            var note = new List<string>();
            if (giaUsate.TryGetValue(f.id, out var altra)) note.Add($"fattura già abbinata alla riga {altra} del file");
            else giaUsate[f.id] = r.NumeroRiga;
            if (!Uguali(f.totale, r.Totale)) note.Add($"totale diverso: Previsio {f.totale:N2}, file {r.Totale:N2}");
            if (Pi(f.partitaIVA) is { Length: > 0 } pf && Pi(r.PartitaIva) is { Length: > 0 } pr && pf != pr) note.Add($"P.IVA diversa: Previsio {f.partitaIVA}, file {r.PartitaIva}");
            if (f.tipoDocumento == "TD04") note.Add("in Previsio è una nota di credito");

            var sc = scadenzePerDoc[(Normalizza(f.numeroCompleto), f.data.Date)].ToList();
            var statoSc = sc.Count == 0 ? null : sc.All(s => s.stato == "S") ? "saldata" : sc.Any(s => s.stato != "A") ? "parziale" : "aperta";
            var residuoSc = sc.Sum(s => s.residuo);

            string stato;
            if (!string.IsNullOrWhiteSpace(f.incasso) || statoSc == "saldata") stato = GiaIncassata;
            else if (r.DataPagamento is null) stato = SenzaData;
            else if (r.Pagato > r.Totale + 0.01m) stato = OltreTotale;
            else if (r.Parziale || r.Residuo > 0.01m) stato = DaRegistrareParziale;
            else stato = DaRegistrare;
            if (stato.StartsWith("da registrare") && sc.Count > 0 && r.Pagato > residuoSc + 0.01m) note.Add($"pagato {r.Pagato:N2} oltre il residuo della scadenza {residuoSc:N2}");
            if (!string.IsNullOrWhiteSpace(f.incasso)) note.Add($"incasso in Previsio: {f.incasso}");
            esiti.Add(new(r, stato, metodo, f, sc.Count, statoSc, string.Join(" · ", note)));
        }
        return esiti;
    }

    /// <summary>Simulazione: legge file e database, scrive il report CSV e stampa il riepilogo. Non scrive nulla nel database.</summary>
    public static async Task<int> SimulaAsync(Db db, string file, string report, string? banca, Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        if (!File.Exists(file)) throw new FileNotFoundException($"File non trovato: {file}");
        var errori = new List<string>();
        List<Riga> righe;
        using (var sr = new StreamReader(file, Encoding.UTF8)) righe = Leggi(sr, errori);
        log($"File: {righe.Count:N0} righe lette, {errori.Count} non leggibili");
        foreach (var e in errori.Take(20)) log($"  {e}");
        if (righe.Count == 0) return 0;

        var dal = righe.Min(r => r.Data).Date; var al = righe.Max(r => r.Data).Date;
        await using var c = await db.ApriAsync();
        var fatture = (await c.QueryAsync<Fattura>(@"
            SELECT f.id, CAST(f.anno AS INT) AS anno, f.numero, f.numeroCompleto, f.data, f.tipoDocumento, f.partitaIVA, f.totale, f.incasso, f.movimentoId, f.origine,
                   r.sezionale, r.codice AS registro
            FROM berp.FattureAttive f LEFT JOIN berp.RegistriIva r ON r.id = f.registroIVAId
            WHERE f.riepilogo = 0 AND f.data BETWEEN @dal AND @al", new { dal, al }, commandTimeout: 300)).ToList();
        var scadenze = (await c.QueryAsync<Scadenza>(@"
            SELECT id, numeroDocumento, dataDocumento, importo, residuo, stato FROM berp.Scadenze
            WHERE tipo = 'C' AND dataDocumento BETWEEN @dal AND @al", new { dal, al }, commandTimeout: 300)).ToList();
        var banche = (await c.QueryAsync<(int id, string codice, string descrizione, string? iban, int? contoId, bool attivo)>(
            "SELECT id, codice, descrizione, iban, contoId, attivo FROM berp.Banche ORDER BY id")).ToList();
        var registri = (await c.QueryAsync<(int id, string codice, string descrizione, string tipo, string sezionale)>(
            "SELECT id, codice, descrizione, tipo, sezionale FROM berp.RegistriIva WHERE tipo = 'V' ORDER BY id")).ToList();

        // banca degli incassi: id, codice o IBAN di berp.Banche
        var scelta = banca is null ? default : banche.FirstOrDefault(b => b.id.ToString() == banca.Trim()
            || b.codice.Equals(banca.Trim(), StringComparison.OrdinalIgnoreCase)
            || (b.iban ?? "").Replace(" ", "").Equals(banca.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));
        string? problemaBanca = banca is null ? "non indicata (aggiungi --banca con id, codice o IBAN)"
            : scelta.codice is null ? $"«{banca}» non trovata in Previsio"
            : scelta.contoId is null ? $"{scelta.descrizione}: manca il conto contabile collegato (Tabelle › Banche)"
            : !scelta.attivo ? $"{scelta.descrizione}: banca non attiva" : null;
        log(problemaBanca is null ? $"Banca degli incassi: {scelta.codice} · {scelta.descrizione} {scelta.iban}" : $"ATTENZIONE banca: {problemaBanca}");

        log($"Previsio: {fatture.Count:N0} fatture attive dal {dal:dd/MM/yyyy} al {al:dd/MM/yyyy} " +
            $"({fatture.Count(f => f.movimentoId is not null):N0} con registrazione propria in prima nota), {scadenze.Count:N0} scadenze clienti");
        foreach (var g in fatture.GroupBy(f => f.registro ?? "(senza registro)").OrderBy(g => g.Key))
            log($"  registro {g.Key}: {g.Count():N0} fatture, numeri da «{g.MinBy(f => f.data)!.numeroCompleto}» a «{g.MaxBy(f => f.data)!.numeroCompleto}»");

        var esiti = Abbina(righe, fatture, scadenze);

        log("");
        log("Esito                                              righe        importo pagato");
        foreach (var g in esiti.GroupBy(e => e.Stato).OrderBy(g => g.Key))
            log($"  {g.Key,-48} {g.Count(),7:N0} {g.Sum(e => e.Riga.Pagato),20:N2}");
        log($"  {"totale",-48} {esiti.Count,7:N0} {esiti.Sum(e => e.Riga.Pagato),20:N2}");

        log("");
        log("Abbinamento: " + string.Join(", ", esiti.Where(e => e.Metodo is not null).GroupBy(e => e.Metodo).Select(g => $"{g.Key} {g.Count():N0}")));
        log("Per sezionale (abbinate / righe del file): " + string.Join(", ", esiti.GroupBy(e => e.Riga.Sezionale)
            .Select(g => $"{g.Key} {g.Count(e => e.Fattura is not null):N0}/{g.Count():N0}")));
        var daReg = esiti.Where(e => e.Stato.StartsWith("da registrare")).ToList();
        log($"Da registrare: {daReg.Count:N0} incassi per {daReg.Sum(e => e.Riga.Pagato):N2} euro, in {daReg.Select(e => e.Riga.DataPagamento!.Value.Date).Distinct().Count()} giorni di pagamento; " +
            $"{daReg.Count(e => e.Scadenze > 0):N0} hanno una scadenza in Previsio, {daReg.Count(e => e.Fattura!.movimentoId is not null):N0} una registrazione propria della fattura");
        foreach (var m in daReg.GroupBy(e => e.Riga.DataPagamento!.Value.ToString("yyyy-MM")).OrderBy(g => g.Key))
            log($"  pagamenti {m.Key}: {m.Count(),7:N0} {m.Sum(e => e.Riga.Pagato),18:N2}");
        var conNote = esiti.Count(e => e.Note.Length > 0 && e.Fattura is not null);
        if (conNote > 0) log($"Righe abbinate con un avviso (totale, P.IVA, doppioni): {conNote:N0}, vedi la colonna «note» del report");

        log("");
        log(problemaBanca is null ? $"Gli incassi andrebbero su: {scelta.codice} · {scelta.descrizione}" : $"Banca da sistemare prima dell'import: {problemaBanca}");
        log("Banche in Previsio:");
        foreach (var b in banche) log($"  {b.id,3} {b.codice,-10} {b.descrizione} {b.iban}{(b.contoId is null ? " · senza conto contabile" : "")}{(b.attivo ? "" : " · non attiva")}");
        log("Registri IVA vendite: " + string.Join(", ", registri.Select(r => $"{r.codice} (sezionale «{r.sezionale}»)")));

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
        await using (var w = new StreamWriter(report, false, new UTF8Encoding(true)))
        {
            await w.WriteLineAsync("esito;abbinata per;riga file;id gestionale;sezionale;numero;data fattura;cliente;partita IVA;totale;pagato;residuo;data pagamento;" +
                "id Previsio;numero Previsio;registro Previsio;totale Previsio;incasso Previsio;scadenze Previsio;stato scadenze;banca;note");
            foreach (var e in esiti)
            {
                var r = e.Riga; var f = e.Fattura;
                string[] v = [e.Stato, e.Metodo ?? "", r.NumeroRiga.ToString(), r.IdSorgente, r.Sezionale, r.NumeroCompleto, r.Data.ToString("dd/MM/yyyy"), r.Cliente, r.PartitaIva,
                    r.Totale.ToString("0.00", It), r.Pagato.ToString("0.00", It), r.Residuo.ToString("0.00", It), r.DataPagamento?.ToString("dd/MM/yyyy") ?? "",
                    f?.id.ToString() ?? "", f?.numeroCompleto ?? "", f?.registro ?? "", f?.totale.ToString("0.00", It) ?? "", f?.incasso ?? "", e.Scadenze.ToString(), e.StatoScadenze ?? "",
                    e.Stato.StartsWith("da registrare") && problemaBanca is null ? scelta.codice : "", e.Note];
                await w.WriteLineAsync(string.Join(";", v.Select(x => x.Replace(';', ',').Replace('\n', ' ').Replace('\r', ' '))));
            }
        }
        log("");
        log($"Report riga per riga: {Path.GetFullPath(report)}");
        log("SIMULAZIONE: nel database non è stato scritto nulla.");
        return daReg.Count;
    }
}
