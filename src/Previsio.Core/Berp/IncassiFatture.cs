using System.Globalization;
using System.Text;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Berp;

/// <summary>
/// Incassi delle fatture attive da un file CSV estratto dal gestionale (una riga per fattura, con importo pagato e data
/// del pagamento e, nel tracciato con la banca, la banca di ogni incasso). Per ora c'è solo la SIMULAZIONE: legge il file e il database,
/// abbina ogni riga a una fattura di Previsio e a una banca di Previsio e scrive un report, senza scrivere nulla nel database.
///
/// Due tracciati, riconosciuti dal numero di colonne (separatore «;», senza intestazione, decimali con la virgola, UTF-8, «NULL» = vuoto):
///  16 colonne: 0 id fattura nel gestionale · 1 id sezionale · 2 nome sezionale · 3 numero · 4 numero completo (es. «PA/1», «A/1», «87»)
///   5 data fattura · 6 ragione sociale · 7 partita IVA / codice fiscale · 8 nota di credito (1 = sì) · 9 imponibile · 10 IVA
///   11 totale · 12 pagato · 13 residuo · 14 pagamento parziale («SI») · 15 data pagamento
///  23 colonne (con la banca): 0 id sezionale · 1 nome sezionale · 2 numero · 3 numero completo · 4 data fattura · 5 ragione sociale
///   6 partita IVA / CF · 7 nota di credito (1 = sì) · 8 imponibile · 9 IVA · 10 totale · 11 pagato · 12 residuo · 13 parziale (1 = sì)
///   14 data pagamento · 15 modo di pagamento (PAYPAL, BONIFICO, RID, OMAGGIO, CARTA, CONTANTI…) · 16 nota pagamento · 17 banca · 18 IBAN
///   19 fonte della banca · 20 data movimento bancario · 21 importo movimento · 22 (non usata)
/// La banca di Previsio si trova dall'IBAN (o dal nome); --banca indica quella da usare per le righe senza banca
/// (mai per PayPal, carta, contanti e omaggi); --banca-carte quella per i pagamenti con carta senza banca;
/// --conto-cassa il conto di cassa (codice del piano dei conti) per PayPal e contanti senza banca.
/// Le righe escluse o «da decidere» non lasciano traccia: si possono importare più avanti, e quelle già incassate vengono saltate.
/// </summary>
public static class IncassiFatture
{
    public sealed record Riga(int NumeroRiga, string IdSorgente, string SezionaleId, string Sezionale, int? Numero, string NumeroCompleto,
        DateTime Data, string Cliente, string PartitaIva, bool NotaCredito, decimal Imponibile, decimal Iva, decimal Totale,
        decimal Pagato, decimal Residuo, bool Parziale, DateTime? DataPagamento,
        string Modo = "", string Banca = "", string Iban = "", string FonteBanca = "");

    public sealed record Fattura(int id, int anno, int? numero, string numeroCompleto, DateTime data, string tipoDocumento, string? partitaIVA,
        decimal totale, string? incasso, int? movimentoId, string? origine, string? sezionale, string? registro,
        bool importata = false, int? anagraficaId = null, string? ragioneSociale = null);

    public sealed record Scadenza(int id, string? numeroDocumento, DateTime? dataDocumento, decimal importo, decimal residuo, string stato);

    public sealed record Banca(int id, string codice, string descrizione, string? iban, int? contoId, bool attivo);

    public sealed record Esito(Riga Riga, string Stato, string? Metodo, Fattura? Fattura, int Scadenze, string? StatoScadenze, string Note, Banca? Banca = null);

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
    public const string PagataPrima = "da decidere: data di pagamento precedente alla fattura";
    public const string Omaggio = "esclusa: omaggio";
    public const string SenzaBanca = "da decidere: banca non indicata";
    public const string BancaSconosciuta = "da decidere: banca non presente in Previsio";
    public const string BancaSenzaConto = "da decidere: banca senza conto contabile o non attiva";
    public const string SenzaBancaAltroModo = "da decidere: PayPal, carta o contanti (quale conto?)";
    static readonly string[] ModiSenzaBanca = ["PAYPAL", "CARTA", "CONTANTI", "ALTRO"];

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
            if (c.Length is not (16 or 23)) { errori.Add($"riga {n}: {c.Length} colonne invece di 16 o 23"); continue; }
            try
            {
                string T(int i) => c[i].Trim() is var v && v.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? "" : v;
                if (c.Length == 23)
                {
                    righe.Add(new Riga(n, "", T(0), T(1), int.TryParse(T(2), out var nn) ? nn : null, T(3),
                        Data(c[4]) ?? throw new FormatException("manca la data della fattura"), T(5), T(6), T(7) == "1",
                        Num(c[8]), Num(c[9]), Num(c[10]), Num(c[11]), Num(c[12]), T(13) is "1" or "SI", Data(c[14]),
                        T(15).ToUpperInvariant(), T(17), T(18).Replace(" ", "").ToUpperInvariant(), T(19)));
                    continue;
                }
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
    public static List<Esito> Abbina(IReadOnlyList<Riga> righe, IReadOnlyList<Fattura> fatture, IReadOnlyList<Scadenza> scadenze,
        IReadOnlyList<Banca>? banche = null, Banca? predefinita = null, Banca? carte = null, Banca? cassa = null)
    {
        banche ??= [];
        static string Iban(string? x) => (x ?? "").Replace(" ", "").ToUpperInvariant();
        var perIban = banche.Where(b => Iban(b.iban).Length > 0).GroupBy(b => Iban(b.iban)).ToDictionary(g => g.Key, g => g.First());
        var perNome = banche.GroupBy(b => b.descrizione.Trim().ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
        var perId = fatture.ToDictionary(f => f.id);
        var perNumeroCompleto = fatture.ToLookup(f => (f.anno, Normalizza(f.numeroCompleto)));
        var perNumeroData = fatture.Where(f => f.numero is not null).ToLookup(f => (f.numero!.Value, f.data.Date));
        var scadenzePerDoc = scadenze.Where(s => s.dataDocumento is not null).ToLookup(s => (Normalizza(s.numeroDocumento), s.dataDocumento!.Value.Date));
        var giaUsate = new Dictionary<int, int>();
        var esiti = new List<Esito>();

        static string? Esclusa(Riga r) => r.NotaCredito || r.Totale < 0 ? NotaDiCredito : r.Totale == 0 || r.Pagato <= 0 ? ImportoZero : r.Modo == "OMAGGIO" ? Omaggio : null;

        // 1° passaggio: abbinamenti sicuri (id, numero completo, numero + data + totale)
        var abbinate = new Dictionary<Riga, (Fattura? f, string? metodo, int candidati)>();
        foreach (var r in righe.Where(r => Esclusa(r) is null)) abbinate[r] = Cerca(r);

        // il sezionale del file corrisponde al registro IVA di Previsio più frequente fra gli abbinamenti sicuri
        // (es. «Principale» → VCR, numeri «123/C»); con questo si abbinano per numero e anno anche le fatture
        // con data o totale diversi, segnalando la differenza nelle note
        var registroDi = abbinate.Where(a => a.Value.f?.registro is not null).GroupBy(a => a.Key.Sezionale)
            .ToDictionary(g => g.Key, g => g.GroupBy(a => a.Value.f!.registro!).MaxBy(x => x.Count())!.Key);
        var perRegistroNumero = fatture.Where(f => f.numero is not null && f.registro is not null).ToLookup(f => (f.registro!, f.anno, f.numero!.Value));
        foreach (var r in abbinate.Keys.ToList())
        {
            if (abbinate[r].f is not null || r.Numero is not int num || !registroDi.TryGetValue(r.Sezionale, out var reg)) continue;
            var c = perRegistroNumero[(reg, r.Data.Year, num)].ToList();
            if (c.Count == 1) abbinate[r] = (c[0], "numero e sezionale", 1);
        }

        foreach (var r in righe)
        {
            if (Esclusa(r) is { } esclusa)
            {
                esiti.Add(new(r, esclusa, null, null, 0, null, esclusa == NotaDiCredito ? "le note di credito non si incassano" : esclusa == Omaggio ? "omaggio: non è un incasso" : ""));
                continue;
            }
            var (f, metodo, candidati) = abbinate[r];
            if (f is null) { esiti.Add(new(r, candidati > 1 ? Ambigua : NonTrovata, null, null, 0, null, candidati > 1 ? $"{candidati} fatture con stesso numero e data" : "")); continue; }

            var note = new List<string>();
            if (giaUsate.TryGetValue(f.id, out var altra)) note.Add($"fattura già abbinata alla riga {altra} del file");
            else giaUsate[f.id] = r.NumeroRiga;
            if (!Uguali(f.totale, r.Totale)) note.Add($"totale diverso: Previsio {f.totale:N2}, file {r.Totale:N2}");
            if (f.data.Date != r.Data.Date) note.Add($"data diversa: Previsio {f.data:dd/MM/yyyy}, file {r.Data:dd/MM/yyyy}");
            if (Pi(f.partitaIVA) is { Length: > 0 } pf && Pi(r.PartitaIva) is { Length: > 0 } pr && pf != pr) note.Add($"P.IVA diversa: Previsio {f.partitaIVA}, file {r.PartitaIva}");
            if (f.tipoDocumento == "TD04") note.Add("in Previsio è una nota di credito");
            Classifica(r, f, metodo, note);
        }
        return esiti;

        (Fattura? f, string? metodo, int candidati) Cerca(Riga r)
        {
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
            return (f, metodo, candidati);
        }

        void Classifica(Riga r, Fattura f, string? metodo, List<string> note)
        {
            var sc = scadenzePerDoc[(Normalizza(f.numeroCompleto), f.data.Date)].ToList();
            var statoSc = sc.Count == 0 ? null : sc.All(s => s.stato == "S") ? "saldata" : sc.Any(s => s.stato != "A") ? "parziale" : "aperta";
            var residuoSc = sc.Sum(s => s.residuo);

            string stato;
            // già incassata solo se lo dice Previsio: scadenze saldate o incasso già registrato da questo import (berp.IncassiImportati).
            // Il campo «incasso» delle fatture importate dal CRM non è un incasso registrato in Previsio: non conta.
            if (statoSc == "saldata" || f.importata) stato = GiaIncassata;
            else if (r.DataPagamento is null) stato = SenzaData;
            else if (r.DataPagamento.Value.Date < f.data.Date) stato = PagataPrima;
            else if (r.Pagato > r.Totale + 0.01m) stato = OltreTotale;
            else if (r.Parziale || r.Residuo > 0.01m) stato = DaRegistrareParziale;
            else stato = DaRegistrare;
            if (stato.StartsWith("da registrare") && sc.Count > 0 && r.Pagato > residuoSc + 0.01m) note.Add($"pagato {r.Pagato:N2} oltre il residuo della scadenza {residuoSc:N2}");

            // banca: quella della riga (IBAN, poi nome); se manca, la predefinita, ma mai per PayPal, carta, contanti e omaggi
            Banca? banca = null;
            if (stato.StartsWith("da registrare"))
            {
                if (r.Iban.Length > 0 || r.Banca.Length > 0)
                {
                    banca = perIban.GetValueOrDefault(Iban(r.Iban)) ?? perNome.GetValueOrDefault(r.Banca.Trim().ToUpperInvariant());
                    if (banca is null) { stato = BancaSconosciuta; note.Add($"banca del file: {r.Banca} {r.Iban}".Trim()); }
                }
                else if (r.Modo == "CARTA" && carte is not null) { banca = carte; note.Add("pagamento con carta (--banca-carte)"); }
                else if (r.Modo is "PAYPAL" or "CONTANTI" && cassa is not null) { banca = cassa; note.Add($"{(r.Modo == "PAYPAL" ? "PayPal" : "contanti")} in cassa (--conto-cassa)"); }
                else if (ModiSenzaBanca.Contains(r.Modo)) stato = SenzaBancaAltroModo;
                else if (predefinita is not null) { banca = predefinita; note.Add("banca predefinita (--banca)"); }
                else stato = SenzaBanca;
                if (banca is not null && (banca.contoId is null || !banca.attivo)) stato = BancaSenzaConto;
            }
            esiti.Add(new(r, stato, metodo, f, sc.Count, statoSc, string.Join(" · ", note), banca));
        }
    }

    /// <summary>Simulazione: legge file e database, scrive il report CSV e stampa il riepilogo. Non scrive nulla nel database.</summary>
    public static async Task<int> SimulaAsync(Db db, string file, string report, string? banca, string? bancaCarte = null, string? contoCassa = null, Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        if (!File.Exists(file)) throw new FileNotFoundException($"File non trovato: {file}");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
        using var sr = new StreamReader(file, Encoding.UTF8);
        int n;
        await using (var w = new StreamWriter(report, false, new UTF8Encoding(true)))
            n = await SimulaAsync(db, sr, w, banca, bancaCarte, contoCassa, log);
        log($"Report riga per riga: {Path.GetFullPath(report)}");
        return n;
    }

    /// <summary>Simulazione da un testo CSV già aperto (riga di comando o pagina «Incassi da CSV»): report in <paramref name="report"/>.</summary>
    public static async Task<int> SimulaAsync(Db db, TextReader csv, TextWriter report, string? banca, string? bancaCarte, string? contoCassa, Action<string> log,
        Dictionary<string, decimal>? quote = null)
    {
        var errori = new List<string>();
        var righe = Leggi(csv, errori);
        log($"File: {righe.Count:N0} righe lette, {errori.Count} non leggibili");
        foreach (var e in errori.Take(20)) log($"  {e}");
        if (righe.Count == 0) return 0;
        var esiti = await AnalizzaAsync(db, righe, banca, bancaCarte, contoCassa, log);
        await ScriviReportAsync(esiti, report);
        if (quote is not null) foreach (var (k, v) in QuotePerMese(esiti)) quote[k] = v;
        log("");
        log("SIMULAZIONE: nel database non è stato scritto nulla.");
        return esiti.Count(e => e.Stato.StartsWith("da registrare"));
    }

    /// <summary>Legge dal database fatture, scadenze, banche e incassi già importati, abbina le righe e scrive il riepilogo nel log.</summary>
    public static async Task<List<Esito>> AnalizzaAsync(Db db, List<Riga> righe, string? banca, string? bancaCarte, string? contoCassa, Action<string> log)
    {
        var dal = righe.Min(r => r.Data).Date; var al = righe.Max(r => r.Data).Date;
        await using var c = await db.ApriAsync();
        var fatture = (await c.QueryAsync<Fattura>(@"
            SELECT f.id, CAST(f.anno AS INT) AS anno, f.numero, f.numeroCompleto, f.data, f.tipoDocumento, f.partitaIVA, f.totale, f.incasso, f.movimentoId, f.origine,
                   r.sezionale, r.codice AS registro,
                   CAST(CASE WHEN EXISTS (SELECT 1 FROM berp.IncassiImportati i WHERE i.fatturaId = f.id) THEN 1 ELSE 0 END AS BIT) AS importata,
                   f.anagraficaId, f.ragioneSociale
            FROM berp.FattureAttive f LEFT JOIN berp.RegistriIva r ON r.id = f.registroIVAId
            WHERE f.riepilogo = 0 AND f.data BETWEEN @dal AND @al", new { dal, al }, commandTimeout: 300)).ToList();
        var scadenze = (await c.QueryAsync<Scadenza>(@"
            SELECT id, numeroDocumento, dataDocumento, importo, residuo, stato FROM berp.Scadenze
            WHERE tipo = 'C' AND dataDocumento BETWEEN @dal AND @al", new { dal, al }, commandTimeout: 300)).ToList();
        var banche = (await c.QueryAsync<Banca>(
            "SELECT id, codice, descrizione, iban, contoId, attivo FROM berp.Banche ORDER BY id")).ToList();
        var registri = (await c.QueryAsync<(int id, string codice, string descrizione, string tipo, string sezionale)>(
            "SELECT id, codice, descrizione, tipo, sezionale FROM berp.RegistriIva WHERE tipo = 'V' ORDER BY id")).ToList();

        // banca predefinita per le righe senza banca: id, codice o IBAN di berp.Banche
        Banca? Trova(string? x, string opzione) => x is null ? null : banche.FirstOrDefault(b => b.id.ToString() == x.Trim()
            || b.codice.Equals(x.Trim(), StringComparison.OrdinalIgnoreCase)
            || (b.iban ?? "").Replace(" ", "").Equals(x.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"{opzione} «{x}»: banca non trovata in Previsio.");
        var scelta = Trova(banca, "--banca");
        var perCarte = Trova(bancaCarte, "--banca-carte");
        // cassa: un conto del piano dei conti (id o codice), trattato come una «banca» senza IBAN
        Banca? cassa = null;
        if (contoCassa is not null)
        {
            var k = await c.QueryFirstOrDefaultAsync<(int id, string codice, string descrizione, bool movimentabile, bool attivo)>(
                "SELECT id, codice, descrizione, movimentabile, attivo FROM berp.Conti WHERE codice = @x OR CAST(id AS VARCHAR(20)) = @x", new { x = contoCassa.Trim() });
            if (k.codice is null) throw new ArgumentException($"--conto-cassa «{contoCassa}»: conto non trovato nel piano dei conti.");
            if (!k.movimentabile || !k.attivo) throw new ArgumentException($"--conto-cassa: il conto {k.codice} {k.descrizione} non è movimentabile o non è attivo.");
            cassa = new Banca(-k.id, k.codice, k.descrizione, null, k.id, true);
        }
        log(cassa is null ? "PayPal e contanti: nessun conto di cassa (restano da decidere)" : $"PayPal e contanti senza banca: in cassa, conto {cassa.codice} · {cassa.descrizione}");
        log(perCarte is null ? "Pagamenti con carta: nessuna banca (restano da decidere)" : $"Pagamenti con carta senza banca: {perCarte.codice} · {perCarte.descrizione} {perCarte.iban}");
        log(scelta is null ? "Banca predefinita: nessuna (le righe senza banca restano da decidere)" : $"Banca predefinita per le righe senza banca: {scelta.codice} · {scelta.descrizione} {scelta.iban}");

        log($"Previsio: {fatture.Count:N0} fatture attive dal {dal:dd/MM/yyyy} al {al:dd/MM/yyyy} " +
            $"({fatture.Count(f => f.movimentoId is not null):N0} con registrazione propria in prima nota, {fatture.Count(f => f.importata):N0} già incassate da questo import), {scadenze.Count:N0} scadenze clienti");
        foreach (var g in fatture.GroupBy(f => f.registro ?? "(senza registro)").OrderBy(g => g.Key))
            log($"  registro {g.Key}: {g.Count():N0} fatture, numeri da «{g.MinBy(f => f.data)!.numeroCompleto}» a «{g.MaxBy(f => f.data)!.numeroCompleto}»");

        // incassi già presenti in prima nota (per esempio quelli caricati dal vecchio BERP): se ci sono, l'import li raddoppierebbe
        var gia = await PrecedentiAsync(db, dal, DateTime.Today);
        log("");
        if (gia is null) log("ATTENZIONE: manca il conto Clienti in Impostazioni › Parametri: la registrazione non si potrà fare.");
        else if (gia.Count == 0) log($"Prima nota dal {dal:dd/MM/yyyy}: nessun incasso già registrato (Banca/Cassa in dare, Clienti in avere) fuori da questo import.");
        else
        {
            log($"Prima nota dal {dal:dd/MM/yyyy}: INCASSI GIÀ REGISTRATI fuori da questo import (Banca/Cassa in dare, Clienti in avere): l'import li raddoppierebbe.");
            log("Si possono stornare dalla pagina «Incassi da CSV» prima di registrare.");
            foreach (var g in gia.GroupBy(p => (p.causale, p.origine)).OrderByDescending(g => g.Sum(p => p.importo)))
                log($"  causale {g.Key.causale,-5} origine {g.Key.origine ?? "-",-6} {g.Count(),7:N0} registrazioni {g.Sum(p => p.importo),18:N2}");
        }

        var esiti = Abbina(righe, fatture, scadenze, banche, scelta, perCarte, cassa);

        if (gia is { Count: > 0 } && await PrecedentiConBancheAsync(db, dal, DateTime.Today) is { } conBanche)
        {
            // storno limitato: per banca e mese solo quanto rimette il CSV; il resto (fatture di altri anni, righe escluse) resta
            var piano = Pianifica(conBanche, QuotePerMese(esiti));
            log("");
            log("Storno limitato a quanto rimette il CSV (per banca/cassa e mese): il resto resta in prima nota");
            log($"  {"mese",-8} {"incassi già registrati",22} {"da stornare",18} {"restano",18}");
            foreach (var g in piano.GroupBy(x => x.Precedente.dataRegistrazione.ToString("yyyy-MM")).OrderBy(g => g.Key))
                log($"  {g.Key,-8} {g.Sum(x => x.Precedente.importo),22:N2} {g.Sum(x => x.Importo),18:N2} {g.Sum(x => x.Precedente.importo - x.Importo),18:N2}");
            log($"  {"totale",-8} {piano.Sum(x => x.Precedente.importo),22:N2} {piano.Sum(x => x.Importo),18:N2} {piano.Sum(x => x.Precedente.importo - x.Importo),18:N2}");

            // per banca/cassa: quanto il CSV mette in più di quanto si storna (= di quanto sale il saldo rispetto al vecchio BERP)
            var nomi = banche.Where(b => b.contoId is not null).GroupBy(b => b.contoId!.Value).ToDictionary(g => g.Key, g => $"{g.First().codice} {g.First().descrizione}");
            if (cassa?.contoId is { } kc) nomi[kc] = $"{cassa.codice} {cassa.descrizione}";
            var csvConto = esiti.Where(e => e.Stato.StartsWith("da registrare") && e.Banca?.contoId is not null)
                .GroupBy(e => e.Banca!.contoId!.Value).ToDictionary(g => g.Key, g => g.Sum(e => e.Riga.Pagato));
            var giaConto = conBanche.Where(x => x.banche.Count > 0).GroupBy(x => x.banche[0].contoId).ToDictionary(g => g.Key, g => g.Sum(x => x.p.importo));
            var stoConto = piano.SelectMany(x => x.Banche).GroupBy(b => b.contoId).ToDictionary(g => g.Key, g => g.Sum(b => b.dare));
            log("");
            log("Per banca/cassa: il CSV registra, si storna, il saldo sale di (CSV meno storno)");
            log($"  {"banca/cassa",-40} {"CSV da registrare",18} {"vecchio BERP",15} {"da stornare",15} {"saldo sale di",15}");
            foreach (var k in csvConto.Keys.Union(giaConto.Keys).OrderByDescending(k => csvConto.GetValueOrDefault(k) - stoConto.GetValueOrDefault(k)))
            {
                var nome = nomi.GetValueOrDefault(k) ?? $"conto id {k}";
                if (nome.Length > 40) nome = nome[..40];
                log($"  {nome,-40} {csvConto.GetValueOrDefault(k),18:N2} {giaConto.GetValueOrDefault(k),15:N2} {stoConto.GetValueOrDefault(k),15:N2} {csvConto.GetValueOrDefault(k) - stoConto.GetValueOrDefault(k),15:N2}");
            }
        }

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
            $"{daReg.Count(e => e.Scadenze > 0):N0} hanno una scadenza in Previsio");
        foreach (var m in daReg.GroupBy(e => e.Riga.DataPagamento!.Value.ToString("yyyy-MM")).OrderBy(g => g.Key))
            log($"  pagamenti {m.Key}: {m.Count(),7:N0} {m.Sum(e => e.Riga.Pagato),18:N2}");
        foreach (var (testo, quante) in new[] { ("totale diverso", "totale diverso"), ("data diversa", "data diversa"), ("P.IVA diversa", "P.IVA diversa"), ("abbinata due volte", "già abbinata alla riga") }
                     .Select(t => (t.Item1, esiti.Count(e => e.Note.Contains(t.Item2)))).Where(t => t.Item2 > 0))
            log($"Avviso «{testo}»: {quante:N0} righe abbinate (vedi la colonna «note» del report)");

        log("");
        log("Incassi da registrare per banca:");
        foreach (var g in daReg.GroupBy(e => e.Banca!.id).OrderByDescending(g => g.Count()))
            log($"  {g.First().Banca!.codice,-10} {g.First().Banca!.descrizione,-35} {g.Count(),7:N0} {g.Sum(e => e.Riga.Pagato),18:N2}");
        var ignote = esiti.Where(e => e.Stato == BancaSconosciuta).GroupBy(e => (e.Riga.Banca, e.Riga.Iban)).ToList();
        if (ignote.Count > 0)
        {
            log("Banche del file che non ci sono in Previsio (aggiungi l'IBAN alla banca giusta in Tabelle › Banche):");
            foreach (var g in ignote.OrderByDescending(g => g.Count())) log($"  {g.Key.Banca} {g.Key.Iban}: {g.Count():N0} incassi, {g.Sum(e => e.Riga.Pagato):N2}");
        }
        var senzaConto = esiti.Where(e => e.Stato == BancaSenzaConto).GroupBy(e => e.Banca!.id).ToList();
        foreach (var g in senzaConto) log($"Banca {g.First().Banca!.descrizione}: manca il conto contabile o non è attiva ({g.Count():N0} incassi)");
        log("Banche in Previsio:");
        foreach (var b in banche) log($"  {b.id,3} {b.codice,-10} {b.descrizione} {b.iban}{(b.contoId is null ? " · senza conto contabile" : "")}{(b.attivo ? "" : " · non attiva")}");
        log("Registri IVA vendite: " + string.Join(", ", registri.Select(r => $"{r.codice} (sezionale «{r.sezionale}»)")));
        return esiti;
    }

    /// <summary>Una registrazione di incasso già in prima nota, fuori da questo import.</summary>
    public sealed record Precedente(int id, int numeroRegistrazione, DateTime dataRegistrazione, string causale, string? origine, string? descrizione, decimal importo);

    /// <summary>
    /// Incassi già in prima nota nel periodo e non fatti da questo import: registrazioni senza IVA con il conto Clienti in avere
    /// e un conto di banca o di cassa (Banche.contoId, o conti di tipo B/K) in dare. Esclusi gli storni e le registrazioni già stornate.
    /// Null se manca il conto Clienti nei parametri.
    /// </summary>
    public static async Task<List<Precedente>?> PrecedentiAsync(Db db, DateTime dal, DateTime al)
    {
        await using var c = await db.ApriAsync();
        var parametri = await c.ExecuteScalarAsync<string?>("SELECT dati FROM berp.Parametri WHERE id = 1");
        int? clientiId = null;
        if (parametri is not null)
            using (var d = System.Text.Json.JsonDocument.Parse(parametri))
                if (d.RootElement.TryGetProperty("contoClientiId", out var v) && v.TryGetInt32(out var x)) clientiId = x;
        var clienti = clientiId is null ? null : await c.ExecuteScalarAsync<string?>("SELECT codice FROM berp.Conti WHERE id = @clientiId", new { clientiId });
        if (clienti is null) return null;
        return (await c.QueryAsync<Precedente>(@"
            SELECT m.id, m.numeroRegistrazione, m.dataRegistrazione, m.causaleCodice AS causale, m.origine, m.descrizione,
                   CAST(SUM(CASE WHEN r.conto = @clienti THEN r.avere ELSE 0 END) AS DECIMAL(15,2)) AS importo
            FROM berp.Movimenti m JOIN berp.MovimentiRighe r ON r.movimentoId = m.id
            WHERE m.dataRegistrazione BETWEEN @dal AND @al
              AND m.descrizione NOT LIKE N'Storno reg.%'
              AND NOT EXISTS (SELECT 1 FROM berp.MovimentiIva i WHERE i.movimentoId = m.id)
              AND NOT EXISTS (SELECT 1 FROM berp.IncassiImportati x WHERE x.movimentoId = m.id)
              AND EXISTS (SELECT 1 FROM berp.MovimentiRighe rc WHERE rc.movimentoId = m.id AND rc.conto = @clienti AND rc.avere > 0)
              AND EXISTS (SELECT 1 FROM berp.MovimentiRighe rb JOIN berp.Conti k ON k.codice = rb.conto WHERE rb.movimentoId = m.id AND rb.dare > 0
                          AND (k.tipo IN ('B', 'K') OR k.id IN (SELECT contoId FROM berp.Banche WHERE contoId IS NOT NULL)))
              AND NOT EXISTS (SELECT 1 FROM berp.Movimenti s WHERE s.descrizione LIKE N'Storno reg. n. ' + CAST(m.numeroRegistrazione AS NVARCHAR(20))
                              + N' del ' + CONVERT(NVARCHAR(10), m.dataRegistrazione, 103) + N'%')
            GROUP BY m.id, m.numeroRegistrazione, m.dataRegistrazione, m.causaleCodice, m.origine, m.descrizione
            ORDER BY m.dataRegistrazione, m.numeroRegistrazione", new { dal, al, clienti }, commandTimeout: 300)).ToList();
    }

    /// <summary>Chiave conto contabile e mese (es. "12|2026-01") per confrontare incassi del CSV e registrazioni precedenti.</summary>
    public static string ChiaveMese(int contoId, DateTime data) => $"{contoId}|{data:yyyy-MM}";

    /// <summary>Importo «da registrare» del CSV per conto di banca/cassa e mese di pagamento.</summary>
    public static Dictionary<string, decimal> QuotePerMese(IEnumerable<Esito> esiti) => esiti
        .Where(e => e.Stato.StartsWith("da registrare") && e.Banca?.contoId is not null && e.Riga.DataPagamento is not null)
        .GroupBy(e => ChiaveMese(e.Banca!.contoId!.Value, e.Riga.DataPagamento!.Value))
        .ToDictionary(g => g.Key, g => Math.Round(g.Sum(e => e.Riga.Pagato), 2));

    /// <summary>Conto di banca/cassa in dare di una registrazione precedente, con l'importo.</summary>
    public sealed record BancaInDare(int contoId, decimal dare);
    /// <summary>Quanto stornare di una registrazione precedente e su quali conti di banca/cassa.</summary>
    public sealed record StornoPianificato(Precedente Precedente, decimal Importo, List<BancaInDare> Banche);

    /// <summary>
    /// Storno limitato a quanto rimette il CSV: per ogni conto di banca/cassa e mese si storna al massimo l'importo «da registrare»
    /// del CSV in quel conto e mese, consumato in ordine di data. Il resto (incassi di fatture di altri anni, righe senza banca o senza data)
    /// resta in prima nota. Puro, senza database.
    /// </summary>
    /// <remarks>Con <paramref name="quote"/> null lo storno è totale: tutta la parte incassi clienti di ogni registrazione.</remarks>
    public static List<StornoPianificato> Pianifica(IEnumerable<(Precedente p, List<BancaInDare> banche)> precedenti, IReadOnlyDictionary<string, decimal>? quote)
    {
        var totale = quote is null;
        var resto = new Dictionary<string, decimal>(quote ?? new Dictionary<string, decimal>());
        var piano = new List<StornoPianificato>();
        foreach (var (p, banche) in precedenti.OrderBy(x => x.p.dataRegistrazione).ThenBy(x => x.p.numeroRegistrazione))
        {
            var daFare = p.importo; var usate = new List<BancaInDare>();
            foreach (var b in banche)
            {
                if (daFare <= 0) break;
                var k = ChiaveMese(b.contoId, p.dataRegistrazione);
                var x = Math.Min(daFare, b.dare);
                if (!totale) x = Math.Min(x, resto.GetValueOrDefault(k));
                if (x <= 0) continue;
                if (!totale) resto[k] = Math.Round(resto[k] - x, 2);
                daFare = Math.Round(daFare - x, 2);
                usate.Add(new(b.contoId, Math.Round(x, 2)));
            }
            piano.Add(new(p, Math.Round(usate.Sum(b => b.dare), 2), usate));
        }
        return piano;
    }

    /// <summary>Registrazioni precedenti con i conti di banca/cassa in dare, per <see cref="Pianifica"/>.</summary>
    public static async Task<List<(Precedente p, List<BancaInDare> banche)>?> PrecedentiConBancheAsync(Db db, DateTime dal, DateTime al)
    {
        var lista = await PrecedentiAsync(db, dal, al);
        if (lista is null) return null;
        await using var c = await db.ApriAsync();
        var righe = new List<(int movimentoId, int contoId, decimal dare)>();
        foreach (var pezzo in lista.Select(p => p.id).Chunk(1000))
            righe.AddRange(await c.QueryAsync<(int, int, decimal)>(@"
                SELECT r.movimentoId, k.id, CAST(SUM(r.dare) AS DECIMAL(15,2))
                FROM berp.MovimentiRighe r JOIN berp.Conti k ON k.codice = r.conto
                WHERE r.movimentoId IN @pezzo AND r.dare > 0
                  AND (k.tipo IN ('B', 'K') OR k.id IN (SELECT contoId FROM berp.Banche WHERE contoId IS NOT NULL))
                GROUP BY r.movimentoId, k.id", new { pezzo }));
        var perMov = righe.ToLookup(r => r.movimentoId);
        return lista.Select(p => (p, perMov[p.id].Select(r => new BancaInDare(r.contoId, r.dare)).ToList())).ToList();
    }

    public static async Task ScriviReportAsync(List<Esito> esiti, TextWriter w)
    {
        await w.WriteLineAsync("esito;abbinata per;riga file;id gestionale;sezionale;numero;data fattura;cliente;partita IVA;totale;pagato;residuo;data pagamento;" +
            "id Previsio;numero Previsio;registro Previsio;totale Previsio;incasso (CRM);scadenze Previsio;stato scadenze;banca Previsio;modo pagamento;banca file;note");
        foreach (var e in esiti)
        {
            var r = e.Riga; var f = e.Fattura;
            string[] v = [e.Stato, e.Metodo ?? "", r.NumeroRiga.ToString(), r.IdSorgente, r.Sezionale, r.NumeroCompleto, r.Data.ToString("dd/MM/yyyy"), r.Cliente, r.PartitaIva,
                r.Totale.ToString("0.00", It), r.Pagato.ToString("0.00", It), r.Residuo.ToString("0.00", It), r.DataPagamento?.ToString("dd/MM/yyyy") ?? "",
                f?.id.ToString() ?? "", f?.numeroCompleto ?? "", f?.registro ?? "", f?.totale.ToString("0.00", It) ?? "", f?.incasso ?? "", e.Scadenze.ToString(), e.StatoScadenze ?? "",
                e.Banca?.codice ?? "", r.Modo, $"{r.Banca} {r.Iban}".Trim(), e.Note];
            await w.WriteLineAsync(string.Join(";", v.Select(x => x.Replace(';', ',').Replace('\n', ' ').Replace('\r', ' '))));
        }
        await w.FlushAsync();
    }
}
