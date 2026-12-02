using System.Globalization;
using Dapper;
using Previsio.Core.Data;
using Previsio.Core.Ifm;

namespace Previsio.Web.Berp;

/// <summary>
/// Bilancio a sezioni contrapposte: Stato patrimoniale (Attività | Passività e netto) e Conto economico (Costi | Ricavi),
/// dai saldi dei conti della prima nota, con l'utile o la perdita a pareggio. Esportazione in Excel (.xlsx).
/// </summary>
public static class BerpSezioniContrapposte
{
    public sealed record Conto(string descrizione, string? sezione);
    public sealed record Riga(string codice, string descrizione, int livello, decimal importo);
    public sealed record Sezione(string titolo, List<Riga> righe, decimal totale, string? voceRisultato, decimal importoRisultato, decimal totalePareggio);
    public sealed record Prospetto(string titolo, Sezione sinistra, Sezione destra, decimal differenza);
    public sealed record Esito(int anno, string? finoA, int livello, bool spostaOpposti, decimal risultato,
        Prospetto patrimoniale, Prospetto economico, List<string> avvisi);

    public static void Mappa(RouteGroupBuilder api)
    {
        api.MapGet("/bilancio/sezioni", async (int? anno, string? finoA, int? livello, string? opposti, Db db) =>
            Results.Json(await CalcolaAsync(db, anno ?? B.AnnoCorrente, Data(finoA), livello ?? 3, opposti == "sposta")));

        api.MapGet("/bilancio/sezioni/xlsx", async (int? anno, string? finoA, int? livello, string? opposti, Db db) =>
        {
            var e = await CalcolaAsync(db, anno ?? B.AnnoCorrente, Data(finoA), livello ?? 3, opposti == "sposta");
            return Results.File(Excel(e), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"bilancio-sezioni-contrapposte-{e.anno}{(e.finoA is null ? "" : "-al-" + e.finoA)}.xlsx");
        });
    }

    static string? Data(string? s) =>
        DateTime.TryParseExact(s?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd") : null;

    static async Task<Esito> CalcolaAsync(Db db, int anno, string? finoA, int livello, bool spostaOpposti)
    {
        var saldi = await BerpContabilita.SaldiAsync(db, anno, finoA);
        using var c = await db.ApriAsync();
        var conti = (await c.QueryAsync<(string codice, string descrizione, string? sezione)>("SELECT codice, descrizione, sezione FROM berp.Conti"))
            .ToDictionary(x => x.codice, x => new Conto(x.descrizione, x.sezione));
        return Calcola(anno, finoA, saldi, conti, livello, spostaOpposti);
    }

    /// <summary>Il calcolo vero e proprio, senza database (lo provano le verifiche).</summary>
    public static Esito Calcola(int anno, string? finoA, IEnumerable<BerpContabilita.Saldo> saldi, IReadOnlyDictionary<string, Conto> conti, int livello, bool spostaOpposti)
    {
        livello = Math.Clamp(livello, 1, 3);
        var avvisi = new List<string>();
        // chiave: prospetto (SP/CE) + lato (S/D) → saldi dei sottoconti, positivi = dalla parte naturale del lato
        var lati = new Dictionary<string, Dictionary<string, decimal>> { ["SPS"] = new(), ["SPD"] = new(), ["CES"] = new(), ["CED"] = new() };
        var ordine = new List<string>(); var tecnici = new List<string>(); var sconosciuti = new List<string>();
        foreach (var s in saldi)
        {
            var v = B.R2(s.saldo);
            if (Math.Abs(v) < 0.01m) continue;
            var sez = s.sezione ?? (conti.TryGetValue(s.codice, out var k) ? k.sezione : null);
            string lato; decimal importo;
            switch (sez)
            {
                case "A": lato = "SPS"; importo = v; break;
                case "P": lato = "SPD"; importo = -v; break;
                case "C": lato = "CES"; importo = v; break;
                case "R": lato = "CED"; importo = -v; break;
                case "O": ordine.Add(s.codice); continue;
                default:
                    // conti tecnici (apertura/chiusura) o senza sezione: nello Stato patrimoniale dalla parte del saldo
                    if (sez == "X") tecnici.Add(s.codice); else sconosciuti.Add(s.codice);
                    lato = v >= 0 ? "SPS" : "SPD"; importo = Math.Abs(v); break;
            }
            if (spostaOpposti && importo < 0) { lato = lato[..2] + (lato[2] == 'S' ? "D" : "S"); importo = -importo; }
            lati[lato][s.codice] = lati[lato].GetValueOrDefault(s.codice) + importo;
        }

        var costi = lati["CES"].Values.Sum(); var ricavi = lati["CED"].Values.Sum();
        var risultato = B.R2(ricavi - costi);
        var utile = risultato >= 0;

        Sezione Lato(string chiave, string titolo, string? voce, decimal importoVoce)
        {
            var righe = Righe(lati[chiave], conti, livello);
            var totale = B.R2(lati[chiave].Values.Sum());
            return new Sezione(titolo, righe, totale, importoVoce == 0 ? null : voce, importoVoce, B.R2(totale + importoVoce));
        }
        var ass = Math.Abs(risultato);
        var spS = Lato("SPS", "Attività", "Perdita dell'esercizio", utile ? 0 : ass);
        var spD = Lato("SPD", "Passività e patrimonio netto", "Utile dell'esercizio", utile ? ass : 0);
        var ceS = Lato("CES", "Costi", "Utile dell'esercizio", utile ? ass : 0);
        var ceD = Lato("CED", "Ricavi", "Perdita dell'esercizio", utile ? 0 : ass);
        var sp = new Prospetto("Stato patrimoniale", spS, spD, B.R2(spS.totalePareggio - spD.totalePareggio));
        var ce = new Prospetto("Conto economico", ceS, ceD, B.R2(ceS.totalePareggio - ceD.totalePareggio));

        if (tecnici.Count > 0)
            avvisi.Add($"Hanno un saldo dei conti tecnici di apertura o chiusura ({string.Join(", ", tecnici)}): sono riportati nello Stato patrimoniale dalla parte del saldo. Di solito vuol dire che i saldi di apertura non sono ancora stati girati ai conti patrimoniali.");
        if (sconosciuti.Count > 0)
            avvisi.Add($"Conti senza sezione nel piano dei conti ({string.Join(", ", sconosciuti)}): sono riportati nello Stato patrimoniale dalla parte del saldo.");
        if (ordine.Count > 0)
            avvisi.Add($"I conti d'ordine con saldo ({string.Join(", ", ordine)}) non entrano nel bilancio.");
        if (Math.Abs(sp.differenza) >= 0.01m)
            avvisi.Add($"Lo Stato patrimoniale non quadra di {sp.differenza.ToString("N2", CultureInfo.GetCultureInfo("it-IT"))}: ci sono registrazioni che non quadrano in dare e avere.");

        return new Esito(anno, finoA, livello, spostaOpposti, risultato, sp, ce, avvisi);
    }

    /// <summary>Raggruppa i sottoconti per mastro e conto (prime parti del codice) fino al livello chiesto, in ordine di codice.</summary>
    static List<Riga> Righe(Dictionary<string, decimal> sottoconti, IReadOnlyDictionary<string, Conto> conti, int livello)
    {
        var mappa = new Dictionary<string, (int livello, decimal importo)>();
        foreach (var (codice, importo) in sottoconti)
        {
            var parti = codice.Split('.');
            for (var l = 1; l <= Math.Min(3, parti.Length); l++)
            {
                var k = string.Join('.', parti.Take(l));
                mappa[k] = (l, mappa.GetValueOrDefault(k).importo + importo);
            }
        }
        return mappa.Where(x => x.Value.livello <= livello && Math.Abs(x.Value.importo) >= 0.005m)
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => new Riga(x.Key, conti.TryGetValue(x.Key, out var k) ? k.descrizione : x.Key, x.Value.livello, B.R2(x.Value.importo)))
            .ToList();
    }

    /// <summary>Un foglio per prospetto, con le due sezioni affiancate come sulla carta.</summary>
    public static byte[] Excel(Esito e)
    {
        var periodo = e.finoA is null ? $"Esercizio {e.anno}" : $"Esercizio {e.anno}, registrazioni fino al {DateTime.Parse(e.finoA, CultureInfo.InvariantCulture):dd/MM/yyyy}";
        FoglioXlsx Foglio(Prospetto p)
        {
            static object?[] Cella(Riga? r) => r is null ? [null, null, null] : [r.codice, new string(' ', (r.livello - 1) * 3) + r.descrizione, r.importo];
            var righe = new List<object?[]> { new object?[] { p.titolo + " a sezioni contrapposte", periodo, null, null, null, null, null }, new object?[7] };
            var n = Math.Max(p.sinistra.righe.Count, p.destra.righe.Count);
            for (var i = 0; i < n; i++)
                righe.Add([.. Cella(i < p.sinistra.righe.Count ? p.sinistra.righe[i] : null), null, .. Cella(i < p.destra.righe.Count ? p.destra.righe[i] : null)]);
            righe.Add(new object?[7]);
            righe.Add([null, "Totale " + p.sinistra.titolo.ToLowerInvariant(), p.sinistra.totale, null, null, "Totale " + p.destra.titolo.ToLowerInvariant(), p.destra.totale]);
            righe.Add([null, p.sinistra.voceRisultato, p.sinistra.voceRisultato is null ? null : (object?)p.sinistra.importoRisultato, null, null, p.destra.voceRisultato, p.destra.voceRisultato is null ? null : (object?)p.destra.importoRisultato]);
            righe.Add([null, "Totale a pareggio", p.sinistra.totalePareggio, null, null, "Totale a pareggio", p.destra.totalePareggio]);
            return new FoglioXlsx(p.titolo, ["Codice", p.sinistra.titolo, "Importo", "", "Codice", p.destra.titolo, "Importo"], righe, null, 22);
        }
        var fogli = new List<FoglioXlsx> { Foglio(e.patrimoniale), Foglio(e.economico) };
        if (e.avvisi.Count > 0) fogli.Add(new FoglioXlsx("Avvisi", ["Avviso"], e.avvisi.Select(a => new object?[] { a }).ToList(), null, 120));
        return Xlsx.Scrivi(fogli);
    }
}
