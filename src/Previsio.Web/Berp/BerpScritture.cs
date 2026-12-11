using System.Data;
using System.Text.Json;
using Dapper;

namespace Previsio.Web.Berp;

/// <summary>
/// Scrittura in prima nota dentro una transazione già aperta: la usano le operazioni che oltre alla registrazione
/// aggiornano altri documenti (incassi, F24, liquidazioni, fatture), così o si salva tutto o niente.
/// </summary>
public static class Scritture
{
    public sealed record Riga(int ContoId, decimal Dare, decimal Avere, int? AnagraficaId = null, string? Descrizione = null);
    public sealed record Iva(string Codice, string TipoRegistro, decimal Imponibile, decimal Imposta, decimal Indetraibile = 0, bool Split = false, bool ReverseCharge = false);
    public sealed record Testata(DateTime Data, string Causale, string Descrizione, string Origine, int? AnagraficaId = null,
        string? NumeroDocumento = null, DateTime? DataDocumento = null, int? RegistroIVAId = null, DateTime? DataCompetenzaIVA = null);

    public static async Task<int> ScriviAsync(IDbConnection c, IDbTransaction tx, string utente, Testata t, IEnumerable<Riga> righe, IEnumerable<Iva>? iva = null)
    {
        var rr = righe.Select(r => r with { Dare = B.R2(r.Dare), Avere = B.R2(r.Avere) })
                      .Select(r => r.Dare < 0 || r.Avere < 0 ? r with { Dare = Math.Max(0, r.Dare) - Math.Min(0, r.Avere), Avere = Math.Max(0, r.Avere) - Math.Min(0, r.Dare) } : r)
                      .Where(r => r.Dare != 0 || r.Avere != 0).ToList();
        if (rr.Count < 2) throw new ErroreBerp("La registrazione non ha importi.");
        var dare = rr.Sum(r => r.Dare); var avere = rr.Sum(r => r.Avere);
        if (dare != avere) throw new ErroreBerp($"La registrazione non quadra: dare {dare:N2}, avere {avere:N2}.");
        if (await c.ExecuteScalarAsync<string?>("SELECT stato FROM berp.Esercizi WHERE anno = @a", new { a = t.Data.Year }, tx) == "C")
            throw new ErroreBerp($"L'esercizio {t.Data.Year} è chiuso.");
        if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.Causali WHERE codice = @c", new { c = t.Causale }, tx) == 0)
            throw new ErroreBerp($"Manca la causale {t.Causale} nella tabella delle causali.");
        var conti = (await c.QueryAsync<(int id, string codice, bool movimentabile, bool attivo)>("SELECT id, codice, movimentabile, attivo FROM berp.Conti", transaction: tx)).ToDictionary(x => x.id);
        // dall'esercizio del piano dei conti nuovo un conto del piano precedente diventa il suo conto nuovo (berp.RaccordoConti)
        var traduzioni = await Previsio.Core.Berp.PianoConti.TraduzioniAsync(c, tx, t.Data.Year);
        if (traduzioni.Count > 0) rr = rr.Select(r => traduzioni.TryGetValue(r.ContoId, out var n) ? r with { ContoId = n } : r).ToList();
        foreach (var r in rr)
        {
            if (!conti.TryGetValue(r.ContoId, out var k)) throw new ErroreBerp($"Conto {r.ContoId} inesistente: controlla i parametri.");
            if (!k.movimentabile || !k.attivo) throw new ErroreBerp($"Il conto {k.codice} non è movimentabile.");
        }
        var id = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(id), 0) + 1 FROM berp.Movimenti WITH (UPDLOCK, HOLDLOCK)", transaction: tx);
        var numero = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(numeroRegistrazione), 0) + 1 FROM berp.Movimenti WHERE anno = @a", new { a = t.Data.Year }, tx);
        int? protocollo = null;
        if (t.RegistroIVAId is not null)
            protocollo = await c.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(protocollo), 0) + 1 FROM berp.Movimenti WHERE anno = @a AND registroIVAId = @r",
                new { a = t.Data.Year, r = t.RegistroIVAId }, tx);
        await c.ExecuteAsync(@"INSERT INTO berp.Movimenti (id, anno, numeroRegistrazione, dataRegistrazione, causaleCodice, descrizione, anagraficaId, ragioneSociale,
                numeroDocumento, dataDocumento, protocollo, registroIVAId, dataCompetenzaIVA, totale, origine, creatoDa)
            VALUES (@id, @anno, @numero, @data, @causale, @descr, @ana, (SELECT ragioneSociale FROM berp.Anagrafiche WHERE id = @ana),
                @ndoc, @ddoc, @protocollo, @reg, @dciva, @tot, @origine, @utente)",
            new
            {
                id, anno = t.Data.Year, numero, data = t.Data.Date, causale = t.Causale, descr = Taglia(t.Descrizione, 500), ana = t.AnagraficaId,
                ndoc = t.NumeroDocumento, ddoc = t.DataDocumento, protocollo, reg = t.RegistroIVAId,
                dciva = t.RegistroIVAId is null ? (DateTime?)null : (t.DataCompetenzaIVA ?? t.Data.Date), tot = dare, origine = t.Origine, utente
            }, tx);
        var n = 0;
        foreach (var r in rr)
            await c.ExecuteAsync("INSERT INTO berp.MovimentiRighe (movimentoId, riga, conto, anagraficaId, dare, avere, descrizione) VALUES (@id, @n, @conto, @ana, @dare, @avere, @descr)",
                new { id, n = ++n, conto = conti[r.ContoId].codice, ana = r.AnagraficaId, dare = r.Dare, avere = r.Avere, descr = Taglia(r.Descrizione, 500) }, tx);
        if (iva is not null)
        {
            var registro = await c.ExecuteScalarAsync<string?>("SELECT codice FROM berp.RegistriIva WHERE id = @id", new { id = t.RegistroIVAId }, tx);
            var k = 0;
            foreach (var i in iva)
                await c.ExecuteAsync(@"INSERT INTO berp.MovimentiIva (movimentoId, riga, registro, tipoRegistro, codiceIva, imponibile, imposta, impostaIndetraibile, split, reverseCharge)
                    VALUES (@id, @k, @registro, @tipo, @codice, @imp, @iva, @ind, @split, @rc)",
                    new { id, k = ++k, registro, tipo = i.TipoRegistro, codice = i.Codice, imp = B.R2(i.Imponibile), iva = B.R2(i.Imposta), ind = B.R2(i.Indetraibile), split = i.Split, rc = i.ReverseCharge }, tx);
        }
        return id;
    }

    /// <summary>Conto indicato nei parametri dell'azienda (es. contoClientiId).</summary>
    public static async Task<int> ContoParametroAsync(IDbConnection c, IDbTransaction tx, string chiave, string descrizione)
    {
        var dati = await c.ExecuteScalarAsync<string?>("SELECT dati FROM berp.Parametri WHERE id = 1", transaction: tx);
        if (dati is not null)
        {
            using var d = JsonDocument.Parse(dati);
            if (B.I(d.RootElement, chiave) is { } id) return id;
        }
        throw new ErroreBerp($"Indica il conto {descrizione} in Impostazioni › Parametri.");
    }

    public static async Task<int> ContoBancaAsync(IDbConnection c, IDbTransaction tx, int? bancaId)
    {
        var b = await c.QueryFirstOrDefaultAsync<(string descrizione, int? contoId)>("SELECT descrizione, contoId FROM berp.Banche WHERE id = @id", new { id = bancaId }, tx);
        if (b.descrizione is null) throw new ErroreBerp("Scegli la banca.");
        return b.contoId ?? throw new ErroreBerp($"La banca {b.descrizione} non ha il conto contabile collegato (Tabelle › Banche).");
    }

    public static DateTime Data(JsonElement e, string nome, string messaggio) =>
        DateTime.TryParse(B.S(e, nome), out var d) ? d.Date : throw new ErroreBerp(messaggio);

    static string? Taglia(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
