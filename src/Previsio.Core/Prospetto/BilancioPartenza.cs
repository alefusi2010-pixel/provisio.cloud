using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Una macrocategoria del bilancio di partenza. segno: +1 ricavi, attivo e passivo; −1 costi (si inseriscono positivi).</summary>
public sealed record MacroBilancio(string codice, string prospetto, string nome, int segno, string? nota = null);

public sealed record ValoreManuale(string codice, decimal? importo);

public sealed record SalvaBilancio(string? fonte, string? note, List<ValoreManuale>? valori);

public sealed record StatoBilancio(int anno, string fonte, string? note, IReadOnlyDictionary<string, decimal?> valori, DateTime? aggiornatoIl, string? aggiornatoDa);

/// <summary>
/// Bilancio di partenza del business plan inserito a mano (macrocategorie CEE), finché la contabilità non ha l'esercizio chiuso.
/// Le macrocategorie sono le stesse che legge <see cref="BusinessPlan.Calcola"/>: <see cref="Voci"/> le trasforma nel formato CEE.
/// </summary>
public static class BilancioPartenza
{
    /// <summary>Righe separate del bilancio di partenza (codici che non iniziano con quelli CEE, così non si sommano a crediti e debiti verso fornitori).</summary>
    public const string FattureDaEmettere = "SPA.CFE", FattureDaRicevere = "SPP.DFR";

    /// <summary>Differenziale delle fatture da emettere (fine anno − fine anno prima): ricavo di competenza che si aggiunge al fatturato.
    /// Il codice inizia con «CE.A.1.» di proposito: le somme per prefisso lo contano nei ricavi; le basi di cassa usano solo «CE.A.1» (fatturato).</summary>
    public const string DifferenzialeFde = "CE.A.1.DFE";

    /// <summary>Differenziale dei ratei e risconti attivi (fine anno − fine anno prima): sposta il risultato senza muovere la cassa.
    /// Codice sotto «CE.A.5.» (altri ricavi) di proposito: entra nel valore della produzione dell'anno di partenza, non negli anni di piano.</summary>
    public const string DifferenzialeRatei = "CE.A.5.DRR";

    /// <summary>Differenziale dei ratei e risconti passivi (fine anno − fine anno prima): costo senza uscita di cassa, positivo se aumentano.
    /// Codice sotto «CE.B.14.» (oneri diversi) di proposito: entra nei costi dell'anno di partenza, non negli anni di piano.</summary>
    public const string DifferenzialeRateiPassivi = "CE.B.14.DRP";
    /// <summary>Perdite su crediti (costo positivo, scelta di paolo): codice sotto «CE.B.14.» (oneri diversi) di proposito, riduce EBITDA, utile e imposte proposte
    /// dell'anno di partenza; non muove la cassa e non si ripete negli anni di piano.</summary>
    public const string PerditeCrediti = "CE.B.14.PSC";

    /// <summary>Rettifiche OIC (importo positivo, scelta di paolo): riducono direttamente il patrimonio netto, senza passare dal conto economico.
    /// Codice sotto «SPP.A.» con segno −1 di proposito: le somme per prefisso del patrimonio netto (business plan) lo tolgono da capitale e riserve.</summary>
    public const string RettificheOic = "SPP.A.ROIC";
    public static readonly string[] NonCollegabili = [DifferenzialeFde, DifferenzialeRatei, DifferenzialeRateiPassivi, PerditeCrediti];

    /// <summary>Imposte sul reddito e riduzione delle imposte (in euro, segno 0: non entra direttamente nell'utile).</summary>
    public const string Imposte = "CE.E.20", RiduzioneImposte = "CE.RID";

    /// <summary>Debiti finanziari divisi (bancari a breve, quota a breve dei mutui, mutui oltre 12 mesi) e debiti tributari divisi
    /// (a breve, crediti tributari fruibili a breve con il segno meno, oltre l'esercizio). Codici fuori dallo schema CEE (non iniziano con «SPP.D.»).</summary>
    public const string BancheBreve = "SPP.FBB", QuotaMutuiBreve = "SPP.FQB", MutuiLungo = "SPP.FML",
        TributariBreve = "SPP.TRB", CreditiTributari = "SPP.TCR", TributariLungo = "SPP.TRL";
    public static readonly string[] DebitiFinanziariDivisi = [BancheBreve, QuotaMutuiBreve, MutuiLungo];
    public static readonly string[] TributariDivisi = [TributariBreve, CreditiTributari, TributariLungo];

    /// <summary>Aliquota delle imposte proposte quando la riga imposte è vuota: 30% del risultato prima delle imposte, meno la riduzione.</summary>
    public const decimal AliquotaImposte = 0.30m;

    public static readonly IReadOnlyList<MacroBilancio> Macro =
    [
        new("CE.A.1", "CE", "Ricavi delle vendite e delle prestazioni", 1, "fatturato dell'anno: le fatture da emettere entrano con la riga sotto"),
        new(DifferenzialeFde, "CE", "Differenziali tra fatture da emettere di quest'anno e dell'anno precedente", 1, "fatture da emettere a fine anno meno quelle a fine anno prima: negativo se sono calate"),
        new("CE.A.5", "CE", "Altri ricavi e proventi", 1, "comprese variazioni di lavori in corso e incrementi di immobilizzazioni"),
        new(DifferenzialeRatei, "CE", "Differenziali tra ratei e risconti attivi di quest'anno e dell'anno precedente", 1, "ratei e risconti attivi a fine anno meno quelli a fine anno prima: aumentano il risultato senza muovere la cassa, negativo se sono calati"),
        new("CE.B.6", "CE", "Materie prime, sussidiarie, di consumo e merci", -1, "al netto della variazione delle rimanenze"),
        new("CE.B.7", "CE", "Servizi", -1),
        new("CE.B.8", "CE", "Godimento di beni di terzi", -1, "leasing e noleggi"),
        new("CE.B.9", "CE", "Personale", -1),
        new("CE.B.10", "CE", "Ammortamenti e svalutazioni", -1),
        new("CE.B.14", "CE", "Oneri diversi di gestione", -1, "e accantonamenti"),
        new(DifferenzialeRateiPassivi, "CE", "Differenziali tra ratei e risconti passivi di quest'anno e dell'anno precedente", -1, "ratei e risconti passivi a fine anno meno quelli a fine anno prima: positivo se aumentati, riduce il risultato senza muovere la cassa; negativo se sono calati"),
        new(PerditeCrediti, "CE", "Perdite su crediti", -1, "crediti inesigibili dell'anno: riducono il risultato, non la cassa"),
        new("CE.C.16", "CE", "Proventi finanziari", 1),
        new("CE.C.17", "CE", "Interessi e altri oneri finanziari", -1),
        new("CE.D", "CE", "Rettifiche di valore di attività finanziarie", 1, "negativo se svalutazione"),
        new(RiduzioneImposte, "CE", "Riduzione imposte", 0, "in euro: si toglie dalle imposte"),
        new(Imposte, "CE", "Imposte sul reddito", -1, "se vuota: 30% del risultato prima delle imposte meno la riduzione"),
        new("SPA.B.I", "SPA", "Immobilizzazioni immateriali", 1),
        new("SPA.B.II", "SPA", "Immobilizzazioni materiali", 1),
        new("SPA.B.III", "SPA", "Immobilizzazioni finanziarie", 1),
        new("SPA.C.I", "SPA", "Rimanenze", 1),
        new("SPA.C.II", "SPA", "Crediti (clienti, tributari, altri)", 1, "compresi crediti verso soci e tributari, senza le fatture da emettere: i crediti tributari fruibili a breve indicati nel passivo si tolgono da qui"),
        new(FattureDaEmettere, "SPA", "Crediti per fatture da emettere", 1, "ricavi dell'anno non ancora fatturati: si incassano l'anno dopo con i tempi dei clienti"),
        new("SPA.C.III", "SPA", "Attività finanziarie non immobilizzate", 1),
        new("SPA.C.IV", "SPA", "Disponibilità liquide", 1),
        new("SPA.D", "SPA", "Ratei e risconti attivi", 1),
        new("SPP.A.I", "SPP", "Capitale e riserve (senza l'utile dell'esercizio)", 1, "l'utile dell'esercizio si ricava dal conto economico"),
        new(RettificheOic, "SPP", "Rettifiche OIC", -1, "importo positivo: riduce di pari importo il patrimonio netto, senza passare dal conto economico"),
        new("SPP.B", "SPP", "Fondi per rischi e oneri", 1),
        new("SPP.C", "SPP", "Trattamento di fine rapporto", 1),
        new(BancheBreve, "SPP", "Debiti bancari a breve", 1, "scoperti di c/c, anticipi SBF e finanziamenti entro 12 mesi"),
        new(QuotaMutuiBreve, "SPP", "Quota a breve dei mutui a medio/lungo", 1, "quota capitale che scade entro 12 mesi"),
        new(MutuiLungo, "SPP", "Mutui e finanziamenti a medio/lungo", 1, "quota capitale oltre 12 mesi"),
        new("SPP.D.4", "SPP", "Altri debiti finanziari (soci, altri finanziatori)", 1, "o il totale dei debiti finanziari, se non li dividi nelle tre righe sopra"),
        new("SPP.D.7", "SPP", "Debiti verso fornitori", 1, "senza le fatture da ricevere"),
        new(FattureDaRicevere, "SPP", "Debiti per fatture da ricevere", 1, "costi dell'anno non ancora fatturati dai fornitori: si pagano l'anno dopo con i tempi dei fornitori"),
        new(TributariBreve, "SPP", "Debiti tributari a breve", 1, "entro 12 mesi"),
        new(CreditiTributari, "SPP", "Crediti tributari fruibili a breve", 1, "con il segno meno, compresi nei crediti dell'attivo: si compensano con i debiti tributari a breve fino al loro importo, il resto resta nei crediti"),
        new(TributariLungo, "SPP", "Debiti tributari oltre l'esercizio", 1, "rateizzazioni oltre 12 mesi"),
        new("SPP.D.12", "SPP", "Altri debiti (previdenziali, dipendenti, altri)", 1, "con i debiti tributari solo se non li dividi nelle righe sopra"),
        new("SPP.E", "SPP", "Ratei e risconti passivi", 1),
    ];

    static decimal S(IReadOnlyDictionary<string, decimal> v, string p) => v.Where(x => x.Key == p || x.Key.StartsWith(p + ".")).Sum(x => x.Value);

    /// <summary>Dalle voci CEE della contabilità (costi negativi) alle macrocategorie, con i costi positivi: serve a partire dal consuntivo.</summary>
    public static Dictionary<string, decimal> DaContabilita(IReadOnlyDictionary<string, decimal> v, decimal risultato)
    {
        var debFin = S(v, "SPP.D.3") + S(v, "SPP.D.4") + S(v, "SPP.D.5");
        var natura = new Dictionary<string, decimal>
        {
            ["CE.A.1"] = S(v, "CE.A.1") - S(v, DifferenzialeFde),
            [DifferenzialeFde] = S(v, DifferenzialeFde),   // c'è solo nei valori inseriti a mano
            ["CE.A.5"] = S(v, "CE.A") - S(v, "CE.A.1") - S(v, DifferenzialeRatei),
            [DifferenzialeRatei] = S(v, DifferenzialeRatei),   // c'è solo nei valori inseriti a mano
            ["CE.B.6"] = S(v, "CE.B.6") + S(v, "CE.B.11"),
            ["CE.B.7"] = S(v, "CE.B.7"),
            ["CE.B.8"] = S(v, "CE.B.8"),
            ["CE.B.9"] = S(v, "CE.B.9"),
            ["CE.B.10"] = S(v, "CE.B.10"),
            ["CE.B.14"] = S(v, "CE.B") - S(v, "CE.B.6") - S(v, "CE.B.11") - S(v, "CE.B.7") - S(v, "CE.B.8") - S(v, "CE.B.9") - S(v, "CE.B.10") - S(v, DifferenzialeRateiPassivi) - S(v, PerditeCrediti),
            [DifferenzialeRateiPassivi] = S(v, DifferenzialeRateiPassivi),   // c'è solo nei valori inseriti a mano
            [PerditeCrediti] = S(v, PerditeCrediti),   // c'è solo nei valori inseriti a mano
            ["CE.C.16"] = S(v, "CE.C") - S(v, "CE.C.17"),
            ["CE.C.17"] = S(v, "CE.C.17"),
            ["CE.D"] = S(v, "CE.D"),
            ["CE.E.20"] = S(v, "CE.E"),
            ["SPA.B.I"] = S(v, "SPA.B.I"),
            ["SPA.B.II"] = S(v, "SPA.B.II"),
            ["SPA.B.III"] = S(v, "SPA.B.III"),
            ["SPA.C.I"] = S(v, "SPA.C.I"),
            ["SPA.C.II"] = S(v, "SPA.C.II") + S(v, "SPA.A"),
            ["SPA.C.III"] = S(v, "SPA.C.III"),
            ["SPA.C.IV"] = S(v, "SPA.C.IV"),
            ["SPA.D"] = S(v, "SPA.D"),
            ["SPP.A.I"] = S(v, "SPP.A") - risultato - S(v, RettificheOic),
            [RettificheOic] = S(v, RettificheOic),   // c'è solo nei valori inseriti a mano (negativo nel formato CEE)
            ["SPP.B"] = S(v, "SPP.B"),
            ["SPP.C"] = S(v, "SPP.C"),
            ["SPP.D.4"] = debFin,
            ["SPP.D.7"] = S(v, "SPP.D.7"),
            ["SPP.D.12"] = S(v, "SPP.D") - debFin - S(v, "SPP.D.7"),
            ["SPP.E"] = S(v, "SPP.E"),
            [FattureDaEmettere] = S(v, FattureDaEmettere),   // la contabilità le tiene dentro crediti e debiti verso fornitori
            [FattureDaRicevere] = S(v, FattureDaRicevere),
            [RiduzioneImposte] = S(v, RiduzioneImposte),   // c'è solo nei valori inseriti a mano
            [BancheBreve] = S(v, BancheBreve), [QuotaMutuiBreve] = S(v, QuotaMutuiBreve), [MutuiLungo] = S(v, MutuiLungo),
            [TributariBreve] = S(v, TributariBreve), [CreditiTributari] = S(v, CreditiTributari), [TributariLungo] = S(v, TributariLungo),
        };
        return Macro.ToDictionary(m => m.codice, m => Math.Round(natura[m.codice] * (m.segno == 0 ? 1 : m.segno), 2));
    }

    /// <summary>Dalle macrocategorie inserite (costi positivi) al bilancio di partenza nel formato CEE del business plan.</summary>
    public static BilancioBase Voci(int anno, IReadOnlyDictionary<string, decimal?> valori, string fonte)
    {
        valori = Completa(valori);
        var voci = new Dictionary<string, decimal>();
        foreach (var m in Macro) voci[m.codice] = (valori.GetValueOrDefault(m.codice) ?? 0m) * (m.segno == 0 ? 1 : m.segno);
        var risultato = Macro.Where(m => m.prospetto == "CE" && m.segno != 0).Sum(m => voci[m.codice]);
        voci["SPP.A.IX"] = risultato;
        return new BilancioBase(anno, voci, risultato, fonte);
    }

    /// <summary>Imposte proposte: 30% del risultato prima delle imposte (0 se in perdita) meno la riduzione, mai sotto zero.</summary>
    public static decimal ImposteProposte(IReadOnlyDictionary<string, decimal?> valori)
    {
        var rai = Macro.Where(m => m.prospetto == "CE" && m.segno != 0 && m.codice != Imposte).Sum(m => (valori.GetValueOrDefault(m.codice) ?? 0m) * m.segno);
        var riduzione = valori.GetValueOrDefault(RiduzioneImposte) ?? 0m;
        return Math.Round(Math.Max(Math.Max(rai, 0m) * AliquotaImposte - riduzione, 0m), 2);
    }

    /// <summary>Con la riga imposte vuota (e qualche valore del conto economico inserito) mette le imposte proposte; altrimenti lascia i valori come sono.</summary>
    public static IReadOnlyDictionary<string, decimal?> Completa(IReadOnlyDictionary<string, decimal?> valori)
    {
        if (valori.GetValueOrDefault(CreditiTributari) is > 0m)   // i crediti tributari si scrivono con il segno meno: un valore positivo si gira
            valori = new Dictionary<string, decimal?>(valori) { [CreditiTributari] = -valori[CreditiTributari] };
        if (valori.GetValueOrDefault(Imposte) is not null) return valori;
        if (!Macro.Any(m => m.prospetto == "CE" && m.segno != 0 && valori.GetValueOrDefault(m.codice) is not null)) return valori;
        var d = valori.ToDictionary(x => x.Key, x => x.Value);
        d[Imposte] = ImposteProposte(valori);
        return d;
    }

    /// <summary>Crediti tributari fruibili a breve compensati con i debiti tributari a breve (scelta di paolo): il minore dei due,
    /// tolto dai crediti dell'attivo e dai debiti tributari; il resto dei crediti tributari resta nei crediti. Restituito negativo (0 se non c'è niente da compensare).</summary>
    public static decimal Compensati(decimal creditiTributari, decimal tributariBreve) => -Math.Min(Math.Abs(creditiTributari), Math.Max(tributariBreve, 0m));

    /// <summary>Come <see cref="Compensati(decimal, decimal)"/>, dai valori del bilancio.</summary>
    public static decimal Compensati(IReadOnlyDictionary<string, decimal?> valori) =>
        Compensati(valori.GetValueOrDefault(CreditiTributari) ?? 0m, valori.GetValueOrDefault(TributariBreve) ?? 0m);

    /// <summary>Utile, totale attivo, totale passivo e netto e differenza, per il controllo nella pagina e nelle verifiche.</summary>
    public static (decimal utile, decimal attivo, decimal passivo, decimal differenza) Quadratura(IReadOnlyDictionary<string, decimal?> valori)
    {
        valori = Completa(valori);
        decimal V(MacroBilancio m) => valori.GetValueOrDefault(m.codice) ?? 0m;
        var utile = Macro.Where(m => m.prospetto == "CE").Sum(m => V(m) * m.segno);
        var comp = Compensati(valori);   // solo la parte compensata si toglie dai crediti dell'attivo e dai debiti tributari a breve
        var attivo = Macro.Where(m => m.prospetto == "SPA").Sum(V) + comp;
        var passivo = Macro.Where(m => m.prospetto == "SPP" && m.codice != CreditiTributari).Sum(m => V(m) * m.segno) + comp + utile;   // le rettifiche OIC (segno −1) si tolgono
        return (utile, attivo, passivo, attivo - passivo);
    }

    public static string? Valida(SalvaBilancio req)
    {
        if (req.fonte is not (null or "manuale" or "contabilita")) return "Fonte non valida: manuale o contabilita.";
        if (req.note?.Length > 400) return "Note troppo lunghe (massimo 400 caratteri).";
        var codici = Macro.Select(m => m.codice).ToHashSet();
        foreach (var v in req.valori ?? [])
        {
            if (!codici.Contains(v.codice)) return $"Macrocategoria sconosciuta: {v.codice}.";
            if (v.importo is { } i && Math.Abs(i) >= 1_000_000_000_000m) return $"Importo fuori scala per {v.codice}.";
        }
        return null;
    }

    public static async Task<StatoBilancio> LeggiAsync(Db db, int anno)
    {
        using var c = await db.ApriAsync();
        var righe = (await c.QueryAsync<(string codice, decimal? importo, DateTime aggiornatoIl, string? aggiornatoDa)>(
            "SELECT codice, importo, aggiornatoIl, aggiornatoDa FROM prospetto.BilancioManuale WHERE anno = @anno", new { anno })).ToList();
        var p = await c.QueryFirstOrDefaultAsync<(string fonte, string? note, DateTime aggiornatoIl, string? aggiornatoDa)?>(
            "SELECT fonte, note, aggiornatoIl, aggiornatoDa FROM prospetto.BilancioPartenza WHERE anno = @anno", new { anno });
        var valori = Macro.ToDictionary(m => m.codice, m => righe.FirstOrDefault(r => r.codice == m.codice).importo);
        var ultimo = righe.Count == 0 ? (DateTime?)null : righe.Max(r => r.aggiornatoIl);
        return new StatoBilancio(anno, p?.fonte ?? "manuale", p?.note, valori,
            p?.aggiornatoIl > ultimo || ultimo is null ? p?.aggiornatoIl : ultimo,
            p?.aggiornatoIl > ultimo || ultimo is null ? p?.aggiornatoDa : righe.MaxBy(r => r.aggiornatoIl).aggiornatoDa);
    }

    /// <summary>Salva in una transazione. Niente si cancella: una macrocategoria lasciata vuota resta come riga con importo NULL.</summary>
    public static async Task SalvaAsync(Db db, int anno, SalvaBilancio req, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        if (req.valori is not null)
            await c.ExecuteAsync(@"
                MERGE prospetto.BilancioManuale AS t
                USING (SELECT @anno AS anno, @codice AS codice) AS s ON t.anno = s.anno AND t.codice = s.codice
                WHEN MATCHED THEN UPDATE SET importo = @importo, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente
                WHEN NOT MATCHED THEN INSERT (anno, codice, importo, aggiornatoDa) VALUES (@anno, @codice, @importo, @utente);",
                Macro.Select(m => new { anno, m.codice, importo = req.valori.FirstOrDefault(v => v.codice == m.codice)?.importo, utente }), tx);
        await c.ExecuteAsync(@"
            MERGE prospetto.BilancioPartenza AS t
            USING (SELECT @anno AS anno) AS s ON t.anno = s.anno
            WHEN MATCHED THEN UPDATE SET fonte = COALESCE(@fonte, t.fonte), note = @note, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente
            WHEN NOT MATCHED THEN INSERT (anno, fonte, note, aggiornatoDa) VALUES (@anno, COALESCE(@fonte, 'manuale'), @note, @utente);",
            new { anno, req.fonte, note = string.IsNullOrWhiteSpace(req.note) ? null : req.note.Trim(), utente }, tx);
        tx.Commit();
    }
}
