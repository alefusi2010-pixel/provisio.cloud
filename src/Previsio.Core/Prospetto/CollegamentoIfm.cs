using System.Globalization;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

public sealed record Abbinamento(string voceIfm, string? codiceProspetto);

public sealed record ImpostazioniIfm(bool attivo, int? scenarioId, IReadOnlyList<Abbinamento> abbinamenti, DateTime? aggiornatoIl, string? aggiornatoDa);

public sealed record SalvaCollegamentoIfm(bool? attivo, int? scenarioId, List<Abbinamento>? abbinamenti);

/// <summary>Una riga mensile di IFM (entrate_mensili o costi_mensili): importi positivi, IVA inclusa.</summary>
public sealed record RigaMensileIfm(string mese, string voce, double importo);

/// <summary>
/// IFM prende dal prospetto finanziario gli importi annui degli anni del prospetto. Per ogni voce del prospetto, le voci di IFM
/// abbinate si riscalano perché il loro totale annuo sia quello del prospetto, mantenendo la ripartizione sui mesi (stagionalità) di IFM.
/// Se in IFM quell'anno non c'è nulla, l'importo si divide in 12 mesi uguali sulla prima voce abbinata. Gli altri anni e le voci
/// non abbinate restano come sono.
/// </summary>
public static class CollegamentoIfm
{
    /// <summary>Importo annuo del prospetto nel verso di IFM: entrate positive, uscite positive.</summary>
    public static decimal Obiettivo(RisultatoProspetto r, string codice, short anno, bool uscita)
    {
        if (!r.valori.TryGetValue(codice, out var v) || !v.TryGetValue(anno, out var x)) return 0m;
        return uscita ? -x : x;
    }

    public static List<RigaMensileIfm> Applica(IReadOnlyList<RigaMensileIfm> righe, bool uscita, IReadOnlyList<Abbinamento> abbinamenti, RisultatoProspetto r)
    {
        var voceA = abbinamenti.Where(a => !string.IsNullOrEmpty(a.codiceProspetto) && r.valori.ContainsKey(a.codiceProspetto!))
            .GroupBy(a => a.voceIfm).ToDictionary(g => g.Key, g => g.First().codiceProspetto!);
        if (voceA.Count == 0) return righe.ToList();
        var anni = r.anni.ToHashSet();
        short Anno(string mese) => short.Parse(mese.AsSpan(0, 4), CultureInfo.InvariantCulture);
        bool InGioco(RigaMensileIfm x) => voceA.ContainsKey(x.voce) && anni.Contains(Anno(x.mese));

        var fattori = new Dictionary<(string codice, short anno), double>();
        var aggiunte = new List<RigaMensileIfm>();
        foreach (var g in voceA.GroupBy(kv => kv.Value, kv => kv.Key))
        {
            var vociIfm = g.ToHashSet();
            foreach (var anno in r.anni)
            {
                var tot = righe.Where(x => vociIfm.Contains(x.voce) && Anno(x.mese) == anno).Sum(x => x.importo);
                var obiettivo = (double)Obiettivo(r, g.Key, anno, uscita);
                if (tot != 0) fattori[(g.Key, anno)] = obiettivo / tot;
                else if (obiettivo != 0)
                {
                    var prima = abbinamenti.First(a => a.codiceProspetto == g.Key && vociIfm.Contains(a.voceIfm)).voceIfm;
                    for (var m = 1; m <= 12; m++) aggiunte.Add(new($"{anno:D4}-{m:D2}-01", prima, obiettivo / 12));
                }
            }
        }
        var esito = righe.Select(x => InGioco(x) && fattori.TryGetValue((voceA[x.voce], Anno(x.mese)), out var f) ? x with { importo = x.importo * f } : x).ToList();
        esito.AddRange(aggiunte);
        return esito;
    }

    /// <summary>Errori negli abbinamenti: voce del prospetto inesistente, o abbinata insieme a una sua voce figlia (si conterebbe due volte).</summary>
    public static string? Valida(SalvaCollegamentoIfm req, IReadOnlyList<Voce> voci)
    {
        var codici = voci.ToDictionary(v => v.codice);
        var usati = new HashSet<string>();
        foreach (var a in req.abbinamenti ?? [])
        {
            if (string.IsNullOrWhiteSpace(a.voceIfm) || a.voceIfm.Length > 400) return "Voce di IFM non valida.";
            if (a.codiceProspetto is null or "") continue;
            if (!codici.ContainsKey(a.codiceProspetto)) return $"Voce del prospetto sconosciuta: {a.codiceProspetto}.";
            usati.Add(a.codiceProspetto);
        }
        foreach (var c in usati)
            if (codici[c].padre is { } p && usati.Contains(p))
                return $"«{codici[c].nome}» è dentro «{codici[p].nome}»: abbina le voci di IFM all'una o all'altra, non a entrambe.";
        return null;
    }

    public static async Task<ImpostazioniIfm> LeggiAsync(Db db)
    {
        using var c = await db.ApriAsync();
        var s = await c.QueryFirstOrDefaultAsync<(bool attivo, int? scenarioId, DateTime aggiornatoIl, string? aggiornatoDa)?>(
            "SELECT attivo, scenarioId, aggiornatoIl, aggiornatoDa FROM prospetto.CollegamentoIfm WHERE id = 1");
        var ab = (await c.QueryAsync<Abbinamento>("SELECT voceIfm, codiceProspetto FROM prospetto.CollegamentiIfm WHERE codiceProspetto IS NOT NULL ORDER BY voceIfm")).ToList();
        return new ImpostazioniIfm(s?.attivo ?? false, s?.scenarioId, ab, s?.aggiornatoIl, s?.aggiornatoDa);
    }

    /// <summary>Salva in una transazione. Niente si cancella: un abbinamento tolto resta come riga con codice NULL.</summary>
    public static async Task SalvaAsync(Db db, SalvaCollegamentoIfm req, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        if (req.abbinamenti is not null)
        {
            await c.ExecuteAsync("UPDATE prospetto.CollegamentiIfm SET codiceProspetto = NULL, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente WHERE codiceProspetto IS NOT NULL", new { utente }, tx);
            await c.ExecuteAsync(@"
                MERGE prospetto.CollegamentiIfm AS t
                USING (SELECT @voceIfm AS voceIfm) AS s ON t.voceIfm = s.voceIfm
                WHEN MATCHED THEN UPDATE SET codiceProspetto = @codiceProspetto, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente
                WHEN NOT MATCHED THEN INSERT (voceIfm, codiceProspetto, aggiornatoDa) VALUES (@voceIfm, @codiceProspetto, @utente);",
                req.abbinamenti.Where(a => !string.IsNullOrEmpty(a.codiceProspetto)).Select(a => new { a.voceIfm, a.codiceProspetto, utente }), tx);
        }
        await c.ExecuteAsync(@"
            MERGE prospetto.CollegamentoIfm AS t
            USING (SELECT CAST(1 AS TINYINT) AS id) AS s ON t.id = s.id
            WHEN MATCHED THEN UPDATE SET attivo = COALESCE(@attivo, t.attivo), scenarioId = @scenarioId, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente
            WHEN NOT MATCHED THEN INSERT (id, attivo, scenarioId, aggiornatoDa) VALUES (1, COALESCE(@attivo, 0), @scenarioId, @utente);",
            new { req.attivo, req.scenarioId, utente }, tx);
        tx.Commit();
    }
}
