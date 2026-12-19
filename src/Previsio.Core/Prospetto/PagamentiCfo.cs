using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Voce della griglia dei pagamenti: codice stabile (chiave nel database), nome come nello schema di paolo, gruppo.</summary>
public sealed record VocePagamento(string codice, string nome, string gruppo);

/// <summary>Importo di una cella: giorno (aaaa-mm-gg), voce, importo (uscite positive; negativo per una rettifica) o null (cella svuotata).</summary>
public sealed record ImportoPagamento(DateTime data, string voce, decimal? importo);

public sealed record SalvaPagamenti(string? mese, List<ImportoPagamento>? importi);

/// <summary>
/// «Gestione pagamenti» della pagina CFO (richiesta di paolo 19/12/2026): per ogni giorno lavorativo del mese il CFO scrive le uscite
/// previste per voce (schema RETELIT). Tabelle prospetto.CfoPagamenti e prospetto.CfoPagamentiStorico (database/62_cfo_pagamenti.sql).
/// Giorni lavorativi = lunedì–venerdì senza le festività nazionali italiane. Un importo tolto resta come riga NULL, nulla si cancella.
/// </summary>
public static class PagamentiCfo
{
    const string Rete = "Fornitori di rete e servizi", Hw = "Hardware e spedizioni", Inter = "Interconnessione, data center ed energia",
        Banche = "Banche e finanziamenti", Erario = "Erario e oneri regolatori", Pers = "Personale e amministratori",
        Mkt = "Sponsorizzazioni, marketing e partner", Gest = "Altri costi di gestione", Cond = "Condomini", Altro = "Investimenti, rimborsi e insoluti";

    /// <summary>Voci nell'ordine dello schema di paolo. «OPEN FIBER» compare due volte: due righe distinte.</summary>
    public static readonly VocePagamento[] Voci =
    [
        new("RETELIT", "RETELIT", Rete), new("RETELIT_AMEX", "RETELIT AMERICAN EXPRESS", Rete), new("RICARICHE_RETELIT", "RICARICHE RETELIT", Rete),
        new("RETELIT_X", "RETELIT X", Rete), new("FIBERCOP", "FIBERCOP", Rete), new("UNIDATA", "UNIDATA", Rete), new("VODAFONE", "VODAFONE", Rete),
        new("FASTWEB", "FASTWEB", Rete), new("FIBERTELECOM", "FIBERTELECOM", Rete), new("OPEN_FIBER", "OPEN FIBER", Rete), new("OPEN_FIBER_2", "OPEN FIBER (2)", Rete),
        new("CARRIER_SMS", "CARRIER ITALIA SMS", Rete), new("EAGLECOM", "Eaglecom", Rete), new("BOLD", "BOLD", Rete), new("MFT_ITALIA", "MFT - ITALIA", Rete),
        new("EOLO", "EOLO", Rete), new("OPNET", "OPNET", Rete), new("FIBRECONNECT", "FIBRECONNECT", Rete), new("ALTRI_COSTI_FORNITORI", "ALTRI COSTI FORNITORI", Rete),

        new("GRENKE", "GRENKE", Hw), new("ALTRI_FORNITORI_HW", "ALTRI FORNITORI HW", Hw), new("SPEDIZIONI", "SPEDIZIONI", Hw),

        new("GTT", "GTT", Inter), new("ALERION", "ALERION", Inter), new("NAMEX", "NAMEX", Inter), new("MIX", "MIX", Inter),
        new("ALESSIO_BRAVI", "ALESSIO BRAVI", Inter), new("CONNECTING_PROJECT", "CONNECTING PROJECT", Inter), new("ENERGIA", "ENERGIA", Inter),

        new("FINANZIAMENTI", "FINANZIAMENTI", Banche), new("INTERESSI_COMPETENZE", "INTERESSI PASSIVI E COMPETENZE", Banche),
        new("LEASING_IMMOBILIARI", "LEASING IMMOBILIARI", Banche), new("COMMISSIONI", "COMMISSIONI", Banche), new("RICHIAMI_SDD", "RICHIAMI SDD", Banche),

        new("ERARIO_SALDO", "ERARIO SALDO CORRENTE", Erario), new("ERARIO_F24", "ERARIO F24", Erario), new("ERARIO_ROTTAMAZIONE", "ERARIO ROTTAMAZIONE", Erario),
        new("ERARIO_RATEIZZAZIONE", "ERARIO RATEIZZAZIONE", Erario), new("ERARIO_RATEIZZAZIONE_2729", "ERARIO RATEIZZAZIONE 2027 2029", Erario),
        new("ONERI_REGOLATORI", "ONERI REGOLATORI", Erario),

        new("STIPENDI", "STIPENDI", Pers), new("COMPENSI_AMMINISTRATORI", "COMPENSI AMMINISTRATORI", Pers), new("AUTO_COLLABORATORI", "AUTO COLLABORATORI", Pers),

        new("FUTSAL_BST", "FUTSAL BST", Mkt), new("FUTSAL_ORVIETO", "FUTSAL ORVIETO", Mkt), new("FUTSAL_BCC", "FUTSAL BCC", Mkt), new("FUTSAL_BLN", "FUTSAL BLN", Mkt),
        new("GOOGLE", "GOOGLE", Mkt), new("SOSTARIFFE", "SOSTARIFFE", Mkt), new("FACILE_IT", "FACILE.IT", Mkt), new("WHS_PARTNER_IDENTITY", "WHS PARTNER IDENTITY", Mkt),
        new("BUSINESS_PARTNER", "BUSINESS PARTNER", Mkt), new("PDR_LIVESYSTEMS", "PDR LIVESYSTEMS", Mkt), new("EGISTO_MAGGI", "EGISTO MAGGI", Mkt),

        new("ALTRI_COSTI_GESTIONE", "ALTRI COSTI DI GESTIONE", Gest),

        new("COND_CHIMICA", "CONDOMINIO VIA DELLA CHIMICA", Cond), new("COND_1MAGGIO", "CONDOMINIO VIA 1° MAGGIO", Cond), new("ALTRI_CONDOMINI", "ALTRI CONDOMINI", Cond),

        new("ALWAYS_ON", "ALWAYS ON SRL", Altro), new("INVESTIMENTO", "INVESTIMENTO", Altro), new("RIMBORSI_PDR", "RIMBORSI E PDR", Altro), new("INSOLUTI", "INSOLUTI", Altro),
    ];

    /// <summary>Mese proposto all'apertura: gennaio dell'anno dopo (la richiesta è per gennaio).</summary>
    public static DateTime MesePredefinito(DateTime oggi) => new(oggi.Year + 1, 1, 1);

    /// <summary>Domenica di Pasqua (algoritmo di Meeus/Jones/Butcher, calendario gregoriano).</summary>
    public static DateTime Pasqua(int anno)
    {
        int a = anno % 19, b = anno / 100, c = anno % 100, d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3,
            h = (19 * a + b - d - g + 15) % 30, i = c / 4, k = c % 4, l = (32 + 2 * e + 2 * i - h - k) % 7, m = (a + 11 * h + 22 * l) / 451;
        var mese = (h + l - 7 * m + 114) / 31; var giorno = (h + l - 7 * m + 114) % 31 + 1;
        return new DateTime(anno, mese, giorno);
    }

    /// <summary>Festività nazionali italiane (Capodanno, Epifania, Pasquetta, 25 aprile, 1° maggio, 2 giugno, Ferragosto, Ognissanti, Immacolata, Natale, S. Stefano).</summary>
    public static bool Festivo(DateTime d)
    {
        d = d.Date;
        if (d == Pasqua(d.Year).AddDays(1)) return true;
        return (d.Month, d.Day) is (1, 1) or (1, 6) or (4, 25) or (5, 1) or (6, 2) or (8, 15) or (11, 1) or (12, 8) or (12, 25) or (12, 26);
    }

    public static bool Lavorativo(DateTime d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !Festivo(d);

    /// <summary>Giorni lavorativi del mese (lunedì–venerdì senza festività).</summary>
    public static List<DateTime> GiorniLavorativi(DateTime mese)
    {
        var inizio = new DateTime(mese.Year, mese.Month, 1);
        return Enumerable.Range(0, DateTime.DaysInMonth(inizio.Year, inizio.Month)).Select(i => inizio.AddDays(i)).Where(Lavorativo).ToList();
    }

    public static bool LeggiMese(string? testo, out DateTime mese)
    {
        mese = default;
        return testo is { } t && DateTime.TryParseExact(t.Trim() + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out mese) && mese.Year is >= 2000 and <= 2100;
    }

    public static string? Valida(SalvaPagamenti req, DateTime mese)
    {
        var giorni = GiorniLavorativi(mese).ToHashSet();
        var codici = Voci.Select(v => v.codice).ToHashSet();
        foreach (var i in req.importi ?? [])
        {
            if (!giorni.Contains(i.data.Date)) return $"Il {i.data:dd/MM/yyyy} non è un giorno lavorativo del mese.";
            if (!codici.Contains(i.voce)) return $"Voce sconosciuta: {i.voce}.";
            if (i.importo is { } x && Math.Abs(x) >= 1_000_000_000m) return $"Importo fuori scala per {i.voce} il {i.data:dd/MM}.";
        }
        return null;
    }

    public static async Task<List<(DateTime data, string voce, decimal? importo, DateTime aggiornatoIl, string? aggiornatoDa)>> LeggiAsync(Db db, DateTime mese)
    {
        using var c = await db.ApriAsync();
        var dal = new DateTime(mese.Year, mese.Month, 1);
        return (await c.QueryAsync<(DateTime, string, decimal?, DateTime, string?)>(
            "SELECT data, voce, importo, aggiornatoIl, aggiornatoDa FROM prospetto.CfoPagamenti WHERE data >= @dal AND data < @al ORDER BY data, voce",
            new { dal, al = dal.AddMonths(1) })).ToList();
    }

    /// <summary>Salva le celle cambiate (aggiorna o aggiunge; svuotata = NULL) e scrive il valore precedente nello storico. Restituisce le celle cambiate.</summary>
    public static async Task<int> SalvaAsync(Db db, IEnumerable<ImportoPagamento> importi, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        var cambiate = 0;
        foreach (var i in importi)
        {
            var dato = new { data = i.data.Date, i.voce, importo = i.importo is { } x ? Math.Round(x, 2) : (decimal?)null, utente };
            var prima = await c.QueryFirstOrDefaultAsync<(bool esiste, decimal? importo)>(
                "SELECT CAST(1 AS bit), importo FROM prospetto.CfoPagamenti WITH (UPDLOCK, HOLDLOCK) WHERE data = @data AND voce = @voce", dato, tx);
            if (prima.esiste && prima.importo == dato.importo) continue;
            if (!prima.esiste && dato.importo is null) continue;
            if (prima.esiste)
                await c.ExecuteAsync("UPDATE prospetto.CfoPagamenti SET importo = @importo, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente WHERE data = @data AND voce = @voce", dato, tx);
            else
                await c.ExecuteAsync("INSERT INTO prospetto.CfoPagamenti (data, voce, importo, aggiornatoDa) VALUES (@data, @voce, @importo, @utente)", dato, tx);
            await c.ExecuteAsync("INSERT INTO prospetto.CfoPagamentiStorico (data, voce, prima, dopo, modificatoDa) VALUES (@data, @voce, @prima, @importo, @utente)",
                new { dato.data, dato.voce, prima = prima.importo, dato.importo, utente }, tx);
            cambiate++;
        }
        tx.Commit();
        return cambiate;
    }
}
