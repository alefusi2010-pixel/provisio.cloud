using System.Text.Json;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Riga dell'elenco dell'archivio. inUso: i valori coincidono con il bilancio di partenza e la Base 2026 salvati ora.</summary>
public sealed record VoceArchivio(int id, int anno, string nome, string? descrizione, decimal? altmanZ, string? classeAltman, string? classeGriglia,
    string? esitoCrisi, bool automatico, DateTime creatoIl, string? creatoDa, DateTime? ultimoRipristino, bool inUso);

/// <summary>Un'ipotesi archiviata per intero: valori del bilancio, collegamenti della Base 2026, settore e analisi di rating.</summary>
public sealed record IpotesiArchiviata(int id, int anno, string nome, string? settore, Dictionary<string, decimal?> valori,
    List<CollegamentoVoce>? basi, JsonElement rating, DateTime creatoIl, string? creatoDa);

public sealed record SalvaArchivio(Dictionary<string, decimal?>? valori, string? settore, string? descrizione);

/// <summary>
/// Archivio delle ipotesi di bilancio di partenza con la loro analisi di rating (tabelle prospetto.ArchivioBilanci e ArchivioRipristini,
/// database/59_archivio_rating.sql). Ogni salvataggio è una riga nuova e nulla si cancella; il nome contiene lo score Z'' di Altman.
/// </summary>
public static class ArchivioRating
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly System.Globalization.CultureInfo It = System.Globalization.CultureInfo.GetCultureInfo("it-IT");

    /// <summary>Nome dell'ipotesi: score di Altman, anno, descrizione (se c'è) e data.</summary>
    public static string Nome(int anno, decimal? altmanZ, string? classe, string? descrizione, DateTime quando) =>
        $"Altman Z'' {(altmanZ is { } z ? z.ToString("N2", It) : "n.d.")}{(string.IsNullOrEmpty(classe) || classe == "n.d." ? "" : $" ({classe})")} · bilancio {anno}"
        + (string.IsNullOrWhiteSpace(descrizione) ? "" : $" · {descrizione.Trim()}") + $" · {quando:dd/MM/yyyy HH:mm}";

    /// <summary>Forma confrontabile dei valori: solo le macrocategorie note con un importo, nell'ordine di Macro.</summary>
    public static string Impronta(IReadOnlyDictionary<string, decimal?> valori, IEnumerable<CollegamentoVoce>? basi) =>
        string.Join(";", BilancioPartenza.Macro.Where(m => valori.GetValueOrDefault(m.codice) is not null)
            .Select(m => $"{m.codice}={valori[m.codice]!.Value:0.##}"))
        + "|" + string.Join(";", (basi ?? []).Where(b => b.importo2026 is not null).OrderBy(b => b.codice, StringComparer.Ordinal).Select(b => $"{b.codice}={b.importo2026:0.##}"));

    public static Dictionary<string, decimal?> Normalizza(IReadOnlyDictionary<string, decimal?> valori) =>
        BilancioPartenza.Macro.ToDictionary(m => m.codice, m => valori.GetValueOrDefault(m.codice));

    public static string? Valida(SalvaArchivio req)
    {
        if (req.valori is null) return "Mancano i valori del bilancio.";
        var codici = BilancioPartenza.Macro.Select(m => m.codice).ToHashSet();
        if (req.valori.Keys.Any(k => !codici.Contains(k))) return "Macrocategoria sconosciuta nei valori.";
        if (req.valori.Values.Any(v => v is { } x && Math.Abs(x) >= 1_000_000_000_000m)) return "Importo fuori scala.";
        if (!req.valori.Values.Any(v => v is not null)) return "Il bilancio è vuoto: inserisci almeno una macrocategoria.";
        if (req.descrizione?.Trim().Length > 120) return "Descrizione troppo lunga (massimo 120 caratteri).";
        return null;
    }

    public static async Task<int> SalvaAsync(Db db, int anno, IReadOnlyDictionary<string, decimal?> valori, string? settore, string? descrizione,
        AnalisiRatingRisultato rating, string? settoreCodice, IReadOnlyList<CollegamentoVoce>? basi, bool automatico, string utente)
    {
        var altman = rating.indici.FirstOrDefault(i => i.nome == "Z''-score")?.valore;
        var mA = rating.modelli.FirstOrDefault(m => m.nome.StartsWith("Altman Z''"));
        var mG = rating.modelli.FirstOrDefault(m => m.nome.StartsWith("Griglia"));
        var mC = rating.modelli.FirstOrDefault(m => m.nome.StartsWith("Codice della crisi"));
        var z = altman is { } a ? Math.Round(a, 2) : (decimal?)null;
        var nome = Nome(anno, z, mA?.classe, descrizione, DateTime.Now);
        using var c = await db.ApriAsync();
        return await c.ExecuteScalarAsync<int>(@"
            INSERT INTO prospetto.ArchivioBilanci (anno, nome, descrizione, altmanZ, classeAltman, classeGriglia, esitoCrisi, settore, valori, basi, rating, automatico, creatoDa)
            OUTPUT INSERTED.id
            VALUES (@anno, @nome, @descrizione, @z, @classeAltman, @classeGriglia, @esitoCrisi, @settore, @valori, @basi, @rating, @automatico, @utente);",
            new
            {
                anno, nome, descrizione = string.IsNullOrWhiteSpace(descrizione) ? null : descrizione.Trim(), z,
                classeAltman = mA?.classe, classeGriglia = mG?.classe, esitoCrisi = mC?.giudizio, settore = settoreCodice,
                valori = JsonSerializer.Serialize(Normalizza(valori), Json),
                basi = basi is null ? null : JsonSerializer.Serialize(basi, Json),
                rating = JsonSerializer.Serialize(rating, Json), automatico, utente
            });
    }

    public static async Task<List<VoceArchivio>> ElencoAsync(Db db, int anno, string improntaCorrente)
    {
        using var c = await db.ApriAsync();
        var righe = await c.QueryAsync<(int id, short anno, string nome, string? descrizione, decimal? altmanZ, string? classeAltman, string? classeGriglia,
            string? esitoCrisi, bool automatico, DateTime creatoIl, string? creatoDa, DateTime? ultimo, string valori, string? basi)>(@"
            SELECT a.id, a.anno, a.nome, a.descrizione, a.altmanZ, a.classeAltman, a.classeGriglia, a.esitoCrisi, a.automatico, a.creatoIl, a.creatoDa,
                   (SELECT MAX(r.ripristinatoIl) FROM prospetto.ArchivioRipristini r WHERE r.archivioId = a.id), a.valori, a.basi
            FROM prospetto.ArchivioBilanci a WHERE a.anno = @anno ORDER BY a.id DESC", new { anno });
        return righe.Select(r => new VoceArchivio(r.id, r.anno, r.nome, r.descrizione, r.altmanZ, r.classeAltman, r.classeGriglia, r.esitoCrisi,
            r.automatico, r.creatoIl, r.creatoDa, r.ultimo, Impronta(Valori(r.valori), Basi(r.basi)) == improntaCorrente)).ToList();
    }

    public static async Task<IpotesiArchiviata?> LeggiAsync(Db db, int id)
    {
        using var c = await db.ApriAsync();
        var r = await c.QueryFirstOrDefaultAsync<(int id, short anno, string nome, string? settore, string valori, string? basi, string rating, DateTime creatoIl, string? creatoDa)?>(
            "SELECT id, anno, nome, settore, valori, basi, rating, creatoIl, creatoDa FROM prospetto.ArchivioBilanci WHERE id = @id", new { id });
        if (r is not { } x) return null;
        return new IpotesiArchiviata(x.id, x.anno, x.nome, x.settore, Valori(x.valori), Basi(x.basi), JsonDocument.Parse(x.rating).RootElement.Clone(), x.creatoIl, x.creatoDa);
    }

    public static async Task RegistraRipristinoAsync(Db db, int id, string utente)
    {
        using var c = await db.ApriAsync();
        await c.ExecuteAsync("INSERT INTO prospetto.ArchivioRipristini (archivioId, ripristinatoDa) VALUES (@id, @utente)", new { id, utente });
    }

    static Dictionary<string, decimal?> Valori(string json) => JsonSerializer.Deserialize<Dictionary<string, decimal?>>(json, Json) ?? [];
    static List<CollegamentoVoce>? Basi(string? json) => json is null ? null : JsonSerializer.Deserialize<List<CollegamentoVoce>>(json, Json);
}
