using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.SqlClient;
using Previsio.Core.Data;

namespace Previsio.Core.Berp;

/// <summary>
/// Nuovo piano dei conti da un esercizio in poi (pagina /piano-conti, file preparato con strumenti/import-sysdat/piano_conti.py,
/// formato previsio-piano-conti-1). In una transazione:
/// 1. aggiunge i conti del piano nuovo che mancano (gli esistenti non si toccano; tipo, sezione e voce CEE mancanti dai conti raccordati);
/// 2. scrive il raccordo conto vecchio → conto nuovo (berp.RaccordoConti; una riga cambiata resta in berp.PianoContiRiferimenti);
/// 3. sposta sul conto nuovo le righe delle registrazioni dall'esercizio «dal» in poi, ognuna annotata con il conto di prima
///    (berp.PianoContiRighe). Riapplicato dopo una correzione del raccordo, sposta di nuovo le righe secondo il conto di origine;
/// 4. passa al conto nuovo parametri, banche, contropartite delle anagrafiche, finanziamenti e categorie cespiti (annotati).
/// Gli esercizi prima di «dal» restano sul piano precedente. Le registrazioni nuove dall'esercizio «dal» sul conto vecchio
/// si traducono da sole (TraduzioniAsync, usata da Scritture.ScriviAsync e dalla prima nota manuale). Non si cancella niente.
/// </summary>
public static class PianoConti
{
    public const string Formato = "previsio-piano-conti-1";

    public sealed record Conto(string codice, string descrizione, int livello, string? sezione, string? cee, bool movimentabile, string? origine = null);
    public sealed record Raccordo(string vecchio, string nuovo, string? criterio);
    public sealed record Contenuto(string formato, string? nome, int dal, string? fonte, List<Conto>? conti, List<Raccordo>? raccordo);
    public sealed record Esito(int dal, bool simulazione, List<string> righe, List<string> bloccanti);

    static readonly JsonSerializerOptions Opzioni = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Riferimenti a un conto (id) nelle tabelle di configurazione: passano al conto nuovo.</summary>
    static readonly (string tabella, string campo, string nome)[] Riferimenti =
    [
        ("berp.Banche", "contoId", "banche"),
        ("berp.Anagrafiche", "contoContropartitaId", "contropartite delle anagrafiche"),
        ("berp.Finanziamenti", "contoDebitoId", "finanziamenti (debito)"),
        ("berp.Finanziamenti", "contoBancaId", "finanziamenti (banca)"),
        ("berp.Finanziamenti", "contoInteressiId", "finanziamenti (interessi)"),
        ("berp.Finanziamenti", "contoSpeseId", "finanziamenti (spese)"),
        ("berp.CategorieCespiti", "contoCespiteId", "categorie cespiti"),
        ("berp.CategorieCespiti", "contoFondoId", "categorie cespiti"),
        ("berp.CategorieCespiti", "contoAmmortamentoId", "categorie cespiti"),
    ];

    public static async Task<Contenuto> LeggiAsync(Stream json)
        => await JsonSerializer.DeserializeAsync<Contenuto>(json, Opzioni) ?? throw new InvalidDataException("Il file è vuoto.");

    /// <summary>Controlli sul file, senza database.</summary>
    public static List<string> Controlla(Contenuto c)
    {
        var err = new List<string>();
        if (c.formato != Formato) err.Add($"Formato «{c.formato}» sconosciuto: atteso {Formato}.");
        if (c.dal is < 2000 or > 2100) err.Add($"Esercizio di partenza {c.dal} non valido.");
        var conti = c.conti ?? [];
        if (conti.Count == 0) err.Add("Il file non contiene conti.");
        if (conti.Any(k => string.IsNullOrWhiteSpace(k.codice) || string.IsNullOrWhiteSpace(k.descrizione) || k.codice.Length > 30 || k.livello is < 1 or > 3))
            err.Add("Conti senza codice o descrizione, con codice più lungo di 30 caratteri o con livello diverso da 1, 2, 3.");
        var doppi = conti.GroupBy(k => k.codice, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (doppi.Count > 0) err.Add($"Codici ripetuti nel piano: {string.Join(", ", doppi.Take(10))}.");
        var perCodice = conti.GroupBy(k => k.codice, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var racc = c.raccordo ?? [];
        if (racc.Any(r => string.IsNullOrWhiteSpace(r.vecchio) || string.IsNullOrWhiteSpace(r.nuovo))) err.Add("Raccordo con righe senza conto vecchio o nuovo.");
        var rDoppi = racc.GroupBy(r => r.vecchio, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (rDoppi.Count > 0) err.Add($"Conti vecchi ripetuti nel raccordo: {string.Join(", ", rDoppi.Take(10))}.");
        var senza = racc.Where(r => !perCodice.TryGetValue(r.nuovo ?? "", out var k) || k.livello != 3 || !k.movimentabile).Select(r => r.nuovo).Distinct().ToList();
        if (senza.Count > 0) err.Add($"Il raccordo porta a conti che non sono sottoconti movimentabili del piano: {string.Join(", ", senza.Take(10))}.");
        var nelPiano = racc.Where(r => perCodice.ContainsKey(r.vecchio ?? "")).Select(r => r.vecchio).ToList();
        if (nelPiano.Count > 0) err.Add($"Conti del piano nuovo raccordati come vecchi: {string.Join(", ", nelPiano.Take(10))}.");
        return err;
    }

    /// <summary>Conti vecchi → conti nuovi (id) per le registrazioni dell'anno: vuoto se il piano nuovo non vale ancora.</summary>
    public static async Task<Dictionary<int, int>> TraduzioniAsync(IDbConnection c, IDbTransaction? tx, int anno)
        => (await c.QueryAsync<(int vecchio, int nuovo)>(@"SELECT k.id, n.id FROM berp.RaccordoConti rc JOIN berp.Conti k ON k.codice = rc.codiceVecchio JOIN berp.Conti n ON n.codice = rc.codiceNuovo
                WHERE @anno >= rc.dal", new { anno }, tx)).ToDictionary(x => x.vecchio, x => x.nuovo);

    public static async Task<Esito> EseguiAsync(Db db, Contenuto c, bool simulazione, string utente)
    {
        var errori = Controlla(c);
        if (errori.Count > 0) throw new InvalidDataException(string.Join(" ", errori));
        var log = new List<string>();
        var bloccanti = new List<string>();
        var dal = c.dal;
        var conti = c.conti!;
        var racc = c.raccordo ?? [];
        await using var cn = await db.ApriAsync();
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync();
        try
        {
            // esercizi: quello di partenza deve esistere ed essere aperto, come i successivi
            var esercizi = (await cn.QueryAsync<(short anno, string stato)>("SELECT anno, stato FROM berp.Esercizi WHERE anno >= @dal", new { dal }, tx)).ToList();
            if (!esercizi.Any(e => e.anno == dal)) bloccanti.Add($"L'esercizio {dal} non esiste in Previsio.");
            if (esercizi.Where(e => e.stato == "C").Select(e => e.anno).ToList() is { Count: > 0 } chiusi)
                bloccanti.Add($"Esercizi chiusi dal {dal} in poi: {string.Join(", ", chiusi)}. Il piano nuovo si applica solo a esercizi aperti.");

            var cambio = await cn.ExecuteScalarAsync<int>(@"INSERT INTO berp.PianoContiCambi (dal, nome, fonte, eseguitoDa) OUTPUT INSERTED.id VALUES (@dal, @nome, @fonte, @utente)",
                new { dal, nome = Taglia(c.nome, 200), fonte = Taglia(c.fonte, 400), utente = Taglia(utente, 100) }, tx);

            // 1. conti del piano nuovo che mancano
            var esistenti = (await cn.QueryAsync<(int id, string codice, string? sezione, string? tipo, string? cee, string? ceeOpposto)>(
                "SELECT id, codice, sezione, tipo, cee, ceeOpposto FROM berp.Conti", transaction: tx)).ToDictionary(x => x.codice, StringComparer.OrdinalIgnoreCase);
            var schema = (await cn.QueryAsync<string>("SELECT codice FROM berp.SchemaCee", transaction: tx)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string? Voce(string? v)
            {
                while (!string.IsNullOrEmpty(v) && !schema.Contains(v)) v = v.Contains('.') ? v[..v.LastIndexOf('.')] : null;
                return string.IsNullOrEmpty(v) ? null : v;
            }
            var vecchiDi = racc.Where(r => esistenti.ContainsKey(r.vecchio)).GroupBy(r => r.nuovo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(r => esistenti[r.vecchio]).ToList(), StringComparer.OrdinalIgnoreCase);
            int creati = 0, giaPresenti = 0;
            var senzaCee = new List<string>();
            foreach (var k in conti)
            {
                if (esistenti.ContainsKey(k.codice)) { giaPresenti++; continue; }
                var vecchi = vecchiDi.GetValueOrDefault(k.codice) ?? [];
                var tipi = vecchi.Select(v => v.tipo).Where(t => t is "C" or "F").Distinct().ToList();
                var cee = Voce(k.cee) ?? vecchi.Select(v => Voce(v.cee)).FirstOrDefault(x => x is not null);
                if (k.livello == 3 && cee is null && k.sezione != "O") senzaCee.Add(k.codice);
                var id = await cn.ExecuteScalarAsync<int>(@"INSERT INTO berp.Conti (codice, descrizione, livello, sezione, tipo, cee, ceeOpposto, movimentabile, attivo)
                    OUTPUT INSERTED.id VALUES (@codice, @descrizione, @livello, @sezione, @tipo, @cee, @ceeOpposto, @movimentabile, 1)",
                    new
                    {
                        k.codice, descrizione = Taglia(k.descrizione, 200), k.livello,
                        sezione = k.sezione ?? vecchi.Select(v => v.sezione).FirstOrDefault(s => s is not null),
                        tipo = tipi.Count == 1 ? tipi[0] : "G", cee,
                        ceeOpposto = vecchi.Select(v => Voce(v.ceeOpposto)).FirstOrDefault(x => x is not null),
                        movimentabile = k.livello == 3 && k.movimentabile
                    }, tx);
                esistenti[k.codice] = (id, k.codice, k.sezione, null, cee, null);
                creati++;
            }
            log.Add($"Piano «{c.nome}» dal {dal}: {conti.Count} conti nel file, {creati} creati, {giaPresenti} c'erano già e non sono stati toccati.");
            if (senzaCee.Count > 0)
                log.Add($"ATTENZIONE: {senzaCee.Count} sottoconti senza voce CEE (non entrano nel bilancio CEE finché non la si indica): {string.Join(", ", senzaCee.Take(30))}{(senzaCee.Count > 30 ? "…" : "")}.");

            // 2. raccordo
            var prima = (await cn.QueryAsync<(string codiceVecchio, string codiceNuovo, short dal)>("SELECT codiceVecchio, codiceNuovo, dal FROM berp.RaccordoConti", transaction: tx))
                .ToDictionary(x => x.codiceVecchio, StringComparer.OrdinalIgnoreCase);
            int rNuovi = 0, rCambiati = 0, rUguali = 0, rIgnorati = 0;
            foreach (var r in racc)
            {
                if (!esistenti.ContainsKey(r.vecchio)) { rIgnorati++; continue; }
                if (!prima.TryGetValue(r.vecchio, out var p))
                {
                    await cn.ExecuteAsync("INSERT INTO berp.RaccordoConti (codiceVecchio, codiceNuovo, dal, criterio, aggiornatoDa) VALUES (@vecchio, @nuovo, @dal, @criterio, @utente)",
                        new { r.vecchio, r.nuovo, dal, criterio = Taglia(r.criterio, 60), utente = Taglia(utente, 100) }, tx);
                    rNuovi++;
                }
                else if (!string.Equals(p.codiceNuovo, r.nuovo, StringComparison.OrdinalIgnoreCase) || p.dal != dal)
                {
                    await Annota(cn, tx, cambio, "berp.RaccordoConti", r.vecchio, "codiceNuovo", $"{p.codiceNuovo} dal {p.dal}", $"{r.nuovo} dal {dal}");
                    await cn.ExecuteAsync(@"UPDATE berp.RaccordoConti SET codiceNuovo = @nuovo, dal = @dal, criterio = @criterio, aggiornatoIl = SYSUTCDATETIME(), aggiornatoDa = @utente
                        WHERE codiceVecchio = @vecchio", new { r.vecchio, r.nuovo, dal, criterio = Taglia(r.criterio, 60), utente = Taglia(utente, 100) }, tx);
                    rCambiati++;
                }
                else rUguali++;
            }
            log.Add($"Raccordo: {rNuovi + rCambiati + rUguali} conti ({rNuovi} nuovi, {rCambiati} cambiati, {rUguali} invariati)" +
                    (rIgnorati > 0 ? $"; {rIgnorati} conti del raccordo non esistono in Previsio e sono stati ignorati" : "") + ".");

            // 3. righe delle registrazioni dall'esercizio «dal»: conto di origine (prima del primo spostamento) → conto nuovo del raccordo
            var spostate = (await cn.QueryAsync<(string prima, string dopo, int righe)>(@"
                SELECT r.movimentoId, r.riga, r.conto, COALESCE(o.contoPrima, r.conto) AS origine INTO #pc_r
                FROM berp.MovimentiRighe r JOIN berp.Movimenti m ON m.id = r.movimentoId
                OUTER APPLY (SELECT TOP 1 x.contoPrima FROM berp.PianoContiRighe x WHERE x.movimentoId = r.movimentoId AND x.riga = r.riga ORDER BY x.id) o
                WHERE m.anno >= @dal;
                SELECT t.movimentoId, t.riga, t.conto AS prima, rc.codiceNuovo AS dopo INTO #pc_s
                FROM #pc_r t JOIN berp.RaccordoConti rc ON rc.codiceVecchio = t.origine AND rc.dal <= @dal
                WHERE t.conto <> rc.codiceNuovo;
                INSERT INTO berp.PianoContiRighe (cambioId, movimentoId, riga, contoPrima, contoDopo) SELECT @cambio, movimentoId, riga, prima, dopo FROM #pc_s;
                UPDATE r SET conto = s.dopo FROM berp.MovimentiRighe r JOIN #pc_s s ON s.movimentoId = r.movimentoId AND s.riga = r.riga;
                SELECT prima, dopo, COUNT(*) FROM #pc_s GROUP BY prima, dopo ORDER BY prima, dopo;", new { dal, cambio }, tx, commandTimeout: 900)).ToList();
            var nRighe = spostate.Sum(x => x.righe);
            log.Add($"Registrazioni dal {dal}: {nRighe} righe spostate sul piano nuovo ({spostate.Select(x => x.prima).Distinct().Count()} conti di prima).");
            var descr = (await cn.QueryAsync<(string codice, string descrizione)>("SELECT codice, descrizione FROM berp.Conti", transaction: tx))
                .ToDictionary(x => x.codice, x => x.descrizione, StringComparer.OrdinalIgnoreCase);
            foreach (var s in spostate.Take(800))
                log.Add($"  {s.prima} {descr.GetValueOrDefault(s.prima)} → {s.dopo} {descr.GetValueOrDefault(s.dopo)}: {s.righe} righe");
            if (spostate.Count > 800) log.Add($"  … e altri {spostate.Count - 800} abbinamenti.");

            // righe che dopo lo spostamento non stanno sul piano nuovo: il raccordo va completato
            var nuovi = conti.Select(k => k.codice).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var residui = (await cn.QueryAsync<(string conto, int righe)>(@"SELECT r.conto, COUNT(*) FROM berp.MovimentiRighe r JOIN berp.Movimenti m ON m.id = r.movimentoId
                WHERE m.anno >= @dal GROUP BY r.conto", new { dal }, tx, commandTimeout: 300)).Where(x => !nuovi.Contains(x.conto)).ToList();
            if (residui.Count > 0)
                bloccanti.Add($"{residui.Count} conti del piano precedente hanno registrazioni dal {dal} e non sono nel raccordo: " +
                    string.Join(", ", residui.Select(x => $"{x.conto} {descr.GetValueOrDefault(x.conto)} ({x.righe} righe)")) + ". Vanno aggiunti al raccordo.");

            // 4. riferimenti nella configurazione
            var idDi = (await cn.QueryAsync<(int id, string codice)>("SELECT id, codice FROM berp.Conti", transaction: tx)).ToList();
            var codiceDi = idDi.ToDictionary(x => x.id, x => x.codice);
            var idPerCodice = idDi.ToDictionary(x => x.codice, x => x.id, StringComparer.OrdinalIgnoreCase);
            var raccordo = (await cn.QueryAsync<(string codiceVecchio, string codiceNuovo)>("SELECT codiceVecchio, codiceNuovo FROM berp.RaccordoConti WHERE dal <= @dal", new { dal }, tx))
                .ToDictionary(x => x.codiceVecchio, x => x.codiceNuovo, StringComparer.OrdinalIgnoreCase);
            var origini = (await cn.QueryAsync<(string tabella, string chiave, string campo, string? prima)>(@"SELECT tabella, chiave, campo, prima FROM berp.PianoContiRiferimenti x
                WHERE x.id = (SELECT MIN(y.id) FROM berp.PianoContiRiferimenti y WHERE y.tabella = x.tabella AND y.chiave = x.chiave AND y.campo = x.campo)", transaction: tx))
                .ToDictionary(x => (x.tabella, x.chiave, x.campo), x => x.prima);
            int? Destinazione(string tabella, string chiave, string campo, int attuale)
            {
                var origine = origini.TryGetValue((tabella, chiave, campo), out var o) && int.TryParse(o, out var oi) ? oi : attuale;
                if (!codiceDi.TryGetValue(origine, out var cod) || !raccordo.TryGetValue(cod, out var nuovo) || !idPerCodice.TryGetValue(nuovo, out var nid)) return null;
                return nid == attuale ? null : nid;
            }
            var cambiati = new Dictionary<string, int>();
            foreach (var (tabella, campo, nome) in Riferimenti)
            {
                var righe = await cn.QueryAsync<(int id, int conto)>($"SELECT id, {campo} FROM {tabella} WHERE {campo} IS NOT NULL", transaction: tx);
                foreach (var (id, conto) in righe)
                {
                    if (Destinazione(tabella, id.ToString(), campo, conto) is not int nid) continue;
                    await Annota(cn, tx, cambio, tabella, id.ToString(), campo, conto.ToString(), nid.ToString());
                    await cn.ExecuteAsync($"UPDATE {tabella} SET {campo} = @nid WHERE id = @id", new { nid, id }, tx);
                    cambiati[nome] = cambiati.GetValueOrDefault(nome) + 1;
                }
            }
            var dati = await cn.ExecuteScalarAsync<string?>("SELECT dati FROM berp.Parametri WHERE id = 1", transaction: tx);
            if (dati is not null && JsonNode.Parse(dati) is JsonObject par)
            {
                var n = 0;
                foreach (var (chiave, valore) in par.ToList())
                {
                    if (!chiave.StartsWith("conto", StringComparison.Ordinal) || !chiave.EndsWith("Id", StringComparison.Ordinal)) continue;
                    if (valore is not JsonValue v || !v.TryGetValue<int>(out var attuale)) continue;
                    if (Destinazione("berp.Parametri", "1", chiave, attuale) is not int nid) continue;
                    await Annota(cn, tx, cambio, "berp.Parametri", "1", chiave, attuale.ToString(), nid.ToString());
                    par[chiave] = nid;
                    n++;
                }
                if (n > 0)
                {
                    await cn.ExecuteAsync("UPDATE berp.Parametri SET dati = @dati WHERE id = 1", new { dati = par.ToJsonString() }, tx);
                    cambiati["parametri"] = n;
                }
            }
            var nRif = cambiati.Values.Sum();
            log.Add(nRif == 0 ? "Riferimenti ai conti nella configurazione: niente da cambiare."
                : "Riferimenti passati al piano nuovo: " + string.Join(", ", cambiati.Select(x => $"{x.Key} {x.Value}")) + ".");

            await cn.ExecuteAsync("UPDATE berp.PianoContiCambi SET contiCreati = @creati, righeSpostate = @nRighe, riferimentiCambiati = @nRif WHERE id = @cambio",
                new { creati, nRighe, nRif, cambio }, tx);
            if (simulazione || bloccanti.Count > 0)
            {
                await tx.RollbackAsync();
                log.Add(bloccanti.Count > 0 ? "Non registrabile finché restano i problemi indicati: nessuna modifica scritta nel database."
                                            : "Simulazione: nessuna modifica scritta nel database.");
            }
            else
            {
                await tx.CommitAsync();
                log.Add($"Piano dei conti applicato dal {dal}.");
            }
            return new Esito(dal, simulazione || bloccanti.Count > 0, log, bloccanti);
        }
        catch
        {
            if (tx.Connection is not null) await tx.RollbackAsync();
            throw;
        }
    }

    static Task<int> Annota(SqlConnection cn, SqlTransaction tx, int cambio, string tabella, string chiave, string campo, string? prima, string? dopo)
        => cn.ExecuteAsync("INSERT INTO berp.PianoContiRiferimenti (cambioId, tabella, chiave, campo, prima, dopo) VALUES (@cambio, @tabella, @chiave, @campo, @prima, @dopo)",
            new { cambio, tabella, chiave = Taglia(chiave, 100), campo, prima = Taglia(prima, 100), dopo = Taglia(dopo, 100) }, tx);

    static string? Taglia(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
