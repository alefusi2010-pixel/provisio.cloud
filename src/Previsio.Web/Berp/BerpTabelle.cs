using System.Text.Json;
using Dapper;
using Previsio.Core.Data;

namespace Previsio.Web.Berp;

/// <summary>Tabelle di base: piano dei conti, codici IVA, causali, registri, banche, condizioni di pagamento, parametri, cespiti.</summary>
public static class BerpTabelle
{
    /// <summary>Tabelle modificabili dalle impostazioni con le stesse chiamate (GET/POST/PUT/DELETE).</summary>
    static readonly Dictionary<string, (string tabella, string ordine, string[] json)> Generiche = new()
    {
        ["conti"] = ("berp.Conti", "codice", []),
        ["codici-iva"] = ("berp.CodiciIva", "codice", []),
        ["causali"] = ("berp.Causali", "codice", []),
        ["registri-iva"] = ("berp.RegistriIva", "id", []),
        ["banche"] = ("berp.Banche", "codice", []),
        ["condizioni-pagamento"] = ("berp.CondizioniPagamento", "id", ["rate"]),
        ["profili-estratto"] = ("berp.ProfiliEstratto", "id", []),
        ["categorie-cespiti"] = ("berp.CategorieCespiti", "codice", []),
        ["cespiti"] = ("berp.Cespiti", "codice", []),
    };

    static readonly Dictionary<string, HashSet<string>> ColonneCache = new();

    static async Task<HashSet<string>> Colonne(Db db, string tabella)
    {
        lock (ColonneCache) if (ColonneCache.TryGetValue(tabella, out var c)) return c;
        using var cn = await db.ApriAsync();
        var parti = tabella.Split('.');
        var l = (await cn.QueryAsync<string>(@"SELECT c.name FROM sys.columns c WHERE c.object_id = OBJECT_ID(@t)
            AND c.is_identity = 0 AND c.is_computed = 0", new { t = tabella })).ToHashSet(StringComparer.Ordinal);
        lock (ColonneCache) ColonneCache[tabella] = l;
        return l;
    }

    static object? Valore(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => v.GetDecimal(),
        JsonValueKind.String => v.GetString() is { Length: > 0 } s ? s : null,
        _ => v.GetRawText(),    // oggetti e liste (es. rate) si salvano come JSON
    };

    static async Task<IResult> Salva(Db db, string tabella, JsonElement corpo, int? id)
    {
        var colonne = await Colonne(db, tabella);
        var p = new DynamicParameters();
        var campi = new List<string>();
        foreach (var prop in corpo.EnumerateObject())
        {
            if (prop.Name == "id" || !colonne.Contains(prop.Name)) continue;
            campi.Add(prop.Name);
            p.Add(prop.Name, Valore(prop.Value));
        }
        if (campi.Count == 0) return B.Errore("Nessun campo da salvare.");
        using var c = await db.ApriAsync();
        if (id is null)
        {
            var sql = $"INSERT INTO {tabella} ({string.Join(", ", campi.Select(x => $"[{x}]"))}) OUTPUT INSERTED.id VALUES ({string.Join(", ", campi.Select(x => "@" + x))})";
            // le tabelle senza IDENTITY (anagrafiche) prendono il primo id libero
            if (colonne.Contains("id"))
            {
                p.Add("id", await c.ExecuteScalarAsync<int>($"SELECT COALESCE(MAX(id), 0) + 1 FROM {tabella}"));
                sql = $"INSERT INTO {tabella} ([id], {string.Join(", ", campi.Select(x => $"[{x}]"))}) OUTPUT INSERTED.id VALUES (@id, {string.Join(", ", campi.Select(x => "@" + x))})";
            }
            return Results.Json(new { id = await c.ExecuteScalarAsync<int>(sql, p) });
        }
        p.Add("id", id);
        var n = await c.ExecuteAsync($"UPDATE {tabella} SET {string.Join(", ", campi.Select(x => $"[{x}] = @{x}"))} WHERE id = @id", p);
        return n == 0 ? Results.NotFound() : Results.Json(new { id });
    }

    public static Task<IResult> SalvaGenerico(Db db, string tabella, JsonElement corpo, int? id) => B.Prova(() => Salva(db, tabella, corpo, id));

    public static void Mappa(RouteGroupBuilder api, RouteGroupBuilder scrivi, RouteGroupBuilder admin)
    {
        foreach (var (url, (tabella, ordine, json)) in Generiche)
        {
            api.MapGet("/" + url, async (Db db) => Results.Json(await B.Righe(db, $"SELECT * FROM {tabella} ORDER BY {ordine}", null, json)));
            scrivi.MapPost("/" + url, (JsonElement corpo, Db db) => B.Prova(() => Salva(db, tabella, corpo, null)));
            scrivi.MapPut("/" + url + "/{id:int}", (int id, JsonElement corpo, Db db) => B.Prova(() => Salva(db, tabella, corpo, id)));
            scrivi.MapDelete("/" + url + "/{id:int}", (int id, Db db) => B.Prova(async () =>
            {
                using var c = await db.ApriAsync();
                if (tabella == "berp.Conti")
                {
                    var codice = await c.ExecuteScalarAsync<string?>("SELECT codice FROM berp.Conti WHERE id = @id", new { id });
                    if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.MovimentiRighe WHERE conto = @codice", new { codice }) > 0)
                        throw new ErroreBerp("Il conto ha registrazioni: si può solo disattivare.");
                }
                await c.ExecuteAsync($"DELETE FROM {tabella} WHERE id = @id", new { id });
                return Results.Json(new { });
            }));
        }
        api.MapGet("/anagrafiche/{id:int}", async (int id, Db db) =>
            await B.Riga(db, "SELECT * FROM berp.Anagrafiche WHERE id = @id", new { id }) is { } r ? Results.Json(r) : Results.NotFound());
        api.MapGet("/condizioni-pagamento/complete", async (Db db) => Results.Json(await B.Righe(db, "SELECT * FROM berp.CondizioniPagamento ORDER BY id", null, "rate")));
        scrivi.MapPut("/condizioni-pagamento/{id:int}/rate", (int id, JsonElement corpo, Db db) => B.Prova(async () =>
        {
            var rate = corpo.ValueKind == JsonValueKind.Array ? corpo : corpo.TryGetProperty("rate", out var r) ? r : default;
            if (rate.ValueKind != JsonValueKind.Array) throw new ErroreBerp("Rate mancanti.");
            var tot = rate.EnumerateArray().Sum(x => B.D(x, "percentuale"));
            if (Math.Abs(tot - 100) > 0.01m) throw new ErroreBerp("Le percentuali delle rate devono fare 100.");
            using var c = await db.ApriAsync();
            await c.ExecuteAsync("UPDATE berp.CondizioniPagamento SET rate = @r WHERE id = @id", new { id, r = rate.GetRawText() });
            return Results.Json(new { });
        }));

        api.MapGet("/modalita-pagamento", () => Results.Json(ModalitaPagamento));
        api.MapGet("/tipi-documento", () => Results.Json(TipiDocumento));
        api.MapGet("/schema-cee", async (Db db) => Results.Json(await B.Righe(db, "SELECT * FROM berp.SchemaCee ORDER BY prospetto, ordine")));
        api.MapGet("/esercizi", async (Db db) => Results.Json(await B.Righe(db, "SELECT anno, stato FROM berp.Esercizi ORDER BY anno")));

        api.MapGet("/parametri", async (Db db) =>
        {
            using var c = await db.ApriAsync();
            var j = await c.ExecuteScalarAsync<string?>("SELECT dati FROM berp.Parametri WHERE id = 1");
            return j is null ? Results.Json(new { id = 1 }) : Results.Content(j, "application/json");
        });
        admin.MapPut("/parametri", async (JsonElement corpo, Db db) =>
        {
            using var c = await db.ApriAsync();
            await c.ExecuteAsync(@"MERGE berp.Parametri AS t USING (SELECT 1 AS id) AS s ON t.id = s.id
                WHEN MATCHED THEN UPDATE SET dati = @d WHEN NOT MATCHED THEN INSERT (id, dati) VALUES (1, @d);", new { d = corpo.GetRawText() });
            return Results.Json(new { });
        });

        // ammortamenti dell'anno a coefficiente pieno (metà il primo anno se la categoria lo prevede)
        api.MapGet("/ammortamenti", async (int? anno, Db db) =>
        {
            var a = anno ?? B.AnnoCorrente;
            var cespiti = await B.Righe(db, @"SELECT c.id AS cespiteId, c.codice, c.descrizione, k.descrizione AS categoria, c.costoStorico, k.coefficiente,
                    c.fondoIniziale, c.dataAcquisto, k.mezzaAliquotaPrimoAnno
                FROM berp.Cespiti c JOIN berp.CategorieCespiti k ON k.id = c.categoriaId
                WHERE c.attivo = 1 AND YEAR(c.dataAcquisto) <= @a AND (c.dataDismissione IS NULL OR YEAR(c.dataDismissione) >= @a) ORDER BY c.codice", new { a });
            var righe = cespiti.Select(r =>
            {
                var costo = (decimal)r["costoStorico"]!; var coeff = (decimal)r["coefficiente"]!;
                var primo = ((DateTime)r["dataAcquisto"]!).Year; var mezza = (bool)r["mezzaAliquotaPrimoAnno"]!;
                var fondo = (decimal)r["fondoIniziale"]!; decimal quota = 0;
                for (var y = primo; y <= a; y++)
                {
                    quota = Math.Min(B.R2(costo * coeff / 100 * (y == primo && mezza ? 0.5m : 1)), costo - fondo);
                    if (quota < 0) quota = 0;
                    fondo += quota;
                }
                return new { cespiteId = r["cespiteId"], codice = r["codice"], descrizione = r["descrizione"], categoria = r["categoria"], costoStorico = costo, coefficiente = coeff, quota, fondoFineAnno = fondo };
            });
            return Results.Json(righe);
        });
        api.MapGet("/ratei-risconti", () => Results.Json(Array.Empty<object>()));

        api.MapGet("/assistente/stato", (IConfiguration cfg) => Results.Json(new { configurato = !string.IsNullOrEmpty(cfg["Assistente:ChiaveApi"]) }));
        api.MapPost("/assistente", () => Results.Json(new
        {
            risposta = "L'assistente di BERP non è ancora attivo su Previsio: per ora usa la ricerca e le pagine del gestionale.",
            azioni = Array.Empty<object>()
        }));
    }

    static readonly object[] ModalitaPagamento = new[] { "Contanti", "Assegno", "Assegno circolare", "Contanti presso Tesoreria", "Bonifico", "Vaglia cambiario", "Bollettino bancario", "Carta di pagamento", "RID", "RID utenze", "RID veloce", "RIBA", "MAV", "Quietanza erario", "Giroconto su conti di contabilità speciale", "Domiciliazione bancaria", "Domiciliazione postale", "Bollettino di c/c postale", "SEPA Direct Debit", "SEPA Direct Debit CORE", "SEPA Direct Debit B2B", "Trattenuta su somme già riscosse", "PagoPA" }
        .Select((d, i) => (object)new { codice = "MP" + (i + 1).ToString("00"), descrizione = d }).ToArray();

    static readonly object[] TipiDocumento = new[] { ("TD01", "Fattura"), ("TD02", "Acconto/anticipo su fattura"), ("TD04", "Nota di credito"), ("TD05", "Nota di debito"), ("TD24", "Fattura differita art.21 c.4 lett. a"), ("TD25", "Fattura differita lett. b"), ("TD26", "Cessione beni ammortizzabili"), ("TD27", "Autoconsumo") }
        .Select(t => (object)new { codice = t.Item1, descrizione = t.Item2 }).ToArray();
}
