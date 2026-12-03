using System.Text.Json;
using System.Text.Json.Serialization;

namespace Previsio.Web.Ruffini;

/// <summary>Regole del diario Ruffini senza database né Claude (le verifiche le controllano).</summary>
public static class RuffiniLogica
{
    /// <summary>Domande per test e domande da preparare per ogni materiale.</summary>
    public const int DomandePerTest = 20, DomandePreparate = 30;
    /// <summary>Il test è superato solo sopra questa percentuale: con 60% o meno va ripetuto.</summary>
    public const int Soglia = 60;

    public static readonly string[] Materie = ["ita", "lat", "ing", "sto", "fil", "mat", "fis", "sci", "art", "mot", "rel", "civ"];
    public static readonly Dictionary<string, string> NomiMaterie = new()
    {
        ["ita"] = "Italiano", ["lat"] = "Latino", ["ing"] = "Inglese", ["sto"] = "Storia", ["fil"] = "Filosofia",
        ["mat"] = "Matematica", ["fis"] = "Fisica", ["sci"] = "Scienze naturali", ["art"] = "Disegno e storia dell'arte",
        ["mot"] = "Scienze motorie", ["rel"] = "Religione / Alternativa", ["civ"] = "Educazione civica",
    };
    public static string NomeMateria(string codice) => NomiMaterie.TryGetValue(codice, out var n) ? n : codice;

    public sealed record Domanda(string q, string a, string[] k, string? p);
    public sealed record Valutazione(int n, int voto, string commento);

    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString };

    /// <summary>
    /// Sceglie le domande del test: prima quelle non usate nell'ultimo tentativo, poi le altre, in ordine casuale.
    /// Così chi deve ripetere trova il più possibile domande nuove.
    /// </summary>
    public static int[] ScegliDomande(int totale, IReadOnlyCollection<int> usateUltimaVolta, Random rnd)
    {
        var tutte = Enumerable.Range(0, totale).ToArray();
        var nuove = tutte.Where(i => !usateUltimaVolta.Contains(i)).OrderBy(_ => rnd.Next()).ToList();
        var vecchie = tutte.Where(usateUltimaVolta.Contains).OrderBy(_ => rnd.Next()).ToList();
        return nuove.Concat(vecchie).Take(Math.Min(DomandePerTest, totale)).ToArray();
    }

    /// <summary>Percentuale da voti 0-10 (le risposte vuote valgono 0).</summary>
    public static int Percentuale(IReadOnlyList<int> voti) =>
        voti.Count == 0 ? 0 : (int)Math.Round(voti.Sum(v => Math.Clamp(v, 0, 10)) * 100.0 / (voti.Count * 10), MidpointRounding.AwayFromZero);

    public static bool Superato(int percentuale) => percentuale > Soglia;

    /// <summary>Estrae l'array JSON dalla risposta di Claude (anche se scrive qualcosa prima o dopo, o un blocco ```json).</summary>
    public static T[] EstraiArray<T>(string testo)
    {
        var i = testo.IndexOf('[');
        var j = testo.LastIndexOf(']');
        if (i < 0 || j <= i) throw new FormatException("La risposta non contiene un elenco JSON.");
        return JsonSerializer.Deserialize<T[]>(testo[i..(j + 1)], Json) ?? [];
    }

    /// <summary>Tiene solo le domande complete e taglia i campi troppo lunghi.</summary>
    public static List<Domanda> Pulisci(IEnumerable<Domanda?> domande) => domande
        .Where(d => d is not null && !string.IsNullOrWhiteSpace(d.q) && !string.IsNullOrWhiteSpace(d.a))
        .Select(d => new Domanda(d!.q.Trim(), d.a.Trim(), (d.k ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Take(5).ToArray(), d.p))
        .ToList();

    /// <summary>Stato di un materiale per uno studente: DA_FARE, DA_RIPETERE (ultimo test ≤ 60%) o SUPERATO.</summary>
    public static string StatoStudente(IEnumerable<(DateTime quando, bool superato)> corretti)
    {
        var l = corretti.OrderBy(x => x.quando).ToList();
        if (l.Count == 0) return "DA_FARE";
        return l[^1].superato ? "SUPERATO" : "DA_RIPETERE";
    }
}
