using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Ifm;

/// <summary>
/// Cruscotto IFM, dati di base (prima nei file IFM/data/*.csv): una tabella SQL nello schema <c>ifm</c> per ogni
/// tabella del cruscotto, con le colonne chiamate come nel cruscotto (IFM/SCHEMA.md, IFM/assets/data.js).
/// Si caricano con l'importatore (<c>ifm-dati --cartella</c>) e il sito le serve su /admin/api/ifm/dati/{tabella}
/// solo con l'accesso del back office.
/// </summary>
public enum TipoColonnaIfm { Testo, Numero, Data, Mese }

public sealed record ColonnaIfm(string Nome, TipoColonnaIfm Tipo);

/// <param name="Nome">Nome della tabella nel cruscotto (es. costi_mensili), uguale al nome del file CSV.</param>
/// <param name="TabellaSql">Tabella SQL (es. ifm.CostiMensili).</param>
/// <param name="Chiave">Colonna che deve essere univoca e sempre valorizzata, se c'è.</param>
public sealed record TabellaIfm(string Nome, string TabellaSql, IReadOnlyList<ColonnaIfm> Colonne, string? Chiave = null);

public sealed record CaricamentoIfm
{
    public string Tabella { get; init; } = "";
    public int Righe { get; init; }
    public string? Origine { get; init; }
    public string? CaricatiDa { get; init; }
    public DateTime CaricatiIl { get; init; }
}

public static class SchemaDatiIfm
{
    private static ColonnaIfm T(string n) => new(n, TipoColonnaIfm.Testo);
    private static ColonnaIfm N(string n) => new(n, TipoColonnaIfm.Numero);
    private static ColonnaIfm D(string n) => new(n, TipoColonnaIfm.Data);
    private static ColonnaIfm M(string n) => new(n, TipoColonnaIfm.Mese);

    /// <summary>
    /// Le 17 tabelle con i dati del file Excel. Le operazioni pianificate non ci sono: stanno già in
    /// ifm.OperazioniPianificate. Deve restare allineato a IFM/assets/data.js (lo controlla una verifica).
    /// </summary>
    public static IReadOnlyList<TabellaIfm> Tabelle { get; } =
    [
        new("voci", "ifm.Voci", [T("voce"), T("tipo"), T("macrocategoria"), T("core"), T("in_valore_aggiunto"), N("aliquota_iva"), N("quota_iva_recuperabile"), T("personale"), T("regola"), N("base_nov26"), N("parametro"), N("minimo")], "voce"),
        new("costi_mensili", "ifm.CostiMensili", [M("mese"), T("voce"), N("importo")]),
        new("entrate_mensili", "ifm.EntrateMensili", [M("mese"), T("voce"), N("importo")]),
        new("debito_mensile", "ifm.DebitoMensile", [M("mese"), N("debito_ml"), N("utilizzo_castelletti"), N("servizio_debito")]),
        new("finanziamenti", "ifm.Finanziamenti", [T("id"), T("banca"), T("contratto"), D("data_stipula"), N("importo"), N("tasso_annuo"), T("indicizzazione"), T("tipo_tasso"), T("n_rate"), N("periodicita_rata_in_mesi"), T("scadenza_rata"), T("natura"), N("debito_residuo"), D("data_residuo"), T("fine_mutuo")], "id"),
        new("rate_finanziamenti", "ifm.RateFinanziamenti", [M("mese"), T("id_finanziamento"), N("rata"), N("quota_interessi"), N("quota_capitale")]),
        new("fidi", "ifm.Fidi", [T("categoria"), T("forma_tecnica"), T("banca"), N("accordato"), N("utilizzato"), T("garanzia"), N("importo_garanzia")]),
        new("erario_debito_2026", "ifm.ErarioDebito2026", [T("componente"), T("periodo"), N("importo"), T("stato")]),
        new("parametri", "ifm.Parametri", [T("chiave"), T("valore"), T("descrizione")], "chiave"),
        new("parametri_annui", "ifm.ParametriAnnui", [N("anno"), N("aliquota_fiscale"), N("credito_rs"), N("f24_figurativo_personale"), N("interessi_mutui"), N("interessi_leasing"), N("interessi_deducibili_extra"), N("quota_saldo_corrente_iva")], "anno"),
        new("strategia_piano", "ifm.StrategiaPiano", [N("anno"), N("liquidita_esercizio"), N("cuscinetto_minimo"), N("rimborso_tributario"), N("rimborso_bancario"), N("rateizzazioni_incluse"), N("rate_ml_ordinarie"), T("azione")], "anno"),
        new("strategia_voci", "ifm.StrategiaVoci", [N("anno"), T("voce"), N("importo"), T("natura")]),
        new("tesoreria_giornaliera", "ifm.TesoreriaGiornaliera", [D("data"), T("sezione"), T("voce"), N("importo")]),
        new("tesoreria_righe", "ifm.TesoreriaRighe", [T("codice"), T("etichetta"), T("sezione"), T("banca"), T("anticipo"), N("ordine")], "codice"),
        new("tesoreria_previsione", "ifm.TesoreriaPrevisione", [D("data"), T("codice"), N("importo")]),
        new("fornitori", "ifm.Fornitori", [T("ragione_sociale"), T("codice"), N("saldo"), N("saldo_rettificato"), N("saldo_prospettico"), N("pagamenti_non_registrati"), N("pagamenti_da_effettuare"), N("note_credito_da_ricevere"), N("fatture_in_arrivo"), T("note")]),
        new("immobili", "ifm.Immobili", [T("tipo"), T("indirizzo"), T("comune"), N("mq"), N("valore_commerciale"), T("titolo"), T("gravami")])
    ];

    public static TabellaIfm? Trova(string? nome) =>
        Tabelle.FirstOrDefault(t => string.Equals(t.Nome, nome?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Lettura e conversione dei CSV del cruscotto: stesse regole di IFM/assets/data.js (parseCSV e normalize).</summary>
public static class ConvertiDatiIfm
{
    /// <summary>Legge un CSV (separatore , ; o tabulazione, virgolette doppie) in righe intestazione → valore.</summary>
    public static List<Dictionary<string, string>> LeggiCsv(string testo)
    {
        testo = (testo ?? "").TrimStart('﻿');
        var primaRiga = testo.Split('\n')[0];
        var delim = primaRiga.Count(ch => ch == ';') > primaRiga.Count(ch => ch == ',') ? ';' : primaRiga.Contains('\t') ? '\t' : ',';
        var righe = new List<List<string>>();
        var riga = new List<string>();
        var cella = new StringBuilder();
        var virgolette = false;
        for (var i = 0; i < testo.Length; i++)
        {
            var ch = testo[i];
            if (virgolette)
            {
                if (ch == '"')
                {
                    if (i + 1 < testo.Length && testo[i + 1] == '"') { cella.Append('"'); i++; }
                    else virgolette = false;
                }
                else cella.Append(ch);
                continue;
            }
            if (ch == '"') virgolette = true;
            else if (ch == delim) { riga.Add(cella.ToString()); cella.Clear(); }
            else if (ch is '\n' or '\r')
            {
                if (ch == '\r' && i + 1 < testo.Length && testo[i + 1] == '\n') i++;
                riga.Add(cella.ToString()); cella.Clear(); righe.Add(riga); riga = [];
            }
            else cella.Append(ch);
        }
        if (cella.Length > 0 || riga.Count > 0) { riga.Add(cella.ToString()); righe.Add(riga); }
        var pulite = righe.Where(r => r.Any(c => c.Trim() != "")).ToList();
        if (pulite.Count == 0) return [];
        var testa = pulite[0].Select(NomeColonna).ToList();
        return pulite.Skip(1).Select(r =>
        {
            var o = new Dictionary<string, string>();
            for (var k = 0; k < testa.Count; k++) o[testa[k]] = k < r.Count ? r[k].Trim() : "";
            return o;
        }).ToList();
    }

    /// <summary>
    /// Intestazione di colonna nel nome usato dalle tabelle: minuscole, senza accenti, spazi → _
    /// (es. "Periodicità rata  in mesi" → periodicita_rata_in_mesi).
    /// </summary>
    public static string NomeColonna(string intestazione)
    {
        var s = (intestazione ?? "").Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        s = new string(s.Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray()).Normalize(NormalizationForm.FormC);
        return Regex.Replace(s, @"\s+", "_");
    }

    /// <summary>Numero con punto o virgola decimale italiana ("1.234,56"), eventualmente con € e spazi.</summary>
    public static bool ProvaNumero(string testo, out decimal valore)
    {
        var s = Regex.Replace(testo ?? "", @"[€\s]", "");
        if (Regex.IsMatch(s, @",\d{1,2}$") || (s.Contains('.') && s.Contains(','))) s = s.Replace(".", "").Replace(",", ".");
        return decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out valore);
    }

    /// <summary>Data AAAA-MM-GG (anche con l'ora) o GG/MM/AAAA; per i mesi restituisce il primo giorno.</summary>
    public static bool ProvaData(string testo, bool mese, out DateTime valore)
    {
        valore = default;
        var s = (testo ?? "").Trim();
        var m = Regex.Match(s, @"^(\d{1,2})[/.-](\d{1,2})[/.-](\d{4})$");
        if (m.Success) s = $"{m.Groups[3].Value}-{m.Groups[2].Value.PadLeft(2, '0')}-{m.Groups[1].Value.PadLeft(2, '0')}";
        if (s.Length < 10 || !DateTime.TryParseExact(s[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        valore = mese ? new DateTime(d.Year, d.Month, 1) : d;
        return true;
    }

    /// <summary>
    /// Converte le righe lette dal CSV nei valori da salvare, nell'ordine di <see cref="TabellaIfm.Colonne"/>.
    /// Le celle vuote diventano NULL. Restituisce gli errori (riga del file, colonna, valore) senza fermarsi al primo.
    /// </summary>
    public static (List<object?[]> Righe, List<string> Errori) Converti(TabellaIfm t, IReadOnlyList<Dictionary<string, string>> righe)
    {
        var errori = new List<string>();
        var esito = new List<object?[]>(righe.Count);
        if (righe.Count > 0)
        {
            var mancanti = t.Colonne.Where(c => !righe[0].ContainsKey(c.Nome)).Select(c => c.Nome).ToList();
            if (t.Chiave is not null && mancanti.Contains(t.Chiave)) errori.Add($"{t.Nome}: manca la colonna {t.Chiave}");
        }
        var chiavi = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < righe.Count; i++)
        {
            var r = righe[i];
            var valori = new object?[t.Colonne.Count];
            for (var k = 0; k < t.Colonne.Count; k++)
            {
                var c = t.Colonne[k];
                var s = r.TryGetValue(c.Nome, out var x) ? x.Trim() : "";
                if (s == "") { valori[k] = null; continue; }
                switch (c.Tipo)
                {
                    case TipoColonnaIfm.Numero:
                        if (ProvaNumero(s, out var n) && Math.Abs(n) < 100_000_000_000_000_000_000m) valori[k] = n;
                        else errori.Add($"{t.Nome}, riga {i + 2}, colonna {c.Nome}: «{s}» non è un numero");
                        break;
                    case TipoColonnaIfm.Data:
                    case TipoColonnaIfm.Mese:
                        if (ProvaData(s, c.Tipo == TipoColonnaIfm.Mese, out var d)) valori[k] = d;
                        else errori.Add($"{t.Nome}, riga {i + 2}, colonna {c.Nome}: «{s}» non è una data AAAA-MM-GG o GG/MM/AAAA");
                        break;
                    default:
                        valori[k] = s.Length > LunghezzaMassima(c.Nome) ? s[..LunghezzaMassima(c.Nome)] : s;
                        break;
                }
            }
            if (t.Chiave is not null)
            {
                var pos = t.Colonne.ToList().FindIndex(c => c.Nome == t.Chiave);
                var chiave = Convert.ToString(valori[pos], CultureInfo.InvariantCulture);
                if (string.IsNullOrEmpty(chiave)) errori.Add($"{t.Nome}, riga {i + 2}: manca {t.Chiave}");
                else if (!chiavi.Add(chiave)) errori.Add($"{t.Nome}, riga {i + 2}: {t.Chiave} «{chiave}» ripetuto");
            }
            esito.Add(valori);
        }
        return (esito, errori);
    }

    /// <summary>Lunghezza delle colonne di testo in database/10_ifm.sql.</summary>
    public static int LunghezzaMassima(string colonna) => colonna is "descrizione" or "azione" or "note" or "natura" or "gravami" ? 1000 : 400;

    /// <summary>
    /// Legge da una cartella i file &lt;tabella&gt;.csv (solo quelli presenti, oppure solo le tabelle indicate).
    /// </summary>
    public static (List<(TabellaIfm Tabella, List<object?[]> Righe)> Dati, List<string> Errori, List<string> Mancanti) LeggiCartella(string cartella, IEnumerable<string>? solo = null)
    {
        var dati = new List<(TabellaIfm, List<object?[]>)>();
        var errori = new List<string>();
        var mancanti = new List<string>();
        var scelte = solo?.Select(s => s.Trim()).Where(s => s != "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (scelte is not null)
            errori.AddRange(scelte.Where(s => SchemaDatiIfm.Trova(s) is null).Select(s => $"Tabella sconosciuta: {s}"));
        foreach (var t in SchemaDatiIfm.Tabelle.Where(t => scelte is null || scelte.Contains(t.Nome)))
        {
            var file = Path.Combine(cartella, t.Nome + ".csv");
            if (!File.Exists(file)) { mancanti.Add(t.Nome); continue; }
            var (righe, e) = Converti(t, LeggiCsv(File.ReadAllText(file, Encoding.UTF8)));
            errori.AddRange(e);
            dati.Add((t, righe));
        }
        return (dati, errori, mancanti);
    }

    /// <summary>Riga per l'API del cruscotto: numeri come numeri, date come AAAA-MM-GG, celle vuote come null.</summary>
    public static Dictionary<string, object?> PerApi(TabellaIfm t, IReadOnlyList<object?> valori)
    {
        var o = new Dictionary<string, object?>(t.Colonne.Count);
        for (var k = 0; k < t.Colonne.Count; k++)
            o[t.Colonne[k].Nome] = valori[k] switch
            {
                null or DBNull => null,
                decimal d => (double)d,
                DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                var v => v,
            };
        return o;
    }
}

public interface IDatiIfm
{
    /// <summary>Righe della tabella nell'ordine del file di origine, pronte per il cruscotto.</summary>
    Task<IReadOnlyList<Dictionary<string, object?>>> RigheAsync(TabellaIfm t);
    /// <summary>Valori salvati (decimal, DateTime, string o null) nell'ordine delle colonne, per modificarli e risalvarli.</summary>
    Task<List<object?[]>> ValoriAsync(TabellaIfm t);
    /// <summary>Numero di righe presenti per tabella (0 se vuota).</summary>
    Task<IReadOnlyDictionary<string, int>> ConteggiAsync();
    /// <summary>Sostituisce in una sola transazione il contenuto delle tabelle indicate e registra il caricamento.</summary>
    Task SostituisciAsync(IReadOnlyList<(TabellaIfm Tabella, List<object?[]> Righe)> dati, string origine, string utente);
    Task<IReadOnlyList<CaricamentoIfm>> CaricamentiAsync();
}

public sealed class SqlDatiIfm : IDatiIfm
{
    private readonly Db _db;
    public SqlDatiIfm(Db db) => _db = db;

    private static string Colonna(ColonnaIfm c) => "[" + c.Nome + "]";

    public async Task<IReadOnlyList<Dictionary<string, object?>>> RigheAsync(TabellaIfm t)
    {
        // i numeri escono come FLOAT: sono gli stessi valori che il cruscotto otteneva leggendo i CSV
        var colonne = string.Join(", ", t.Colonne.Select(c => c.Tipo == TipoColonnaIfm.Numero ? $"CAST({Colonna(c)} AS FLOAT) AS {Colonna(c)}" : Colonna(c)));
        using var cn = await _db.ApriAsync();
        var righe = await cn.QueryAsync<dynamic>($"SELECT {colonne} FROM {t.TabellaSql} ORDER BY riga");
        return righe.Select(r =>
        {
            var d = (IDictionary<string, object?>)r;
            return ConvertiDatiIfm.PerApi(t, t.Colonne.Select(c => d.TryGetValue(c.Nome, out var v) ? v : null).ToList());
        }).ToList();
    }

    public async Task<List<object?[]>> ValoriAsync(TabellaIfm t)
    {
        // DECIMAL(28,12): entra sempre in un decimal .NET (i DECIMAL(38,18) molto grandi no); bastano per importi e tassi
        var colonne = string.Join(", ", t.Colonne.Select(c => c.Tipo == TipoColonnaIfm.Numero ? $"CAST({Colonna(c)} AS DECIMAL(28,12)) AS {Colonna(c)}" : Colonna(c)));
        using var cn = await _db.ApriAsync();
        var righe = await cn.QueryAsync<dynamic>($"SELECT {colonne} FROM {t.TabellaSql} ORDER BY riga");
        return righe.Select(r =>
        {
            var d = (IDictionary<string, object?>)r;
            return t.Colonne.Select(c => d.TryGetValue(c.Nome, out var v) && v is not DBNull ? v : null).ToArray();
        }).ToList();
    }

    public async Task<IReadOnlyDictionary<string, int>> ConteggiAsync()
    {
        var sql = string.Join(" UNION ALL ", SchemaDatiIfm.Tabelle.Select(t => $"SELECT '{t.Nome}' AS Tabella, COUNT(*) AS Righe FROM {t.TabellaSql}"));
        using var cn = await _db.ApriAsync();
        return (await cn.QueryAsync<CaricamentoIfm>(sql)).ToDictionary(x => x.Tabella, x => x.Righe);
    }

    public async Task SostituisciAsync(IReadOnlyList<(TabellaIfm Tabella, List<object?[]> Righe)> dati, string origine, string utente)
    {
        using var cn = await _db.ApriAsync();
        using var tx = cn.BeginTransaction();
        foreach (var (t, righe) in dati)
        {
            await cn.ExecuteAsync($"DELETE FROM {t.TabellaSql}", null, tx);
            // più righe per istruzione, restando sotto il limite di 2100 parametri di SQL Server
            var perLotto = Math.Max(1, Math.Min(500, 2000 / (t.Colonne.Count + 1)));
            var intestazione = $"INSERT INTO {t.TabellaSql} (riga, {string.Join(", ", t.Colonne.Select(Colonna))}) VALUES ";
            for (var inizio = 0; inizio < righe.Count; inizio += perLotto)
            {
                var p = new Dictionary<string, object?>();
                var valori = new List<string>();
                for (var i = inizio; i < Math.Min(righe.Count, inizio + perLotto); i++)
                {
                    var nomi = new List<string> { $"@r{i}" };
                    p[$"r{i}"] = i + 1;
                    for (var k = 0; k < t.Colonne.Count; k++) { nomi.Add($"@v{i}_{k}"); p[$"v{i}_{k}"] = righe[i][k]; }
                    valori.Add("(" + string.Join(", ", nomi) + ")");
                }
                await cn.ExecuteAsync(intestazione + string.Join(", ", valori), p, tx);
            }
            await cn.ExecuteAsync("""
                MERGE ifm.DatiCaricamenti AS d
                USING (SELECT @Tabella AS Tabella) AS s ON d.Tabella = s.Tabella
                WHEN MATCHED THEN UPDATE SET Righe = @Righe, Origine = @Origine, CaricatiDa = @Utente, CaricatiIl = SYSUTCDATETIME()
                WHEN NOT MATCHED THEN INSERT (Tabella, Righe, Origine, CaricatiDa) VALUES (@Tabella, @Righe, @Origine, @Utente);
                """, new { Tabella = t.Nome, Righe = righe.Count, Origine = origine, Utente = utente }, tx);
        }
        tx.Commit();
    }

    public async Task<IReadOnlyList<CaricamentoIfm>> CaricamentiAsync()
    {
        using var cn = await _db.ApriAsync();
        return (await cn.QueryAsync<CaricamentoIfm>("SELECT Tabella, Righe, Origine, CaricatiDa, CaricatiIl FROM ifm.DatiCaricamenti ORDER BY Tabella")).ToList();
    }
}

/// <summary>
/// Per le prove senza database (Dati:Sorgente=json): i dati restano in memoria. Si possono leggere all'avvio
/// da una cartella di CSV fuori dal repository (impostazione Ifm:CartellaDati).
/// </summary>
public sealed class MemoriaDatiIfm : IDatiIfm
{
    private readonly Dictionary<string, List<object?[]>> _righe = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CaricamentoIfm> _caricamenti = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public static MemoriaDatiIfm DaCartella(string? cartella)
    {
        var m = new MemoriaDatiIfm();
        if (string.IsNullOrWhiteSpace(cartella) || !Directory.Exists(cartella)) return m;
        var (dati, errori, _) = ConvertiDatiIfm.LeggiCartella(cartella);
        if (errori.Count == 0) m.SostituisciAsync(dati, cartella, "avvio").GetAwaiter().GetResult();
        else Console.Error.WriteLine($"Dati IFM non caricati da {cartella}: {string.Join("; ", errori.Take(5))}");
        return m;
    }

    public Task<IReadOnlyList<Dictionary<string, object?>>> RigheAsync(TabellaIfm t)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<Dictionary<string, object?>>>(
                (_righe.TryGetValue(t.Nome, out var r) ? r : []).Select(v => ConvertiDatiIfm.PerApi(t, v)).ToList());
    }

    public Task<List<object?[]>> ValoriAsync(TabellaIfm t)
    {
        lock (_lock)
            return Task.FromResult((_righe.TryGetValue(t.Nome, out var r) ? r : []).Select(v => (object?[])v.Clone()).ToList());
    }

    public Task<IReadOnlyDictionary<string, int>> ConteggiAsync()
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyDictionary<string, int>>(SchemaDatiIfm.Tabelle.ToDictionary(t => t.Nome, t => _righe.TryGetValue(t.Nome, out var r) ? r.Count : 0));
    }

    public Task SostituisciAsync(IReadOnlyList<(TabellaIfm Tabella, List<object?[]> Righe)> dati, string origine, string utente)
    {
        lock (_lock)
            foreach (var (t, righe) in dati)
            {
                _righe[t.Nome] = righe.Select(r => (object?[])r.Clone()).ToList();
                _caricamenti[t.Nome] = new CaricamentoIfm { Tabella = t.Nome, Righe = righe.Count, Origine = origine, CaricatiDa = utente, CaricatiIl = DateTime.UtcNow };
            }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<CaricamentoIfm>> CaricamentiAsync()
    {
        lock (_lock) return Task.FromResult<IReadOnlyList<CaricamentoIfm>>(_caricamenti.Values.OrderBy(c => c.Tabella).ToList());
    }
}
