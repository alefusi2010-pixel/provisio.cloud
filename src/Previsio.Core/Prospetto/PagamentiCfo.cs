using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Prospetto;

/// <summary>Voce della griglia dei pagamenti: codice stabile (chiave nel database), nome come nello schema di paolo, gruppo.</summary>
public sealed record VocePagamento(string codice, string nome, string gruppo);

/// <summary>Importo di una cella: giorno (aaaa-mm-gg), voce, importo (uscite positive; negativo per una rettifica) o null (cella svuotata).</summary>
public sealed record ImportoPagamento(DateTime data, string voce, decimal? importo);

public sealed record SalvaPagamenti(string? mese, List<ImportoPagamento>? importi);

public sealed record NuovoFornitore(string? nome, string? gruppo);

/// <summary>Target di spesa massimo del mese per voce (null = tolto).</summary>
/// <summary>Incasso che entra ogni mese nello stesso giorno (richiesta di paolo 19/12/2026), in prospetto.CfoIncassiRicorrenti.</summary>
public sealed record IncassoRicorrente(int id, string codice, string nome, int giorno, decimal importo);

/// <summary>Nuovo incasso ricorrente o modifica di uno con lo stesso nome; importo 0 lo toglie (attivo = 0, nulla si cancella).</summary>
public sealed record SalvaIncassoRicorrente(string? nome, int? giorno, decimal? importo);

public sealed record TargetVoce(string voce, decimal? importo);

public sealed record SalvaTarget(string? mese, List<TargetVoce>? target);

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

    /// <summary>Voci nell'ordine dello schema di paolo (il doppione di «OPEN FIBER» è stato tolto, scelta di paolo 19/12/2026).</summary>
    // «ERARIO SALDO CORRENTE» (codice ERARIO_SALDO) tolta dalla griglia su richiesta di paolo (19/12/2026): le celle già salvate restano nel database.
    public static readonly VocePagamento[] Voci =
    [
        new("RETELIT", "RETELIT", Rete), new("RETELIT_AMEX", "RETELIT AMERICAN EXPRESS", Rete), new("RICARICHE_RETELIT", "RICARICHE RETELIT", Rete),
        new("RETELIT_X", "RETELIT X", Rete), new("FIBERCOP", "FIBERCOP", Rete), new("UNIDATA", "UNIDATA", Rete), new("VODAFONE", "VODAFONE", Rete),
        new("FASTWEB", "FASTWEB", Rete), new("FIBERTELECOM", "FIBERTELECOM", Rete), new("OPEN_FIBER", "OPEN FIBER", Rete),
        new("CARRIER_SMS", "CARRIER ITALIA SMS", Rete), new("EAGLECOM", "Eaglecom", Rete), new("BOLD", "BOLD", Rete), new("MFT_ITALIA", "MFT - ITALIA", Rete),
        new("EOLO", "EOLO", Rete), new("OPNET", "OPNET", Rete), new("FIBRECONNECT", "FIBRECONNECT", Rete), new("ALTRI_COSTI_FORNITORI", "ALTRI COSTI FORNITORI", Rete),

        new("GRENKE", "GRENKE", Hw), new("ALTRI_FORNITORI_HW", "ALTRI FORNITORI HW", Hw), new("SPEDIZIONI", "SPEDIZIONI", Hw),

        new("GTT", "GTT", Inter), new("ALERION", "ALERION", Inter), new("NAMEX", "NAMEX", Inter), new("MIX", "MIX", Inter),
        new("ALESSIO_BRAVI", "ALESSIO BRAVI", Inter), new("CONNECTING_PROJECT", "CONNECTING PROJECT", Inter), new("ENERGIA", "ENERGIA", Inter),

        new("FINANZIAMENTI", "FINANZIAMENTI", Banche), new("INTERESSI_COMPETENZE", "INTERESSI PASSIVI E COMPETENZE", Banche),
        new("LEASING_IMMOBILIARI", "LEASING IMMOBILIARI", Banche), new("COMMISSIONI", "COMMISSIONI", Banche), new("RICHIAMI_SDD", "RICHIAMI SDD", Banche),

        new("ERARIO_F24", "ERARIO F24", Erario), new("ERARIO_ROTTAMAZIONE", "ERARIO ROTTAMAZIONE", Erario),
        new("ERARIO_RATEIZZAZIONE", "ERARIO RATEIZZAZIONE", Erario), new("ERARIO_RATEIZZAZIONE_2729", "ERARIO RATEIZZAZIONE 2027 2029", Erario), new("INPS", "INPS", Erario),
        new("ONERI_REGOLATORI", "ONERI REGOLATORI", Erario),

        new("STIPENDI", "STIPENDI", Pers), new("COMPENSI_AMMINISTRATORI", "COMPENSI AMMINISTRATORI", Pers), new("AUTO_COLLABORATORI", "AUTO COLLABORATORI", Pers),

        new("FUTSAL_BST", "FUTSAL BST", Mkt), new("FUTSAL_ORVIETO", "FUTSAL ORVIETO", Mkt), new("FUTSAL_BCC", "FUTSAL BCC", Mkt), new("FUTSAL_BLN", "FUTSAL BLN", Mkt),
        new("GOOGLE", "GOOGLE", Mkt), new("SOSTARIFFE", "SOSTARIFFE", Mkt), new("FACILE_IT", "FACILE.IT", Mkt), new("WHS_PARTNER_IDENTITY", "WHS PARTNER IDENTITY", Mkt),
        new("BUSINESS_PARTNER", "BUSINESS PARTNER", Mkt), new("PDR_LIVESYSTEMS", "PDR LIVESYSTEMS", Mkt), new("EGISTO_MAGGI", "EGISTO MAGGI", Mkt),

        new("ALTRI_COSTI_GESTIONE", "ALTRI COSTI DI GESTIONE", Gest),

        new("COND_CHIMICA", "CONDOMINIO VIA DELLA CHIMICA", Cond), new("COND_1MAGGIO", "CONDOMINIO VIA 1° MAGGIO", Cond), new("ALTRI_CONDOMINI", "ALTRI CONDOMINI", Cond),

        new("ALWAYS_ON", "ALWAYS ON SRL", Altro), new("INVESTIMENTO", "INVESTIMENTO", Altro), new("RIMBORSI_PDR", "RIMBORSI E PDR", Altro), new("INSOLUTI", "INSOLUTI", Altro),
    ];

    /// <summary>
    /// Righe di cassa sotto la griglia, salvate in prospetto.CfoPagamenti con codici riservati (iniziano con «_», non sono voci di spesa):
    /// cassa iniziale del mese sul primo giorno lavorativo e le entrate del giorno, una riga per tipo (scelta di paolo 19/12/2026).
    /// Cassa prevista del giorno = cassa iniziale del giorno (il primo giorno quella del mese, poi la residua del giorno prima) + entrate;
    /// cassa residua dopo le spese = cassa prevista − uscite.
    /// </summary>
    public const string CassaIniziale = "_CASSA_INIZIALE";

    /// <summary>
    /// Castelletto anticipi (richiesta di paolo 19/12/2026): scaricamenti del giorno (scadenze delle fatture anticipate, una riga) e castelletto
    /// residuo (disponibile) al giorno prima del mese, scritto sul primo giorno lavorativo. Gli anticipi previsti = quota degli scaricamenti
    /// dall'anticipo precedente, il 3° giorno lavorativo, il 16 e il penultimo (<see cref="AnticipiPrevisti"/>); valgono come «Anticipi SDD» del giorno se la cella è vuota.
    /// Castelletto residuo del giorno = residuo del giorno prima + scaricamenti − anticipi.
    /// </summary>
    /// <summary>
    /// Totale dei bonifici in entrata del mese (codice riservato sul primo giorno lavorativo; regola di paolo 19/12/2026, per tutti i mesi):
    /// 20% il 2° giorno lavorativo, 50% il 10 del mese o il primo giorno lavorativo dopo, 30% il penultimo giorno lavorativo.
    /// Valgono come «Bonifici» del giorno dove la cella è vuota (<see cref="BonificiPrevisti"/>).
    /// </summary>
    public const string BonificiMese = "_BONIFICI_MESE";

    public static List<decimal> BonificiPrevisti(IReadOnlyList<DateTime> giorni, decimal totale)
    {
        var r = giorni.Select(_ => 0m).ToList();
        if (giorni.Count == 0 || totale == 0) return r;
        void Metti(int i, decimal q) { if (i >= 0 && i < r.Count) r[i] += q; }
        var q20 = Math.Round(totale * 0.20m, 2); var q50 = Math.Round(totale * 0.50m, 2);
        Metti(Math.Min(1, giorni.Count - 1), q20);
        var i10 = giorni.ToList().FindIndex(d => d.Day >= 10); Metti(i10 < 0 ? giorni.Count - 1 : i10, q50);
        Metti(Math.Max(giorni.Count - 2, 0), totale - q20 - q50);
        return r;
    }

    /// <summary>Totale delle carte di credito del mese (codice riservato sul primo giorno lavorativo; regola di paolo 19/12/2026): in parti uguali sui giorni lavorativi, l'ultimo prende i centesimi che restano (<see cref="CartePreviste"/>).</summary>
    public const string CarteMese = "_CARTE_MESE";

    public static List<decimal> CartePreviste(IReadOnlyList<DateTime> giorni, decimal totale)
    {
        if (giorni.Count == 0 || totale == 0) return giorni.Select(_ => 0m).ToList();
        var q = Math.Round(totale / giorni.Count, 2);
        return giorni.Select((_, i) => i < giorni.Count - 1 ? q : totale - q * (giorni.Count - 1)).ToList();
    }

    /// <summary>Totale degli incassi SDD del mese (codice riservato sul primo giorno lavorativo; regola di paolo 19/12/2026): in parti uguali sui martedì del mese (prima i lunedì, cambiato da paolo 19/12/2026),
    /// il martedì festivo passa al primo giorno lavorativo dopo; l'ultimo prende i centesimi che restano (<see cref="SddPrevisti"/>).</summary>
    public const string SddMese = "_SDD_MESE";

    /// <summary>Giorno della settimana degli incassi SDD (martedì, scelta di paolo 19/12/2026).</summary>
    public const DayOfWeek GiornoSdd = DayOfWeek.Tuesday;

    public static List<decimal> SddPrevisti(IReadOnlyList<DateTime> giorni, decimal totale)
    {
        var r = giorni.Select(_ => 0m).ToList();
        if (giorni.Count == 0 || totale == 0) return r;
        var m = giorni[0];
        var lunedi = Enumerable.Range(1, DateTime.DaysInMonth(m.Year, m.Month)).Select(d => new DateTime(m.Year, m.Month, d)).Where(d => d.DayOfWeek == GiornoSdd)
            .Select(d => { var i = giorni.ToList().FindIndex(g => g >= d); return i < 0 ? giorni.Count - 1 : i; }).ToList();
        var q = Math.Round(totale / lunedi.Count, 2);
        for (var k = 0; k < lunedi.Count; k++) r[lunedi[k]] += k < lunedi.Count - 1 ? q : totale - q * (lunedi.Count - 1);
        return r;
    }

    /// <summary>Indice del giorno lavorativo in cui entra un incasso ricorrente del giorno <paramref name="giorno"/>:
    /// quel giorno o il primo lavorativo dopo (31 in un mese di 30 giorni = l'ultimo del mese); oltre l'ultimo lavorativo, l'ultimo lavorativo.</summary>
    public static int GiornoRicorrente(IReadOnlyList<DateTime> giorni, int giorno)
    {
        if (giorni.Count == 0) return -1;
        var m = giorni[0];
        var d = new DateTime(m.Year, m.Month, Math.Clamp(giorno, 1, DateTime.DaysInMonth(m.Year, m.Month)));
        var i = giorni.ToList().FindIndex(g => g >= d);
        return i < 0 ? giorni.Count - 1 : i;
    }

    public static string? ValidaRicorrente(SalvaIncassoRicorrente r)
    {
        var n = Normalizza(r.nome);
        if (n.Length == 0) return "Scrivi il nome dell'incasso (es. il cliente).";
        if (n.Length > 100) return "Nome troppo lungo (massimo 100 caratteri).";
        if (r.giorno is not (>= 1 and <= 31)) return "Il giorno del mese va da 1 a 31.";
        if (r.importo is not { } x || x < 0 || x >= 1_000_000_000m) return "Scrivi l'importo mensile in euro (0 per togliere l'incasso).";
        return null;
    }

    public static async Task<List<IncassoRicorrente>> RicorrentiAsync(Db db)
    {
        using var c = await db.ApriAsync();
        return (await c.QueryAsync<IncassoRicorrente>(
            "SELECT id, codice, nome, CAST(giorno AS INT) AS giorno, importo FROM prospetto.CfoIncassiRicorrenti WHERE attivo = 1 ORDER BY giorno, id")).ToList();
    }

    /// <summary>Aggiunge l'incasso o, se c'è già uno con lo stesso nome e lo stesso giorno, ne cambia l'importo (0 = tolto, attivo = 0); la modifica resta nello storico.
    /// Restituisce l'incasso e se è nuovo.</summary>
    public static async Task<(int id, bool nuovo)> SalvaRicorrenteAsync(Db db, SalvaIncassoRicorrente r, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        var nome = Normalizza(r.nome); var giorno = r.giorno!.Value; var importo = r.importo!.Value; var attivo = importo > 0;
        var prima = await c.QueryFirstOrDefaultAsync<(int id, int giorno, decimal importo, bool attivo)>(
            "SELECT TOP 1 id, CAST(giorno AS INT), importo, attivo FROM prospetto.CfoIncassiRicorrenti WITH (UPDLOCK) WHERE nome = @nome AND giorno = @giorno ORDER BY attivo DESC, id",
            new { nome, giorno }, tx);
        if (prima.id == 0)
        {
            if (!attivo) { tx.Rollback(); return (0, false); }
            var id = await c.ExecuteScalarAsync<int>("INSERT INTO prospetto.CfoIncassiRicorrenti (nome, giorno, importo, creatoDa) OUTPUT INSERTED.id VALUES (@nome, @giorno, @importo, @utente)",
                new { nome, giorno, importo, utente }, tx);
            tx.Commit(); return (id, true);
        }
        await c.ExecuteAsync("UPDATE prospetto.CfoIncassiRicorrenti SET importo = CASE WHEN @attivo = 1 THEN @importo ELSE importo END, attivo = @attivo WHERE id = @id",
            new { prima.id, importo, attivo }, tx);
        await c.ExecuteAsync(@"INSERT INTO prospetto.CfoIncassiRicorrentiStorico (ricorrenteId, giornoPrima, importoPrima, attivoPrima, giornoDopo, importoDopo, attivoDopo, modificatoDa)
            VALUES (@id, @g, @ip, @ap, @g, @importo, @attivo, @utente)", new { prima.id, g = giorno, ip = prima.importo, ap = prima.attivo, importo, attivo, utente }, tx);
        tx.Commit(); return (prima.id, false);
    }

    /// <summary>Voce della griglia che riceve le rate dei finanziamenti dal piano di IFM (richiesta di paolo 19/12/2026).</summary>
    public const string VoceFinanziamenti = "FINANZIAMENTI";

    /// <summary>Indice del giorno lavorativo in cui si paga una rata secondo la «scadenza_rata» di IFM: «N del mese» = giorno N o il primo lavorativo dopo;
    /// tutto il resto («fine mese», «fine trimestre», «semestrale»: il piano ha già la rata solo nei mesi in cui scade) = ultimo giorno lavorativo.</summary>
    public static int GiornoScadenza(IReadOnlyList<DateTime> giorni, string? scadenza)
    {
        if (giorni.Count == 0) return -1;
        var m = System.Text.RegularExpressions.Regex.Match(scadenza ?? "", @"(\d{1,2})\s*(del|di ogni)?\s*mese", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, out var g) && g is >= 1 and <= 31 ? GiornoRicorrente(giorni, g) : giorni.Count - 1;
    }

    /// <summary>Rate dei finanziamenti del mese dal piano di IFM (ifm.RateFinanziamenti + ifm.Finanziamenti), per giorno lavorativo di scadenza, con il dettaglio per finanziamento.
    /// Vuoto se le tabelle di IFM non ci sono. Le tabelle ifm.* non cambiano.</summary>
    public static async Task<Dictionary<DateTime, (decimal totale, Dictionary<string, decimal> dettaglio)>> RateIfmAsync(Db db, DateTime mese)
    {
        var r = new Dictionary<DateTime, (decimal totale, Dictionary<string, decimal> dettaglio)>();
        using var c = await db.ApriAsync();
        if (await c.ExecuteScalarAsync<int>("SELECT CASE WHEN OBJECT_ID(N'ifm.Finanziamenti') IS NULL OR OBJECT_ID(N'ifm.RateFinanziamenti') IS NULL THEN 0 ELSE 1 END") == 0) return r;
        var dal = new DateTime(mese.Year, mese.Month, 1);
        var righe = await c.QueryAsync<(string? id, decimal rata, string? banca, string? scadenza)>(
            @"SELECT r.id_finanziamento, CAST(ABS(r.rata) AS DECIMAL(15,2)), f.banca, f.scadenza_rata FROM ifm.RateFinanziamenti r
              LEFT JOIN ifm.Finanziamenti f ON f.id = r.id_finanziamento
              WHERE r.mese >= @dal AND r.mese < @al AND r.rata IS NOT NULL AND r.rata <> 0", new { dal, al = dal.AddMonths(1) });
        var giorni = GiorniLavorativi(mese);
        foreach (var x in righe)
        {
            var i = GiornoScadenza(giorni, x.scadenza); if (i < 0) continue;
            var d = giorni[i];
            if (!r.TryGetValue(d, out var v)) v = (0m, new Dictionary<string, decimal>());
            var nome = $"{x.banca ?? "?"} {x.id}".Trim();
            v.dettaglio[nome] = v.dettaglio.GetValueOrDefault(nome) + x.rata;
            r[d] = (v.totale + x.rata, v.dettaglio);
        }
        return r;
    }

    /// <summary>Voce della griglia riempita da IFM: voci di ifm.CostiMensili (modelli LIKE), riga della tesoreria giornaliera di IFM e giorno di pagamento
    /// quando la tesoreria non copre il mese (1 = primo giorno lavorativo, 0 = ultimo, altrimenti quel giorno o il primo lavorativo dopo).</summary>
    public sealed record CostoIfm(string voce, string[] vociIfm, string? codiceTesoreria, int giorno);

    /// <summary>Voci che si riempiono da IFM dove la cella è vuota (richieste di paolo 19/12/2026: GRENKE ed erario).
    /// Prima la tesoreria giornaliera di IFM (ifm.TesoreriaPrevisione con le celle modificate di ifm.TesoreriaCelle), giorno per giorno;
    /// se per il mese non ha importi, il costo del mese di ifm.CostiMensili nel giorno indicato (oneri il 16, rate a fine mese; l'F24 del 16 non si riempie: si paga con il credito d'imposta, scelta di paolo 19/12/2026).</summary>
    public static readonly CostoIfm[] CostiIfm =
    [
        new("GRENKE", ["GRENKE"], "u_grenke", 1),
        new("ERARIO_ROTTAMAZIONE", ["ERARIO ROTTAMAZIONE"], "u_erario_rottamazione", 0),
        new("ERARIO_RATEIZZAZIONE", ["ERARIO RATEIZZAZIONE"], "u_erario_rateizzazione", 0),
        new("ERARIO_RATEIZZAZIONE_2729", ["ERARIO RATEIZZAZIONE 2026%"], "u_erario_rateizzazione_2027_2029", 0),
        new("ONERI_REGOLATORI", ["ONERI REGOLATORI"], null, 16),
    ];

    /// <summary>Indice del giorno lavorativo per un costo mensile: 1 = primo, 0 = ultimo, altrimenti quel giorno o il primo lavorativo dopo.</summary>
    public static int GiornoCosto(IReadOnlyList<DateTime> giorni, int giorno) =>
        giorni.Count == 0 ? -1 : giorno == 0 ? giorni.Count - 1 : giorno == 1 ? 0 : GiornoRicorrente(giorni, giorno);

    /// <summary>Importi da IFM per le voci di <see cref="CostiIfm"/> nel mese: voce → (fonte, importo per giorno lavorativo). Le tabelle ifm.* non cambiano.</summary>
    public static async Task<Dictionary<string, (string fonte, Dictionary<DateTime, Dictionary<string, decimal>> giorni)>> CostiIfmAsync(Db db, DateTime mese)
    {
        var r = new Dictionary<string, (string fonte, Dictionary<DateTime, Dictionary<string, decimal>> giorni)>();
        var giorni = GiorniLavorativi(mese);
        if (giorni.Count == 0) return r;
        // scadenze con le date esatte (ifm.Scadenze): per le voci del lotto vale solo il lotto
        var scad = await ScadenzeIfm.PerMeseAsync(db, mese);
        if (scad is not null)
            foreach (var (voce, g) in scad.Where(x => x.Value.Count > 0)) r[voce] = ("scadenze con le date esatte", g);
        using var c = await db.ApriAsync();
        var dal = new DateTime(mese.Year, mese.Month, 1); var al = dal.AddMonths(1);
        var haTes = await c.ExecuteScalarAsync<int>("SELECT CASE WHEN OBJECT_ID(N'ifm.TesoreriaPrevisione') IS NULL THEN 0 ELSE 1 END") == 1;
        var haCelle = await c.ExecuteScalarAsync<int>("SELECT CASE WHEN OBJECT_ID(N'ifm.TesoreriaCelle') IS NULL THEN 0 ELSE 1 END") == 1;
        var haCosti = await c.ExecuteScalarAsync<int>("SELECT CASE WHEN OBJECT_ID(N'ifm.CostiMensili') IS NULL THEN 0 ELSE 1 END") == 1;
        // un giorno non lavorativo passa al primo lavorativo dopo (o all'ultimo del mese)
        DateTime Lav(DateTime d) { var i = giorni.FindIndex(g => g >= d.Date); return giorni[i < 0 ? giorni.Count - 1 : i]; }
        foreach (var v in CostiIfm)
        {
            if (scad is not null && scad.ContainsKey(v.voce)) continue;
            var g = new Dictionary<DateTime, decimal>();
            if (v.codiceTesoreria is { } cod && haTes)
            {
                var prev = (await c.QueryAsync<(DateTime data, decimal importo)>(
                    "SELECT data, CAST(SUM(ABS(importo)) AS DECIMAL(15,2)) FROM ifm.TesoreriaPrevisione WHERE codice = @cod AND data >= @dal AND data < @al AND importo IS NOT NULL GROUP BY data",
                    new { cod, dal, al })).ToDictionary(x => x.data.Date, x => x.importo);
                if (haCelle)
                    foreach (var x in await c.QueryAsync<(DateTime data, decimal valore)>(
                        "SELECT Data, ABS(Valore) FROM ifm.TesoreriaCelle WHERE Codice = @cod AND Data >= @dal AND Data < @al", new { cod, dal, al }))
                        prev[x.data.Date] = x.valore;
                foreach (var (d, x) in prev.Where(x => x.Value != 0)) g[Lav(d)] = g.GetValueOrDefault(Lav(d)) + x;
                if (g.Count > 0) { r[v.voce] = ("tesoreria giornaliera di IFM", g.ToDictionary(x => x.Key, x => new Dictionary<string, decimal> { [x.Key.ToString("dd/MM/yyyy")] = x.Value })); continue; }
            }
            if (!haCosti) continue;
            decimal tot = 0;
            foreach (var modello in v.vociIfm)
                tot += await c.ExecuteScalarAsync<decimal?>(
                    "SELECT CAST(SUM(ABS(importo)) AS DECIMAL(15,2)) FROM ifm.CostiMensili WHERE voce LIKE @modello AND mese >= @dal AND mese < @al AND importo IS NOT NULL",
                    new { modello, dal, al }) ?? 0m;
            if (tot > 0) r[v.voce] = ($"costo del mese in IFM ({(v.giorno == 0 ? "ultimo giorno lavorativo" : v.giorno == 1 ? "primo giorno lavorativo" : $"il {v.giorno}")})", new() { [giorni[GiornoCosto(giorni, v.giorno)]] = new() { ["costo del mese"] = tot } });
        }
        return r;
    }

    public const string CastellettoIniziale = "_CAST_INIZIALE", Scaricamenti = "_CAST_SCARICO", AnticipiSdd = "_ENT_ANTICIPI_SDD";
    /// <summary>Quota degli scaricamenti che si anticipa (scelta di paolo 19/12/2026: 98%, per usare meno gli SBF).</summary>
    public const decimal QuotaAnticipo = 0.98m;
    /// <summary>Codice riservato (in prospetto.CfoPagamentiTarget, per mese, solo ADMIN) della quota anticipata in %, al posto del 98% predefinito (richiesta di paolo 19/12/2026).</summary>
    public const string QuotaAnticipoCodice = "_QUOTA_ANTICIPO";
    /// <summary>Quota anticipata massima in %: può superare il 100% (scelta di paolo 19/12/2026); 1000 solo come limite agli errori di battitura.</summary>
    public const decimal QuotaAnticipoMassima = 1000m;
    public static decimal Quota(IReadOnlyDictionary<string, decimal> target) => target.TryGetValue(QuotaAnticipoCodice, out var q) ? q / 100m : QuotaAnticipo;

    /// <summary>
    /// Giorni degli anticipi SDD del mese (regola di paolo 19/12/2026): il 3° giorno lavorativo, il 16 (o il primo giorno lavorativo dopo)
    /// e il penultimo giorno lavorativo. Restituisce gli indici nei giorni lavorativi, in ordine e senza doppioni.
    /// </summary>
    public static List<int> GiorniAnticipi(IReadOnlyList<DateTime> giorni)
    {
        var l = giorni.ToList();
        var r = new List<int> { 2, l.FindIndex(d => d.Day >= 16), l.Count - 2 };
        return r.Where(i => i > 0 && i < l.Count).Distinct().Order().ToList();
    }

    /// <summary>
    /// Anticipi previsti: in ogni giorno di <see cref="GiorniAnticipi"/> la quota degli scaricamenti dal giorno dell'anticipo precedente
    /// (compreso; il primo dall'inizio del mese) al giorno prima. Ogni scaricamento si anticipa una volta sola; quelli dal penultimo giorno in poi restano nel castelletto.
    /// </summary>
    public static List<decimal> AnticipiPrevisti(IReadOnlyList<decimal> scaricamenti, IReadOnlyList<int> giorniAnticipo, decimal quota = QuotaAnticipo)
    {
        var r = scaricamenti.Select(_ => 0m).ToList();
        var prima = 0;
        foreach (var a in giorniAnticipo.Where(i => i > 0 && i < scaricamenti.Count).Order())
        {
            r[a] = Math.Round(scaricamenti.Skip(prima).Take(a - prima).Sum() * quota, 2);
            prima = a;
        }
        return r;
    }

    public static readonly VocePagamento[] Entrate =
    [
        new("_ENT_SDD", "Incassi SDD", "Entrate"), new("_ENT_ANTICIPI_SDD", "Anticipi SDD", "Entrate"), new("_ENT_BONIFICI", "Bonifici", "Entrate"),
        new("_ENT_CARTE", "Carte di credito", "Entrate"), new("_ENT_NON_ORDINARIE", "Entrate non ordinarie (es. vendite immobiliari)", "Entrate"),
        new("_ENT_TITOLI", "Alienazione di titoli", "Entrate"), new("_ENT_FIN_SOCI", "Finanziamenti soci", "Entrate"),
    ];

    /// <summary>Cassa residua dopo le spese, giorno per giorno.</summary>
    public static List<decimal> CassaResidua(decimal cassaIniziale, IReadOnlyList<decimal> entrate, IReadOnlyList<decimal> uscite)
    {
        var r = new List<decimal>(); var c = cassaIniziale;
        for (var i = 0; i < uscite.Count; i++) { c += (i < entrate.Count ? entrate[i] : 0) - uscite[i]; r.Add(c); }
        return r;
    }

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

    /// <summary>Gruppi nell'ordine della griglia.</summary>
    public static IReadOnlyList<string> Gruppi => Voci.Select(v => v.gruppo).Distinct().ToList();

    /// <summary>Voci della griglia: quelle dello schema più i fornitori aggiunti dalla pagina, in fondo al loro gruppo (in ordine di inserimento).</summary>
    public static List<VocePagamento> Unisci(IEnumerable<VocePagamento> aggiunte)
    {
        var agg = aggiunte.ToList();
        var gruppi = Gruppi.Concat(agg.Select(a => a.gruppo)).Distinct().ToList();
        return gruppi.SelectMany(g => Voci.Where(v => v.gruppo == g).Concat(agg.Where(a => a.gruppo == g))).ToList();
    }

    public static async Task<List<VocePagamento>> VociAsync(Db db)
    {
        using var c = await db.ApriAsync();
        var agg = await c.QueryAsync<VocePagamento>("SELECT codice, nome, gruppo FROM prospetto.CfoPagamentiFornitori ORDER BY id");
        return Unisci(agg);
    }

    /// <summary>Controlla un nuovo fornitore: nome non vuoto e non già presente (maiuscole e spazi non contano), gruppo tra quelli della griglia.</summary>
    public static string? ValidaFornitore(string? nome, string? gruppo, IEnumerable<VocePagamento> voci)
    {
        var n = Normalizza(nome);
        if (n.Length == 0) return "Scrivi il nome del fornitore.";
        if (n.Length > 100) return "Nome del fornitore troppo lungo (massimo 100 caratteri).";
        if (gruppo is null || !Gruppi.Contains(gruppo)) return "Scegli il gruppo del fornitore.";
        if (voci.Any(v => string.Equals(Normalizza(v.nome), n, StringComparison.OrdinalIgnoreCase))) return $"«{n}» c'è già nella griglia.";
        return null;
    }

    public static string Normalizza(string? nome) => System.Text.RegularExpressions.Regex.Replace(nome ?? "", @"\s+", " ").Trim();

    public static async Task<VocePagamento> AggiungiFornitoreAsync(Db db, string nome, string gruppo, string utente)
    {
        using var c = await db.ApriAsync();
        var codice = await c.ExecuteScalarAsync<string>(
            "INSERT INTO prospetto.CfoPagamentiFornitori (nome, gruppo, creatoDa) OUTPUT INSERTED.codice VALUES (@nome, @gruppo, @utente)",
            new { nome = Normalizza(nome), gruppo, utente });
        return new VocePagamento(codice!, Normalizza(nome), gruppo);
    }

    public static string? Valida(SalvaPagamenti req, DateTime mese, IEnumerable<VocePagamento> voci, IEnumerable<string>? ricorrenti = null)
    {
        var giorni = GiorniLavorativi(mese).ToHashSet();
        var codici = voci.Select(v => v.codice).Concat(Entrate.Select(e => e.codice)).Append(Scaricamenti).Concat(ricorrenti ?? []).ToHashSet();
        var primo = giorni.Count > 0 ? giorni.Min() : default;
        foreach (var i in req.importi ?? [])
        {
            if (!giorni.Contains(i.data.Date)) return $"Il {i.data:dd/MM/yyyy} non è un giorno lavorativo del mese.";
            if (i.voce is CassaIniziale or CastellettoIniziale or BonificiMese or CarteMese or SddMese) { if (i.data.Date != primo) return "Cassa, castelletto iniziale e totali del mese vanno sul primo giorno lavorativo del mese."; continue; }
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

    /// <summary>Codice riservato del target massimo sulla spesa totale del mese (richiesta di paolo 19/12/2026), insieme ai target delle singole voci.</summary>
    public const string TargetTotale = "_TOTALE_MESE";

    public static string? ValidaTarget(SalvaTarget req, IEnumerable<VocePagamento> voci)
    {
        var codici = voci.Select(v => v.codice).Append(TargetTotale).Append(QuotaAnticipoCodice).ToHashSet();
        foreach (var t in req.target ?? [])
        {
            if (!codici.Contains(t.voce)) return $"Voce sconosciuta: {t.voce}.";
            if (t.voce == QuotaAnticipoCodice) { if (t.importo is { } p && (p < 0 || p > QuotaAnticipoMassima)) return "La quota anticipata va da 0 a 1000%."; continue; }
            if (t.importo is { } x && (x < 0 || x >= 1_000_000_000m)) return $"Target non valido per {t.voce}: scrivi un importo positivo.";
        }
        return null;
    }

    public static async Task<Dictionary<string, decimal>> TargetAsync(Db db, DateTime mese)
    {
        using var c = await db.ApriAsync();
        return (await c.QueryAsync<(string voce, decimal importo)>(
            "SELECT voce, importo FROM prospetto.CfoPagamentiTarget WHERE mese = @mese AND importo IS NOT NULL", new { mese = new DateTime(mese.Year, mese.Month, 1) }))
            .ToDictionary(x => x.voce, x => x.importo);
    }

    /// <summary>Salva i target cambiati del mese (aggiorna o aggiunge; tolto = NULL) con lo storico. Restituisce quanti sono cambiati.</summary>
    public static async Task<int> SalvaTargetAsync(Db db, DateTime mese, IEnumerable<TargetVoce> target, string utente)
    {
        using var c = await db.ApriAsync();
        using var tx = c.BeginTransaction();
        var m = new DateTime(mese.Year, mese.Month, 1); var cambiati = 0;
        foreach (var t in target)
        {
            var dato = new { mese = m, t.voce, importo = t.importo is { } x ? Math.Round(x, 2) : (decimal?)null, utente };
            var prima = await c.QueryFirstOrDefaultAsync<(bool esiste, decimal? importo)>(
                "SELECT CAST(1 AS bit), importo FROM prospetto.CfoPagamentiTarget WITH (UPDLOCK, HOLDLOCK) WHERE mese = @mese AND voce = @voce", dato, tx);
            if ((prima.esiste && prima.importo == dato.importo) || (!prima.esiste && dato.importo is null)) continue;
            if (prima.esiste)
                await c.ExecuteAsync("UPDATE prospetto.CfoPagamentiTarget SET importo = @importo, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente WHERE mese = @mese AND voce = @voce", dato, tx);
            else
                await c.ExecuteAsync("INSERT INTO prospetto.CfoPagamentiTarget (mese, voce, importo, aggiornatoDa) VALUES (@mese, @voce, @importo, @utente)", dato, tx);
            await c.ExecuteAsync("INSERT INTO prospetto.CfoPagamentiTargetStorico (mese, voce, prima, dopo, modificatoDa) VALUES (@mese, @voce, @prima, @importo, @utente)",
                new { dato.mese, dato.voce, prima = prima.importo, dato.importo, utente }, tx);
            cambiati++;
        }
        tx.Commit();
        return cambiati;
    }
}
