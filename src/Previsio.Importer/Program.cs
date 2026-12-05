using Microsoft.Extensions.Configuration;
using Previsio.Core.Berp;
using Previsio.Core.Data;
using Previsio.Importer;

// Importatore Previsio: crea le tabelle, carica i dati e gestisce utenti e backup.
// Uso: Previsio.Importer <comando> [--opzione valore]
//   backup      backup COPY_ONLY del database (e di altri)    [--cartella C:\Previsio\backup] [--altri Tariffe]
//   db-init     crea database e tabelle mancanti (mai DROP)   [--utente-web "IIS APPPOOL\Previsio"]
//   utente      crea/aggiorna un utente                        --username x --ruolo ADMIN|CONTABILE|LETTURA [--nome N] [--email E] | --disattiva | --elenco
//   berp-dati   carica i dati estratti da BERP (tabelle vuote) --cartella percorso [--simulazione]
//   ifm-copia   copia lo schema ifm da un altro database        --da "connection string" [--simulazione]
//   ifm-dati    dati di base del cruscotto IFM dai CSV         --cartella percorso [--tabelle fidi,voci] [--solo-vuote]
//   incassi     incassi delle fatture attive da CSV: per ora solo simulazione  --file percorso --simulazione [--banca id|codice|IBAN per le righe senza banca] [--banca-carte … per le carte] [--conto-cassa codice per PayPal e contanti] [--report percorso]
//   news        aggiorna le news fiscali dai feed (ogni notte)  [--origine notte]
//   prospetto-dati  voci del prospetto finanziario da prospetto-dati.json  --file percorso [--simulazione]
var baseDir = AppContext.BaseDirectory;
var config = new ConfigurationBuilder()
    .SetBasePath(baseDir)
    .AddJsonFile("appsettings.json", optional: true)
    .AddJsonFile(@"C:\Previsio\config\appsettings.Production.json", optional: true)
    .AddJsonFile("appsettings.local.json", optional: true)
    .AddEnvironmentVariables("PREVISIO_")
    .Build();

var opz = Opzioni.Parse(args);
if (opz.Comando is null or "aiuto" or "help" or "--help")
{
    Console.WriteLine("""
        Comandi: backup | db-init | utente | berp-dati | ifm-copia | ifm-dati | incassi | news | prospetto-dati
        Ordine consigliato per la prima installazione:
          Previsio.Importer backup --altri Tariffe
          Previsio.Importer db-init --utente-web "IIS APPPOOL\Previsio"
          Previsio.Importer utente --username paolo --ruolo ADMIN
          Previsio.Importer berp-dati --cartella C:\Previsio\config\berp-dati --simulazione
          Previsio.Importer berp-dati --cartella C:\Previsio\config\berp-dati
          Previsio.Importer ifm-copia --da "Server=.;Database=Tariffe;Trusted_Connection=True;TrustServerCertificate=True"
        """);
    return opz.Comando is null ? 1 : 0;
}

var conn = config.GetConnectionString("Previsio") ?? throw new InvalidOperationException("Manca ConnectionStrings:Previsio (C:\\Previsio\\config\\appsettings.Production.json o PREVISIO_ConnectionStrings__Previsio)");
var db = new Db(conn);
string Percorso(string? v, string predefinito) { v ??= predefinito; return Path.IsPathRooted(v) ? v : Path.Combine(baseDir, v); }

try
{
    var n = opz.Comando switch
    {
        "backup" => await Backup.EseguiAsync(conn, Percorso(opz.Get("cartella") ?? config["Importer:CartellaBackup"], @"C:\Previsio\backup"), opz.Get("altri")),
        "db-init" => await DbInit.EseguiAsync(conn, Percorso(config["Importer:CartellaSql"], "database"), opz.Get("utente-web")),
        "utente" => await Utenti.EseguiAsync(db, opz),
        "berp-dati" => await new CaricaDatiBerp(db, opz.Get("cartella") ?? throw new ArgumentException("Indica --cartella")).EseguiAsync(opz.Has("simulazione")),
        "ifm-copia" => await CopiaSchema.EseguiAsync(conn, opz.Get("da") ?? config.GetConnectionString("Origine"), "ifm", opz.Has("simulazione")),
        "ifm-dati" => await IfmDati.EseguiAsync(db, opz.Get("cartella"), opz.Get("tabelle"), opz.Has("solo-vuote")),
        "incassi" => opz.Has("simulazione")
            ? await IncassiFatture.SimulaAsync(db, opz.Get("file") ?? throw new ArgumentException("Indica --file"),
                opz.Get("report") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(opz.Get("file")!))!, $"incassi_simulazione_{DateTime.Now:yyyyMMdd_HHmm}.csv"), opz.Get("banca"), opz.Get("banca-carte"), opz.Get("conto-cassa"))
            : throw new ArgumentException("Per ora c'è solo la simulazione: aggiungi --simulazione. La registrazione in prima nota arriverà dopo l'OK sul report."),
        "news" => (await Previsio.Core.News.AggiornaNews.EseguiAsync(db, opz.Get("origine") ?? "notte", Console.WriteLine)).Nuove,
        "prospetto-dati" => await ProspettoDati(opz.Get("file") ?? throw new ArgumentException("Indica --file"), opz.Has("simulazione")),
        _ => throw new ArgumentException($"Comando sconosciuto: {opz.Comando}")
    };
    Console.WriteLine($"Fatto ({opz.Comando}): {n}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ERRORE ({opz.Comando}): {ex.Message}");
    return 2;
}

// voci del prospetto finanziario: con --simulazione controlla solo il file
async Task<int> ProspettoDati(string file, bool simulazione)
{
    var f = Previsio.Core.Prospetto.ProspettoFinanziario.LeggiFile(await File.ReadAllTextAsync(file));
    var err = Previsio.Core.Prospetto.ProspettoFinanziario.ControllaFile(f);
    foreach (var e in err) Console.WriteLine("  " + e);
    if (err.Count > 0) throw new InvalidDataException($"{err.Count} errori nel file");
    Console.WriteLine($"{f.voci!.Count} voci, {f.importiFissi?.Count ?? 0} importi fissi, cassa iniziale {f.cassaIniziale?.ToString() ?? "-"}");
    return simulazione ? 0 : await Previsio.Core.Prospetto.ProspettoFinanziario.CaricaFileAsync(db, f, Environment.UserName);
}
