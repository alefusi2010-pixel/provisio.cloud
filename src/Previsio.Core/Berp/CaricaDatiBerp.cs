using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.SqlClient;
using Previsio.Core.Data;

namespace Previsio.Core.Berp;

/// <summary>
/// Caricamento iniziale dei dati di BERP (estratti dall'anteprima, un file JSON per tabella) nello schema berp.
/// Regola ferma: si scrivono solo le tabelle VUOTE. Una tabella che contiene già righe non viene toccata,
/// e non si cancella né si aggiorna mai niente. Tutto avviene in una sola transazione: o entra tutto o niente.
/// </summary>
public sealed class CaricaDatiBerp
{
    readonly Db _db;
    readonly string _cartella;
    readonly Action<string> _log;
    public CaricaDatiBerp(Db db, string cartella, Action<string>? log = null) { _db = db; _cartella = cartella; _log = log ?? Console.WriteLine; }

    JsonArray Leggi(string nome)
    {
        var f = Path.Combine(_cartella, nome + ".json");
        if (!File.Exists(f)) throw new FileNotFoundException($"Manca il file {nome}.json nella cartella dei dati.", f);
        var n = JsonNode.Parse(File.ReadAllText(f));
        return n as JsonArray ?? new JsonArray(n);
    }

    static JsonObject O(JsonNode? n) => (JsonObject)n!;
    static string? Testo(JsonNode? n) => n?.ToJsonString();

    /// <summary>Le tabelle nell'ordine di caricamento, con le righe già trasformate nella forma delle colonne SQL.</summary>
    IEnumerable<(string tabella, Func<IEnumerable<JsonObject>> righe)> Piano()
    {
        IEnumerable<JsonObject> Tutte(string nome) => Leggi(nome).Select(O);
        IEnumerable<JsonObject> Con(string nome, Action<JsonObject> f) => Tutte(nome).Select(o => { f(o); return o; });

        yield return ("berp.Conti", () => Tutte("conti"));
        yield return ("berp.SchemaCee", () => Tutte("schemaCee"));
        yield return ("berp.CodiciIva", () => Tutte("codiciIva"));
        yield return ("berp.RegistriIva", () => Tutte("registriIva"));
        yield return ("berp.Causali", () => Tutte("causali"));
        yield return ("berp.Banche", () => Tutte("banche"));
        yield return ("berp.CondizioniPagamento", () => Con("condizioniPagamento", o => o["rate"] = Testo(o["rate"])));
        yield return ("berp.Parametri", () => Tutte("parametri").Select(p => new JsonObject { ["id"] = 1, ["dati"] = p.ToJsonString() }));
        yield return ("berp.Esercizi", () => Tutte("movimentiTestata").Select(m => (int)m["anno"]!).Distinct().Order().Select(a => new JsonObject { ["anno"] = a, ["stato"] = "A" }));
        yield return ("berp.Anagrafiche", () => Tutte("anagrafiche"));

        // prima nota: testata dall'elenco, righe e IVA dal dettaglio
        yield return ("berp.Movimenti", () =>
        {
            var registri = Tutte("registriIva").ToDictionary(r => (string)r["codice"]!, r => (int)r["id"]!);
            var dettaglio = Tutte("movimenti").ToDictionary(m => (int)m["id"]!);
            return Tutte("movimentiTestata").Select(t =>
            {
                if (dettaglio.TryGetValue((int)t["id"]!, out var d) && d["iva"] is JsonArray iva && iva.Count > 0
                    && iva[0]?["registro"]?.GetValue<string>() is { } reg && registri.TryGetValue(reg, out var rid))
                    t["registroIVAId"] = rid;
                t["dataCompetenzaIVA"] = t["dataRegistrazione"]?.DeepClone();
                return t;
            });
        });
        yield return ("berp.MovimentiRighe", () => Tutte("movimenti").SelectMany(m => ((JsonArray)m["righe"]!).Select((r, i) =>
        {
            var o = O(r).DeepClone().AsObject(); o["movimentoId"] = m["id"]!.DeepClone(); o["riga"] = i + 1; return o;
        })));
        yield return ("berp.MovimentiIva", () => Tutte("movimenti").SelectMany(m => ((JsonArray)m["iva"]!).Select((r, i) =>
        {
            var x = O(r);
            return new JsonObject
            {
                ["movimentoId"] = m["id"]!.DeepClone(), ["riga"] = i + 1, ["registro"] = x["registro"]?.DeepClone(), ["tipoRegistro"] = x["tipo"]?.DeepClone(),
                ["codiceIva"] = x["split"]?.GetValue<bool>() == true ? "22SP" : null,
                ["imponibile"] = x["imponibile"]?.DeepClone(), ["imposta"] = x["imposta"]?.DeepClone(), ["split"] = x["split"]?.DeepClone() ?? false,
                ["reverseCharge"] = x["rc"]?.DeepClone() ?? false, ["numeroDocumenti"] = x["n"]?.DeepClone(),
            };
        })));
        yield return ("berp.RegistroIvaStorico", () => Tutte("registroIva2025"));
        yield return ("berp.PrimaNotaStorico", () => Con("primaNota2025", o => o.Remove("id")));

        yield return ("berp.FattureAttive", () => Tutte("fattureAttive").Concat(Tutte("fattureAttiveCrm")).Concat(Tutte("fattureAttive2025")).Select(o =>
        {
            o.Remove("righe");
            o["riepilogo"] ??= false;
            o["numeroCompleto"] ??= o["numero"]?.ToString() ?? "";
            return o;
        }));
        yield return ("berp.FattureAttiveRighe", () => Tutte("fattureAttive").SelectMany(f => ((JsonArray?)f["righe"] ?? []).Select(r =>
        {
            var o = O(r).DeepClone().AsObject(); o["fatturaId"] = f["id"]!.DeepClone(); return o;
        })));
        yield return ("berp.FatturePassive", () => Tutte("fatturePassive").Select(o =>
        {
            o.Remove("riepiloghi");
            o["scadenzeDoc"] = o["scadenzeDoc"] is JsonArray a && a.Count > 0 ? a.ToJsonString() : null;
            return o;
        }));
        yield return ("berp.FatturePassiveRiepiloghi", () => Tutte("fatturePassive").SelectMany(f => ((JsonArray?)f["riepiloghi"] ?? []).Select(r =>
        {
            var o = O(r).DeepClone().AsObject(); o.Remove("id"); o["fatturaId"] = f["id"]!.DeepClone(); return o;
        })));
        yield return ("berp.Scadenze", () => Tutte("scadenze"));
        yield return ("berp.IbanFornitori", () => Tutte("ibanFornitori").SelectMany(m => m.Select(kv =>
        {
            var o = O(kv.Value).DeepClone().AsObject(); o["anagraficaId"] = int.Parse(kv.Key, CultureInfo.InvariantCulture); return o;
        })));
        yield return ("berp.Estratto", () => Tutte("estratto"));
        yield return ("berp.EstrattoProposte", () => Con("proposteEstratto", o => o["proposte"] = Testo(o["proposte"])));
        yield return ("berp.Connettori", () => Tutte("connettori"));

        yield return ("berp.Finanziamenti", () => Tutte("finanziamenti"));
        yield return ("berp.FinanziamentiVariazioni", () => Tutte("finanziamentiVariazioni"));
        yield return ("berp.FinanziamentiPiano", () => Tutte("finanziamentiPiano"));
        yield return ("berp.FinanziamentiStock", () => Tutte("finanziamentiStock").Select(s =>
        {
            var k = ((string)s["chiave"]!).Split('-');
            return new JsonObject { ["finanziamentoId"] = int.Parse(k[0]), ["anno"] = int.Parse(k[1]), ["stock"] = s["stock"]?.DeepClone(), ["nota"] = s["nota"]?.DeepClone() };
        }));
        yield return ("berp.LiquidazioniIva", () => Tutte("liquidazioni2025").Concat(Tutte("liquidazioni2026")).Select(o => { o.Remove("id"); return o; }));
        yield return ("berp.F24", () => Con("f24", o => o["righe"] = Testo(o["righe"])));
        yield return ("berp.SorgentiImport", () => Con("sorgentiImport", o => o["mappa"] = Testo(o["mappa"])));
    }

    public async Task<int> EseguiAsync(bool simulazione)
    {
        await using var c = (SqlConnection)await _db.ApriAsync();
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync();
        var totale = 0;
        foreach (var (tabella, righe) in Piano())
        {
            var esistenti = await c.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {tabella}", transaction: tx);
            if (esistenti > 0) { _log($"  {tabella}: contiene già {esistenti} righe, non toccata"); continue; }
            var dt = new DataTable();
            using (var cmd = new SqlCommand($"SELECT TOP 0 * FROM {tabella}", c, tx))
            using (var r = await cmd.ExecuteReaderAsync(CommandBehavior.SchemaOnly | CommandBehavior.KeyInfo))
                dt.Load(r);
            // i vincoli li controlla SQL Server: nel DataTable una chiave vuota (identità lasciata al server) sembrerebbe un doppione
            dt.PrimaryKey = null;
            dt.Constraints.Clear();
            foreach (DataColumn col in dt.Columns) { col.ReadOnly = false; col.AllowDBNull = true; col.AutoIncrement = false; col.Unique = false; }
            var identita = await c.ExecuteScalarAsync<string?>("SELECT name FROM sys.identity_columns WHERE object_id = OBJECT_ID(@t)", new { t = tabella }, tx);
            var conId = false;
            var n = 0;
            foreach (var o in righe())
            {
                var riga = dt.NewRow();
                foreach (DataColumn col in dt.Columns)
                {
                    if (!o.TryGetPropertyValue(col.ColumnName, out var v) || v is null) continue;
                    if (col.ColumnName == identita) conId = true;
                    riga[col] = Converti(v, col.DataType, tabella, col.ColumnName);
                }
                dt.Rows.Add(riga);
                n++;
            }
            if (n == 0) { _log($"  {tabella}: nessuna riga nel file"); continue; }
            // le colonne con un valore predefinito e lasciate vuote prendono il predefinito della tabella
            var predefiniti = (await c.QueryAsync<string>("SELECT c.name FROM sys.columns c WHERE c.object_id = OBJECT_ID(@t) AND c.default_object_id <> 0", new { t = tabella }, tx)).ToHashSet();
            foreach (DataColumn col in dt.Columns)
                if (predefiniti.Contains(col.ColumnName) && dt.AsEnumerable().Any(r => r.IsNull(col)))
                {
                    var def = await c.ExecuteScalarAsync<object?>($"SELECT TOP 1 {DefaultSql(col.DataType)}", transaction: tx);
                    var dflt = await c.ExecuteScalarAsync<string?>(@"SELECT d.definition FROM sys.columns c JOIN sys.default_constraints d ON d.object_id = c.default_object_id
                        WHERE c.object_id = OBJECT_ID(@t) AND c.name = @n", new { t = tabella, n = col.ColumnName }, tx);
                    var valore = dflt is null ? null : await c.ExecuteScalarAsync<object?>($"SELECT {dflt}", transaction: tx);
                    foreach (DataRow r in dt.Rows) if (r.IsNull(col) && valore is not null) r[col] = valore;
                }
            if (!simulazione)
            {
                using var bulk = new SqlBulkCopy(c, conId ? SqlBulkCopyOptions.KeepIdentity | SqlBulkCopyOptions.CheckConstraints : SqlBulkCopyOptions.CheckConstraints, tx)
                { DestinationTableName = tabella, BulkCopyTimeout = 0, BatchSize = 5000 };
                foreach (DataColumn col in dt.Columns)
                    if (col.ColumnName != identita || conId) bulk.ColumnMappings.Add(col.ColumnName, col.ColumnName);
                await bulk.WriteToServerAsync(dt);
                await c.ExecuteAsync("INSERT INTO berp.DatiCaricamenti (tabella, righe, origine, utente) VALUES (@tabella, @n, @origine, @utente)",
                    new { tabella, n, origine = Path.GetFullPath(_cartella), utente = Environment.UserName }, tx);
            }
            _log($"  {tabella}: {n} righe{(simulazione ? " (simulazione)" : "")}");
            totale += n;
        }
        if (simulazione) await tx.RollbackAsync(); else await tx.CommitAsync();
        return totale;
    }

    static string DefaultSql(Type t) => "NULL";

    static object Converti(JsonNode v, Type t, string tabella, string colonna)
    {
        try
        {
            if (v is JsonObject or JsonArray) return v.ToJsonString();
            // un valore letto dal file è già un JsonElement; uno impostato dal piano (testo, numero) no: passa per il testo JSON
            var e = v is JsonValue jv && jv.TryGetValue<JsonElement>(out var el) ? el : JsonSerializer.Deserialize<JsonElement>(v.ToJsonString());
            if (t == typeof(string)) return e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetRawText();
            if (t == typeof(bool)) return e.ValueKind == JsonValueKind.True || (e.ValueKind == JsonValueKind.Number && e.GetDecimal() != 0) || (e.ValueKind == JsonValueKind.String && e.GetString() is "1" or "true");
            if (t == typeof(DateTime))
                return DateTime.Parse(e.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal);
            if (t == typeof(TimeSpan)) return TimeSpan.Parse(e.GetString()!, CultureInfo.InvariantCulture);
            var num = e.ValueKind == JsonValueKind.String ? decimal.Parse(e.GetString()!, CultureInfo.InvariantCulture) : e.GetDecimal();
            if (t == typeof(decimal)) return num;
            if (t == typeof(int)) return (int)num;
            if (t == typeof(short)) return (short)num;
            if (t == typeof(byte)) return (byte)num;
            if (t == typeof(long)) return (long)num;
            if (t == typeof(double)) return (double)num;
            return e.ToString();
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException)
        {
            throw new InvalidDataException($"{tabella}.{colonna}: valore non valido '{v.ToJsonString()}' ({ex.Message})", ex);
        }
    }
}
