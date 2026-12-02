using Dapper;
using Previsio.Core.Data;

namespace Previsio.Core.Ifm;

/// <summary>
/// Cruscotto IFM (pianificazione finanziaria Active Network): operazioni che si intende compiere,
/// confrontate con le previsioni nella pagina "Analisi prospettica". Progetto distinto dal comparatore:
/// le tabelle stanno nello schema SQL <c>ifm</c>.
/// </summary>
public sealed record OperazionePianificata
{
    public long Id { get; init; }
    public DateTime Data { get; init; }
    public string Descrizione { get; init; } = "";
    /// <summary>uscita | entrata | finanziamento | rimborso</summary>
    public string Tipo { get; init; } = "uscita";
    public decimal Importo { get; init; }
    /// <summary>Voce del piano collegata (facoltativa).</summary>
    public string? Voce { get; init; }
    /// <summary>aggiuntiva | rettifica (sostituisce la previsione della voce nel mese)</summary>
    public string Natura { get; init; } = "aggiuntiva";
    public int Ripetizioni { get; init; } = 1;
    public string? Note { get; init; }
    public string? CreataDa { get; init; }
    public DateTime CreataIl { get; init; }
    public string? ModificataDa { get; init; }
    public DateTime? ModificataIl { get; init; }
}

public interface IOperazioniIfm
{
    /// <summary>Operazioni attive (non eliminate), in ordine di data.</summary>
    Task<IReadOnlyList<OperazionePianificata>> ElencoAsync();
    /// <summary>Inserisce (Id = 0) o aggiorna un'operazione; restituisce l'operazione salvata, o null se l'Id non esiste.</summary>
    Task<OperazionePianificata?> SalvaAsync(OperazionePianificata op, string utente);
    /// <summary>Eliminazione logica: la riga resta nel database con chi l'ha eliminata e quando.</summary>
    Task<bool> EliminaAsync(long id, string utente);
}

public static class RegoleOperazioniIfm
{
    public static readonly string[] Tipi = ["uscita", "entrata", "finanziamento", "rimborso"];
    public const decimal ImportoMassimo = 100_000_000m;

    /// <summary>Normalizza i campi e restituisce l'errore da mostrare, o null se l'operazione è valida.</summary>
    public static (OperazionePianificata Op, string? Errore) Valida(OperazionePianificata op)
    {
        var tipo = (op.Tipo ?? "").Trim().ToLowerInvariant();
        var cassa = tipo is "uscita" or "entrata";
        var n = op with
        {
            Tipo = tipo,
            Descrizione = (op.Descrizione ?? "").Trim(),
            Voce = cassa && !string.IsNullOrWhiteSpace(op.Voce) ? op.Voce.Trim() : null,
            Natura = cassa && op.Natura == "rettifica" && !string.IsNullOrWhiteSpace(op.Voce) ? "rettifica" : "aggiuntiva",
            Note = string.IsNullOrWhiteSpace(op.Note) ? null : op.Note.Trim(),
            Data = op.Data.Date,
            Importo = Math.Round(op.Importo, 2),
        };
        if (!Tipi.Contains(n.Tipo)) return (n, "Tipo non valido: uscita, entrata, finanziamento o rimborso.");
        if (n.Importo <= 0 || n.Importo > ImportoMassimo) return (n, "L'importo deve essere maggiore di zero.");
        if (n.Descrizione.Length is 0 or > 300) return (n, "Serve una descrizione (al massimo 300 caratteri).");
        if (n.Voce?.Length > 200 || n.Note?.Length > 1000) return (n, "Voce o note troppo lunghe.");
        if (n.Ripetizioni is < 1 or > 120) return (n, "Le ripetizioni vanno da 1 a 120 mesi.");
        if (n.Data.Year is < 2020 or > 2040) return (n, "Data non valida.");
        return (n, null);
    }
}

public sealed class SqlOperazioniIfm : IOperazioniIfm
{
    private const string Colonne = "Id, Data, Descrizione, Tipo, Importo, Voce, Natura, Ripetizioni, Note, CreataDa, CreataIl, ModificataDa, ModificataIl";
    private readonly Db _db;
    public SqlOperazioniIfm(Db db) => _db = db;

    public async Task<IReadOnlyList<OperazionePianificata>> ElencoAsync()
    {
        using var c = await _db.ApriAsync();
        return (await c.QueryAsync<OperazionePianificata>($"SELECT {Colonne} FROM ifm.OperazioniPianificate WHERE EliminataIl IS NULL ORDER BY Data, Id")).ToList();
    }

    public async Task<OperazionePianificata?> SalvaAsync(OperazionePianificata op, string utente)
    {
        using var c = await _db.ApriAsync();
        var p = new { op.Id, op.Data, op.Descrizione, op.Tipo, op.Importo, op.Voce, op.Natura, op.Ripetizioni, op.Note, utente };
        if (op.Id == 0)
            return await c.QueryFirstOrDefaultAsync<OperazionePianificata>($"""
                INSERT INTO ifm.OperazioniPianificate (Data, Descrizione, Tipo, Importo, Voce, Natura, Ripetizioni, Note, CreataDa)
                OUTPUT {string.Join(", ", Colonne.Split(", ").Select(x => "INSERTED." + x))}
                VALUES (@Data, @Descrizione, @Tipo, @Importo, @Voce, @Natura, @Ripetizioni, @Note, @utente)
                """, p);
        return await c.QueryFirstOrDefaultAsync<OperazionePianificata>($"""
            UPDATE ifm.OperazioniPianificate
               SET Data = @Data, Descrizione = @Descrizione, Tipo = @Tipo, Importo = @Importo, Voce = @Voce, Natura = @Natura,
                   Ripetizioni = @Ripetizioni, Note = @Note, ModificataDa = @utente, ModificataIl = SYSUTCDATETIME()
            OUTPUT {string.Join(", ", Colonne.Split(", ").Select(x => "INSERTED." + x))}
             WHERE Id = @Id AND EliminataIl IS NULL
            """, p);
    }

    public async Task<bool> EliminaAsync(long id, string utente)
    {
        using var c = await _db.ApriAsync();
        return await c.ExecuteAsync("UPDATE ifm.OperazioniPianificate SET EliminataDa = @utente, EliminataIl = SYSUTCDATETIME() WHERE Id = @id AND EliminataIl IS NULL", new { id, utente }) > 0;
    }
}

/// <summary>Per le prove senza database (Dati:Sorgente=json): le operazioni restano in memoria finché il sito è acceso.</summary>
public sealed class MemoriaOperazioniIfm : IOperazioniIfm
{
    private readonly List<OperazionePianificata> _ops = [];
    private long _prossimo = 1;
    private readonly Lock _lock = new();

    public Task<IReadOnlyList<OperazionePianificata>> ElencoAsync()
    {
        lock (_lock) return Task.FromResult<IReadOnlyList<OperazionePianificata>>(_ops.OrderBy(o => o.Data).ThenBy(o => o.Id).ToList());
    }

    public Task<OperazionePianificata?> SalvaAsync(OperazionePianificata op, string utente)
    {
        lock (_lock)
        {
            if (op.Id == 0)
            {
                var nuova = op with { Id = _prossimo++, CreataDa = utente, CreataIl = DateTime.UtcNow, ModificataDa = null, ModificataIl = null };
                _ops.Add(nuova);
                return Task.FromResult<OperazionePianificata?>(nuova);
            }
            var i = _ops.FindIndex(o => o.Id == op.Id);
            if (i < 0) return Task.FromResult<OperazionePianificata?>(null);
            var agg = op with { CreataDa = _ops[i].CreataDa, CreataIl = _ops[i].CreataIl, ModificataDa = utente, ModificataIl = DateTime.UtcNow };
            _ops[i] = agg;
            return Task.FromResult<OperazionePianificata?>(agg);
        }
    }

    public Task<bool> EliminaAsync(long id, string utente)
    {
        lock (_lock) return Task.FromResult(_ops.RemoveAll(o => o.Id == id) > 0);
    }
}
