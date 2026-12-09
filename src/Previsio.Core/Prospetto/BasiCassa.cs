using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Collegamento di una voce di cassa: macrocategoria del bilancio di partenza e IVA, oppure importo inserito (IVA inclusa, positivo).</summary>
public sealed record CollegamentoVoce(string codice, string? macro, decimal? aliquotaIva, decimal? importo2026);

/// <summary>Base calcolata di una voce. origine: bilancio, manuale o origine (valore del file di partenza).</summary>
public sealed record BaseVoce(string codice, decimal importo, string origine, string? macro, decimal aliquotaIva, decimal? quota);

public sealed record SalvaBasi(List<CollegamentoVoce>? collegamenti);

/// <summary>
/// Basi dell'anno prima del prospetto (es. 2026) per le voci ricorrenti, IVA inclusa, a partire dal bilancio di partenza (IVA esclusa).
/// Per ogni macrocategoria: importo × (1 + IVA della voce) × quota della voce, dove la quota è il peso del valore di origine
/// (valoreBase) tra le voci collegate alla stessa macrocategoria (parti uguali se sono tutte zero). Segno: incassi +, uscite −.
/// L'importo inserito a mano (importo2026, IVA inclusa) ha sempre la precedenza; senza importo vale il bilancio, senza bilancio valoreBase.
/// </summary>
public static class BasiCassa
{
    /// <summary>Collegamenti proposti quando non ne è stato salvato nessuno.</summary>
    public static CollegamentoVoce Proposto(Voce v)
    {
        var c = v.codice;
        string? macro =
            v.sezione == ProspettoFinanziario.Incassi && (v.padre == "SDD" || c is "BONIFICI" or "CARTE") ? "CE.A.1" :
            c is "FO" or "FOHW" ? "CE.B.6" :
            c is "SPEDIZ" or "BP" or "PU" or "GESTIONE" or "AMM" ? "CE.B.7" :
            c is "LEASING" ? "CE.B.8" :
            c is "STIP" ? "CE.B.9" : null;
        return new CollegamentoVoce(c, macro, macro is null ? null : macro == "CE.B.9" ? 0m : 22m, null);
    }

    public static List<CollegamentoVoce> Effettivi(IReadOnlyList<Voce> voci, IReadOnlyList<CollegamentoVoce> salvati) =>
        voci.Where(v => v.tipo == ProspettoFinanziario.Ricorrente)
            .Select(v => salvati.FirstOrDefault(s => s.codice == v.codice) ?? Proposto(v)).ToList();

    public static List<BaseVoce> Calcola(IReadOnlyList<Voce> voci, IReadOnlyList<CollegamentoVoce> collegamenti, IReadOnlyDictionary<string, decimal?>? bilancio)
    {
        var col = collegamenti.ToDictionary(c => c.codice);
        var ric = voci.Where(v => v.tipo == ProspettoFinanziario.Ricorrente).ToList();
        decimal Segno(Voce v) => v.sezione == ProspettoFinanziario.Incassi ? 1m : -1m;
        var esito = new List<BaseVoce>();
        foreach (var v in ric)
        {
            var c = col.GetValueOrDefault(v.codice);
            var iva = c?.aliquotaIva ?? 0m;
            if (c?.importo2026 is decimal man)
                esito.Add(new BaseVoce(v.codice, man * Segno(v), "manuale", c.macro, iva, null));
            else if (c?.macro is { } m && bilancio?.GetValueOrDefault(m) is decimal importo)
            {
                var gruppo = ric.Where(x => col.GetValueOrDefault(x.codice)?.macro == m).ToList();
                var pesi = gruppo.Sum(x => Math.Abs(x.valoreBase));
                var quota = pesi == 0 ? 1m / gruppo.Count : Math.Abs(v.valoreBase) / pesi;
                esito.Add(new BaseVoce(v.codice, Math.Round(importo * (1 + iva / 100m) * quota * Segno(v), 2), "bilancio", m, iva, quota));
            }
            else
                esito.Add(new BaseVoce(v.codice, v.valoreBase, "origine", c?.macro, iva, null));
        }
        return esito;
    }

    public static string? Valida(SalvaBasi req, IReadOnlyList<Voce> voci)
    {
        var codici = voci.Where(v => v.tipo == ProspettoFinanziario.Ricorrente).Select(v => v.codice).ToHashSet();
        var macro = BilancioPartenza.Macro.Where(m => m.prospetto == "CE" && m.segno != 0 && !BilancioPartenza.NonCollegabili.Contains(m.codice)).Select(m => m.codice).ToHashSet();
        foreach (var c in req.collegamenti ?? [])
        {
            if (!codici.Contains(c.codice)) return $"Voce sconosciuta o non ricorrente: {c.codice}.";
            if (c.macro is not null && !macro.Contains(c.macro)) return $"Macrocategoria non valida per {c.codice}.";
            if (c.aliquotaIva is < 0 or > 100) return $"Aliquota IVA non valida per {c.codice}.";
            if (c.importo2026 is { } i && (i < 0 || i >= 1_000_000_000_000m)) return $"Importo 2026 non valido per {c.codice}: scrivilo positivo.";
        }
        return null;
    }

    public static async Task<List<CollegamentoVoce>> LeggiAsync(Db db)
    {
        using var c = await db.ApriAsync();
        return (await c.QueryAsync<CollegamentoVoce>("SELECT codice, macro, aliquotaIva, importo2026 FROM prospetto.VociBase")).ToList();
    }

    /// <summary>Salva i collegamenti di tutte le voci inviate (aggiorna o aggiunge, non cancella nulla).</summary>
    public static async Task SalvaAsync(Db db, SalvaBasi req, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        await c.ExecuteAsync(@"
            MERGE prospetto.VociBase AS t
            USING (SELECT @codice AS codice) AS s ON t.codice = s.codice
            WHEN MATCHED THEN UPDATE SET macro = @macro, aliquotaIva = @aliquotaIva, importo2026 = @importo2026, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente
            WHEN NOT MATCHED THEN INSERT (codice, macro, aliquotaIva, importo2026, aggiornatoDa) VALUES (@codice, @macro, @aliquotaIva, @importo2026, @utente);",
            (req.collegamenti ?? []).Select(x => new { x.codice, x.macro, x.aliquotaIva, x.importo2026, utente }), tx);
        tx.Commit();
    }
}
