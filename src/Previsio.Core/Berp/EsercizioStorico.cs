using System.Data;
using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Previsio.Core.Data;

namespace Previsio.Core.Berp;

/// <summary>
/// Caricamento di un esercizio storico del gestionale precedente (Sysdat) da un file JSON preparato fuori dal sito
/// (strumenti/import-sysdat/previsio_esercizio.py): piano dei conti, causali e registri che mancano, registrazioni con le righe,
/// registro IVA, prima nota di tesoreria, liquidazioni IVA, fatture ricevute e finanziamenti di quell'anno (anche quelli estinti, che si creano se mancano).
/// Regole: si aggiunge solo ciò che manca; se l'esercizio ha già registrazioni (o registro IVA, prima nota, liquidazioni) il file
/// viene rifiutato; non si cancella né si modifica niente di esistente. Tutto in una transazione: entra tutto o niente.
/// </summary>
public static class EsercizioStorico
{
    public const string Formato = "previsio-esercizio-1";

    public sealed record Controlli(int movimenti, int righe, decimal dare, decimal avere);
    public sealed record Conto(string codice, string descrizione, int livello, string? sezione, string? tipo, string? cee, string? ceeOpposto, bool movimentabile);
    public sealed record VoceCee(string codice, string prospetto, int ordine, int livello, string descrizione);
    public sealed record Causale(string codice, string descrizione, string? tipo);
    public sealed record Registro(string codice, string descrizione, string tipo, string? sezionale);
    public sealed record Riga(string conto, decimal dare, decimal avere, string? descrizione);
    public sealed record Movimento(int id, int numeroRegistrazione, string dataRegistrazione, string causaleCodice, string? descrizione,
        string? numeroDocumento, decimal totale, string? origine, List<Riga> righe);
    public sealed record RigaRegistro(string registro, string tipoRegistro, int? protocollo, string dataRegistrazione, string? numeroDocumento,
        string? dataDocumento, string? ragioneSociale, string? codiceIVA, decimal? aliquota, decimal imponibile, decimal imposta, decimal impostaIndetraibile);
    public sealed record RigaPrimaNota(int? registrazione, string data, string? conto, decimal importo, string? controparte, string? descrizione,
        string? categoria, bool interno, bool versamento, bool rettifica, bool storno);
    public sealed record Liquidazione(int periodo, string? periodicita, string dataInizio, string dataFine, decimal totOperazioniAttive, decimal totOperazioniPassive,
        decimal ivaEsigibile, decimal ivaDetratta, decimal ivaDovuta, decimal debitoPrecedente, decimal creditoPrecedente, decimal creditoAnnoPrecedente,
        decimal creditiImposta, decimal interessi, decimal acconto, decimal importoDaVersare, decimal importoACredito, bool definitiva);
    public sealed record RiepilogoPassiva(decimal? aliquota, string? natura, decimal imponibile, decimal imposta, string? codice, string? conto);
    public sealed record FatturaPassiva(int id, string? nomeFile, string? partitaIVAFornitore, string? denominazioneFornitore, string? tipoDocumento, string? numero,
        string data, decimal imponibile, decimal imposta, decimal totale, decimal ritenutaImporto, string? stato, string? categoria, List<RiepilogoPassiva>? riepiloghi);
    public sealed record Stock(string codice, decimal stock, string? nota);
    public sealed record Variazione(string codice, string data, string tipo, decimal quotaCapitale, decimal quotaInteressi, decimal spese,
        string? contoBanca, string? descrizione, int? movimentoId);
    /// <summary>Anagrafica di un finanziamento movimentato nell'anno (anche estinto): si crea solo se in berp.Finanziamenti manca il codice.</summary>
    public sealed record Anagrafica(string codice, string descrizione, string? tipo, string contoDebito, string? contoBanca, string? contoInteressi,
        string? contoSpese, decimal? debitoFine, bool attivo);
    public sealed record Finanziamenti(List<Stock>? stock, List<Variazione>? variazioni, List<Anagrafica>? anagrafica = null);
    public sealed record Contenuto(string formato, int anno, string? origine, string? statoEsercizio, string? fonte, Controlli controlli,
        List<Conto>? conti, List<VoceCee>? schemaCee, List<Causale>? causali, List<Registro>? registriIva, List<Movimento> movimenti,
        List<RigaRegistro>? registroIva, List<RigaPrimaNota>? primaNota, List<Liquidazione>? liquidazioni, List<FatturaPassiva>? fatturePassive,
        Finanziamenti? finanziamenti);

    public sealed record Esito(int anno, bool simulazione, List<string> righe);

    static readonly JsonSerializerOptions Opzioni = new() { PropertyNameCaseInsensitive = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString };

    public static async Task<Contenuto> LeggiAsync(Stream json)
        => await JsonSerializer.DeserializeAsync<Contenuto>(json, Opzioni) ?? throw new InvalidDataException("Il file è vuoto.");

    static DateTime Data(string s) => DateTime.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    static bool DataOk(string? s) => s is not null && DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>Controlli sul file, senza database: formato, anno, date dell'esercizio, quadratura delle registrazioni e totali dichiarati.</summary>
    public static List<string> Controlla(Contenuto c)
    {
        var err = new List<string>();
        if (c.formato != Formato) { err.Add($"Formato del file non riconosciuto ({c.formato}): serve «{Formato}»."); return err; }
        if (c.anno < 2000 || c.anno > 2100) err.Add($"Anno non valido: {c.anno}.");
        if (c.anno >= DateTime.Today.Year) err.Add($"L'esercizio {c.anno} non è un esercizio passato: questa pagina carica solo esercizi storici.");
        if (c.movimenti is null || c.movimenti.Count == 0) { err.Add("Il file non contiene registrazioni."); return err; }
        var fuori = c.movimenti.Count(m => !DataOk(m.dataRegistrazione) || Data(m.dataRegistrazione).Year != c.anno);
        if (fuori > 0) err.Add($"{fuori} registrazioni hanno una data non valida o fuori dall'esercizio {c.anno}.");
        if (c.movimenti.Select(m => m.id).Distinct().Count() != c.movimenti.Count) err.Add("Ci sono registrazioni con lo stesso id.");
        var squadrate = c.movimenti.Count(m => m.righe is null || m.righe.Count == 0 || m.righe.Sum(r => r.dare) != m.righe.Sum(r => r.avere));
        if (squadrate > 0) err.Add($"{squadrate} registrazioni senza righe o con dare diverso da avere.");
        var righe = c.movimenti.Sum(m => m.righe?.Count ?? 0);
        var dare = c.movimenti.Sum(m => m.righe?.Sum(r => r.dare) ?? 0);
        var avere = c.movimenti.Sum(m => m.righe?.Sum(r => r.avere) ?? 0);
        if (c.controlli is null || c.controlli.movimenti != c.movimenti.Count || c.controlli.righe != righe || c.controlli.dare != dare || c.controlli.avere != avere)
            err.Add($"Il file è incompleto: dichiara {c.controlli?.movimenti} registrazioni, {c.controlli?.righe} righe, dare {c.controlli?.dare}, avere {c.controlli?.avere}; " +
                    $"contiene {c.movimenti.Count} registrazioni, {righe} righe, dare {dare}, avere {avere}.");
        if (c.movimenti.Any(m => m.righe?.Any(r => string.IsNullOrWhiteSpace(r.conto) || r.dare < 0 || r.avere < 0) == true)) err.Add("Righe senza conto o con importi negativi.");
        if (c.registroIva?.Any(r => !DataOk(r.dataRegistrazione) || Data(r.dataRegistrazione).Year != c.anno) == true) err.Add($"Registro IVA con date fuori dall'esercizio {c.anno}.");
        if (c.primaNota?.Any(r => !DataOk(r.data) || Data(r.data).Year != c.anno) == true) err.Add($"Prima nota di tesoreria con date fuori dall'esercizio {c.anno}.");
        if (c.liquidazioni?.Any(l => l.periodo < 1 || l.periodo > 12 || !DataOk(l.dataInizio) || Data(l.dataInizio).Year != c.anno) == true) err.Add("Liquidazioni IVA con periodo o date non validi.");
        if (c.fatturePassive?.Any(f => !DataOk(f.data)) == true) err.Add("Fatture ricevute con data non valida.");
        if (c.fatturePassive is { } fp && fp.Select(f => f.id).Distinct().Count() != fp.Count) err.Add("Ci sono fatture ricevute con lo stesso id.");
        if (c.finanziamenti?.variazioni?.Any(v => !DataOk(v.data) || Data(v.data).Year != c.anno || v.tipo is not ("RATA" or "EROGAZIONE" or "ESTINZIONE" or "RETTIFICA")) == true)
            err.Add("Variazioni dei finanziamenti con data o tipo non validi.");
        if (c.finanziamenti?.anagrafica is { } an)
        {
            if (an.Any(a => string.IsNullOrWhiteSpace(a.codice) || string.IsNullOrWhiteSpace(a.descrizione) || string.IsNullOrWhiteSpace(a.contoDebito)))
                err.Add("Anagrafica dei finanziamenti senza codice, descrizione o conto del debito.");
            if (an.Select(a => a.codice).Distinct(StringComparer.OrdinalIgnoreCase).Count() != an.Count) err.Add("Anagrafica dei finanziamenti con codici ripetuti.");
        }
        if (c.statoEsercizio is not (null or "A" or "C")) err.Add($"Stato dell'esercizio non valido: {c.statoEsercizio}.");
        return err;
    }

    static DataTable Tabella(params (string nome, Type tipo)[] colonne)
    {
        var t = new DataTable();
        foreach (var (nome, tipo) in colonne) t.Columns.Add(nome, tipo).AllowDBNull = true;
        return t;
    }
    static object V(object? v) => v ?? DBNull.Value;

    static async Task Bulk(SqlConnection c, SqlTransaction tx, string tabella, DataTable t)
    {
        if (t.Rows.Count == 0) return;
        using var b = new SqlBulkCopy(c, SqlBulkCopyOptions.CheckConstraints, tx) { DestinationTableName = tabella, BulkCopyTimeout = 0, BatchSize = 5000 };
        foreach (DataColumn col in t.Columns) b.ColumnMappings.Add(col.ColumnName, col.ColumnName);
        await b.WriteToServerAsync(t);
    }

    /// <summary>Carica il contenuto (dopo <see cref="Controlla"/>). Con simulazione fa gli stessi controlli e annulla la transazione alla fine.</summary>
    public static async Task<Esito> CaricaAsync(Db db, Contenuto c, bool simulazione, string utente)
    {
        var errori = Controlla(c);
        if (errori.Count > 0) throw new InvalidDataException(string.Join(" ", errori));
        var log = new List<string>();
        var anno = c.anno;
        var origine = string.IsNullOrWhiteSpace(c.origine) ? "SYSDAT" : c.origine!;
        await using var cn = await db.ApriAsync();
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync();
        try
        {
            // l'esercizio deve essere vuoto: niente doppioni e niente sostituzioni
            var gia = await cn.QueryFirstAsync<(int mov, int reg, int pn, int liq)>(@"SELECT
                (SELECT COUNT(*) FROM berp.Movimenti WHERE anno = @anno),
                (SELECT COUNT(*) FROM berp.RegistroIvaStorico WHERE dataRegistrazione >= @da AND dataRegistrazione < @a),
                (SELECT COUNT(*) FROM berp.PrimaNotaStorico WHERE data >= @da AND data < @a),
                (SELECT COUNT(*) FROM berp.LiquidazioniIva WHERE anno = @anno)", new { anno, da = new DateTime(anno, 1, 1), a = new DateTime(anno + 1, 1, 1) }, tx);
            if (gia.mov + gia.reg + gia.pn + gia.liq > 0)
                throw new InvalidDataException($"L'esercizio {anno} è già presente ({gia.mov} registrazioni, {gia.reg} righe del registro IVA, {gia.pn} movimenti di tesoreria, " +
                    $"{gia.liq} liquidazioni): non viene ricaricato e non si cancella niente.");
            var ids = c.movimenti.Select(m => m.id).ToList();
            var idUsati = await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.Movimenti WHERE id IN (SELECT value FROM OPENJSON(@j))",
                new { j = JsonSerializer.Serialize(ids) }, tx);
            if (idUsati > 0) throw new InvalidDataException($"{idUsati} id di registrazione del file sono già usati nel database: il file non è adatto a questo database.");
            var fp = c.fatturePassive ?? [];
            if (fp.Count > 0)
            {
                var fpUsati = await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.FatturePassive WHERE id IN (SELECT value FROM OPENJSON(@j))",
                    new { j = JsonSerializer.Serialize(fp.Select(f => f.id)) }, tx);
                if (fpUsati > 0) throw new InvalidDataException($"{fpUsati} id di fatture ricevute del file sono già usati nel database.");
            }

            // piano dei conti, schema CEE, causali e registri: solo quelli che mancano
            var conti = (await cn.QueryAsync<string>("SELECT codice FROM berp.Conti", transaction: tx)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var nuoviConti = (c.conti ?? []).Where(k => !conti.Contains(k.codice)).GroupBy(k => k.codice, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            foreach (var k in nuoviConti)
                await cn.ExecuteAsync(@"INSERT INTO berp.Conti (codice, descrizione, livello, sezione, tipo, cee, ceeOpposto, movimentabile, attivo)
                    VALUES (@codice, @descrizione, @livello, @sezione, @tipo, @cee, @ceeOpposto, @movimentabile, 1)", k, tx);
            foreach (var k in nuoviConti) conti.Add(k.codice);
            log.Add($"Piano dei conti: {nuoviConti.Count} conti nuovi (gli altri {(c.conti?.Count ?? 0) - nuoviConti.Count} c'erano già).");
            var senzaConto = c.movimenti.SelectMany(m => m.righe).Select(r => r.conto).Where(k => !conti.Contains(k)).Distinct().ToList();
            if (senzaConto.Count > 0) throw new InvalidDataException($"Righe su conti che non esistono: {string.Join(", ", senzaConto.Take(10))}.");

            var cee = 0;
            foreach (var v in c.schemaCee ?? [])
                if (await cn.ExecuteAsync(@"IF NOT EXISTS (SELECT 1 FROM berp.SchemaCee WHERE codice = @codice)
                    INSERT INTO berp.SchemaCee (codice, prospetto, ordine, livello, descrizione) VALUES (@codice, @prospetto, @ordine, @livello, @descrizione)", v, tx) > 0) cee++;
            var causali = 0;
            foreach (var k in c.causali ?? [])
                if (await cn.ExecuteAsync(@"IF NOT EXISTS (SELECT 1 FROM berp.Causali WHERE codice = @codice)
                    INSERT INTO berp.Causali (codice, descrizione, tipo) VALUES (@codice, @descrizione, @tipo)", k, tx) > 0) causali++;
            var registri = 0;
            foreach (var r in c.registriIva ?? [])
                if (await cn.ExecuteAsync(@"IF NOT EXISTS (SELECT 1 FROM berp.RegistriIva WHERE codice = @codice)
                    INSERT INTO berp.RegistriIva (codice, descrizione, tipo, sezionale) VALUES (@codice, @descrizione, @tipo, @sezionale)",
                    new { r.codice, r.descrizione, r.tipo, sezionale = r.sezionale ?? "" }, tx) > 0) registri++;
            log.Add($"Voci CEE nuove: {cee} · causali nuove: {causali} · registri IVA nuovi: {registri}.");
            var mancanti = c.movimenti.Select(m => m.causaleCodice).Distinct().ToList();
            var causaliDb = (await cn.QueryAsync<string>("SELECT codice FROM berp.Causali", transaction: tx)).ToHashSet();
            var senzaCausale = mancanti.Where(k => !causaliDb.Contains(k)).ToList();
            if (senzaCausale.Count > 0) throw new InvalidDataException($"Registrazioni con causali che non esistono: {string.Join(", ", senzaCausale)}.");

            var statoEs = c.statoEsercizio ?? "C";
            if (await cn.ExecuteAsync("IF NOT EXISTS (SELECT 1 FROM berp.Esercizi WHERE anno = @anno) INSERT INTO berp.Esercizi (anno, stato) VALUES (@anno, @statoEs)", new { anno, statoEs }, tx) > 0)
                log.Add($"Esercizio {anno} creato ({(statoEs == "C" ? "chiuso: non accetta nuove registrazioni" : "aperto")}).");

            // registrazioni e righe
            var tm = Tabella(("id", typeof(int)), ("anno", typeof(short)), ("numeroRegistrazione", typeof(int)), ("dataRegistrazione", typeof(DateTime)),
                ("causaleCodice", typeof(string)), ("descrizione", typeof(string)), ("numeroDocumento", typeof(string)), ("dataCompetenzaIVA", typeof(DateTime)),
                ("totale", typeof(decimal)), ("origine", typeof(string)), ("creatoDa", typeof(string)));
            var tr = Tabella(("movimentoId", typeof(int)), ("riga", typeof(int)), ("conto", typeof(string)), ("dare", typeof(decimal)), ("avere", typeof(decimal)), ("descrizione", typeof(string)));
            foreach (var m in c.movimenti)
            {
                var d = Data(m.dataRegistrazione);
                tm.Rows.Add(m.id, (short)anno, m.numeroRegistrazione, d, m.causaleCodice, Taglia(m.descrizione, 500) ?? "", V(Taglia(m.numeroDocumento, 50)), d, m.totale,
                    Taglia(m.origine, 10) ?? origine, Taglia(utente, 100) ?? "");
                var i = 0;
                foreach (var r in m.righe) tr.Rows.Add(m.id, ++i, r.conto, r.dare, r.avere, V(Taglia(r.descrizione, 500)));
            }
            await Bulk(cn, tx, "berp.Movimenti", tm);
            await Bulk(cn, tx, "berp.MovimentiRighe", tr);
            log.Add($"Registrazioni: {tm.Rows.Count}, righe {tr.Rows.Count}, dare = avere € {c.controlli.dare.ToString("N2", CultureInfo.GetCultureInfo("it-IT"))}.");

            // registro IVA, prima nota di tesoreria, liquidazioni
            var tg = Tabella(("registro", typeof(string)), ("tipoRegistro", typeof(string)), ("protocollo", typeof(int)), ("dataRegistrazione", typeof(DateTime)),
                ("numeroDocumento", typeof(string)), ("dataDocumento", typeof(DateTime)), ("ragioneSociale", typeof(string)), ("codiceIVA", typeof(string)),
                ("aliquota", typeof(decimal)), ("imponibile", typeof(decimal)), ("imposta", typeof(decimal)), ("impostaIndetraibile", typeof(decimal)));
            foreach (var r in c.registroIva ?? [])
                tg.Rows.Add(r.registro, r.tipoRegistro, V(r.protocollo), Data(r.dataRegistrazione), V(Taglia(r.numeroDocumento, 50)),
                    DataOk(r.dataDocumento) ? (object)Data(r.dataDocumento!) : DBNull.Value, V(Taglia(r.ragioneSociale, 300)), V(r.codiceIVA), V(r.aliquota), r.imponibile, r.imposta, r.impostaIndetraibile);
            await Bulk(cn, tx, "berp.RegistroIvaStorico", tg);
            var tp = Tabella(("registrazione", typeof(int)), ("data", typeof(DateTime)), ("conto", typeof(string)), ("importo", typeof(decimal)), ("controparte", typeof(string)),
                ("descrizione", typeof(string)), ("categoria", typeof(string)), ("interno", typeof(bool)), ("versamento", typeof(bool)), ("rettifica", typeof(bool)), ("storno", typeof(bool)));
            foreach (var r in c.primaNota ?? [])
                tp.Rows.Add(V(r.registrazione), Data(r.data), V(Taglia(r.conto, 200)), r.importo, V(Taglia(r.controparte, 300)), V(Taglia(r.descrizione, 500)),
                    V(Taglia(r.categoria, 100)), r.interno, r.versamento, r.rettifica, r.storno);
            await Bulk(cn, tx, "berp.PrimaNotaStorico", tp);
            var tl = Tabella(("anno", typeof(short)), ("periodo", typeof(byte)), ("periodicita", typeof(string)), ("dataInizio", typeof(DateTime)), ("dataFine", typeof(DateTime)),
                ("totOperazioniAttive", typeof(decimal)), ("totOperazioniPassive", typeof(decimal)), ("ivaEsigibile", typeof(decimal)), ("ivaDetratta", typeof(decimal)),
                ("ivaDovuta", typeof(decimal)), ("debitoPrecedente", typeof(decimal)), ("creditoPrecedente", typeof(decimal)), ("creditoAnnoPrecedente", typeof(decimal)),
                ("creditiImposta", typeof(decimal)), ("interessi", typeof(decimal)), ("acconto", typeof(decimal)), ("importoDaVersare", typeof(decimal)),
                ("importoACredito", typeof(decimal)), ("definitiva", typeof(bool)));
            foreach (var l in c.liquidazioni ?? [])
                tl.Rows.Add((short)anno, (byte)l.periodo, l.periodicita ?? "M", Data(l.dataInizio), Data(l.dataFine), l.totOperazioniAttive, l.totOperazioniPassive, l.ivaEsigibile,
                    l.ivaDetratta, l.ivaDovuta, l.debitoPrecedente, l.creditoPrecedente, l.creditoAnnoPrecedente, l.creditiImposta, l.interessi, l.acconto, l.importoDaVersare,
                    l.importoACredito, l.definitiva);
            await Bulk(cn, tx, "berp.LiquidazioniIva", tl);
            log.Add($"Registro IVA: {tg.Rows.Count} righe · prima nota di tesoreria: {tp.Rows.Count} movimenti · liquidazioni IVA: {tl.Rows.Count}.");

            // fatture ricevute ricostruite dal giornale
            var tf = Tabella(("id", typeof(int)), ("nomeFile", typeof(string)), ("partitaIVAFornitore", typeof(string)), ("denominazioneFornitore", typeof(string)),
                ("tipoDocumento", typeof(string)), ("numero", typeof(string)), ("data", typeof(DateTime)), ("imponibile", typeof(decimal)), ("imposta", typeof(decimal)),
                ("totale", typeof(decimal)), ("ritenutaImporto", typeof(decimal)), ("stato", typeof(string)), ("categoria", typeof(string)));
            var tfr = Tabella(("fatturaId", typeof(int)), ("aliquota", typeof(decimal)), ("natura", typeof(string)), ("imponibile", typeof(decimal)), ("imposta", typeof(decimal)),
                ("codice", typeof(string)), ("conto", typeof(string)));
            foreach (var f in fp)
            {
                tf.Rows.Add(f.id, V(Taglia(f.nomeFile, 200)), V(Taglia(f.partitaIVAFornitore, 30)), V(Taglia(f.denominazioneFornitore, 300)), Taglia(f.tipoDocumento, 5) ?? "TD01",
                    V(Taglia(f.numero, 50)), Data(f.data), f.imponibile, f.imposta, f.totale, f.ritenutaImporto, Taglia(f.stato, 1) ?? "R", V(Taglia(f.categoria, 100)));
                foreach (var r in f.riepiloghi ?? []) tfr.Rows.Add(f.id, V(r.aliquota), V(Taglia(r.natura, 10)), r.imponibile, r.imposta, V(Taglia(r.codice, 10)), V(Taglia(r.conto, 30)));
            }
            await Bulk(cn, tx, "berp.FatturePassive", tf);
            await Bulk(cn, tx, "berp.FatturePassiveRiepiloghi", tfr);
            log.Add($"Fatture ricevute: {tf.Rows.Count} ({tfr.Rows.Count} righe di riepilogo IVA).");

            // finanziamenti: crea quelli che mancano (anche estinti), poi stock al 1° gennaio e variazioni dell'anno
            var nFin = c.finanziamenti is { } fin ? await FinanziamentiAsync(cn, tx, fin, anno, origine, soloMancanti: false, log) : (0, 0, 0);

            // controllo finale nel database
            var fine = await cn.QueryFirstAsync<(int n, int r, decimal d, decimal a, int squadrate)>(@"SELECT
                (SELECT COUNT(*) FROM berp.Movimenti WHERE anno = @anno),
                (SELECT COUNT(*) FROM berp.MovimentiRighe r JOIN berp.Movimenti m ON m.id = r.movimentoId WHERE m.anno = @anno),
                (SELECT COALESCE(SUM(r.dare), 0) FROM berp.MovimentiRighe r JOIN berp.Movimenti m ON m.id = r.movimentoId WHERE m.anno = @anno),
                (SELECT COALESCE(SUM(r.avere), 0) FROM berp.MovimentiRighe r JOIN berp.Movimenti m ON m.id = r.movimentoId WHERE m.anno = @anno),
                (SELECT COUNT(*) FROM (SELECT r.movimentoId FROM berp.MovimentiRighe r JOIN berp.Movimenti m ON m.id = r.movimentoId WHERE m.anno = @anno
                    GROUP BY r.movimentoId HAVING SUM(r.dare) <> SUM(r.avere)) x)", new { anno }, tx);
            if (fine.n != c.controlli.movimenti || fine.r != c.controlli.righe || fine.d != c.controlli.dare || fine.a != c.controlli.avere || fine.squadrate > 0)
                throw new InvalidDataException($"Controllo finale non superato: nel database {fine.n} registrazioni, {fine.r} righe, dare {fine.d}, avere {fine.a}, {fine.squadrate} squadrate.");
            var risultato = await cn.ExecuteScalarAsync<decimal>(@"SELECT COALESCE(SUM(r.avere - r.dare), 0) FROM berp.MovimentiRighe r JOIN berp.Movimenti m ON m.id = r.movimentoId
                JOIN berp.Conti k ON k.codice = r.conto WHERE m.anno = @anno AND k.sezione IN ('C', 'R')
                AND m.causaleCodice NOT IN (SELECT codice FROM berp.Causali WHERE tipo = 'CH')", new { anno }, tx);
            log.Add($"Controllo finale superato. Risultato dell'esercizio {anno} (ricavi meno costi, chiusura esclusa): € {risultato.ToString("N2", CultureInfo.GetCultureInfo("it-IT"))}.");

            if (!simulazione)
            {
                var tabelle = new[] { ("berp.Movimenti", tm.Rows.Count), ("berp.MovimentiRighe", tr.Rows.Count), ("berp.RegistroIvaStorico", tg.Rows.Count),
                    ("berp.PrimaNotaStorico", tp.Rows.Count), ("berp.LiquidazioniIva", tl.Rows.Count), ("berp.FatturePassive", tf.Rows.Count),
                    ("berp.Finanziamenti", nFin.Item1), ("berp.FinanziamentiStock", nFin.Item2), ("berp.FinanziamentiVariazioni", nFin.Item3) };
                foreach (var (tabella, n) in tabelle.Where(t => t.Item2 > 0))
                    await cn.ExecuteAsync("INSERT INTO berp.DatiCaricamenti (tabella, righe, origine, utente) VALUES (@tabella, @n, @origine, @utente)",
                        new { tabella, n, origine = Taglia($"esercizio storico {anno}: {c.fonte}", 400), utente = Taglia(utente, 100) }, tx);
                await tx.CommitAsync();
                log.Add($"Esercizio {anno} registrato.");
            }
            else
            {
                await tx.RollbackAsync();
                log.Add("Simulazione: nessuna modifica scritta nel database.");
            }
            return new Esito(anno, simulazione, log);
        }
        catch
        {
            if (tx.Connection is not null) await tx.RollbackAsync();
            throw;
        }
    }

    /// <summary>
    /// Finanziamenti di un esercizio già caricato: crea quelli che mancano (per esempio gli estinti, che un caricamento precedente aveva saltato)
    /// e aggiunge stock e variazioni dell'anno solo ai finanziamenti che per quell'anno non hanno né stock né variazioni.
    /// Non modifica e non cancella niente. Con simulazione annulla la transazione alla fine.
    /// </summary>
    public static async Task<Esito> CompletaFinanziamentiAsync(Db db, Contenuto c, bool simulazione, string utente)
    {
        var errori = Controlla(c);
        if (c.finanziamenti?.anagrafica is not { Count: > 0 })
            errori.Add("Il file non contiene l'anagrafica dei finanziamenti: va preparato con la versione aggiornata di previsio_esercizio.py.");
        if (errori.Count > 0) throw new InvalidDataException(string.Join(" ", errori));
        var log = new List<string>();
        var anno = c.anno;
        var origine = string.IsNullOrWhiteSpace(c.origine) ? "SYSDAT" : c.origine!;
        await using var cn = await db.ApriAsync();
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync();
        try
        {
            var mov = await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM berp.Movimenti WHERE anno = @anno", new { anno }, tx);
            if (mov == 0) throw new InvalidDataException($"L'esercizio {anno} non è ancora caricato: si carica tutto il file con «Avvia la simulazione» senza la casella dei soli finanziamenti.");
            log.Add($"Esercizio {anno} già presente con {mov} registrazioni: si completano solo i finanziamenti.");
            var n = await FinanziamentiAsync(cn, tx, c.finanziamenti!, anno, origine, soloMancanti: true, log);
            if (!simulazione)
            {
                foreach (var (tabella, righe) in new[] { ("berp.Finanziamenti", n.Item1), ("berp.FinanziamentiStock", n.Item2), ("berp.FinanziamentiVariazioni", n.Item3) }.Where(t => t.Item2 > 0))
                    await cn.ExecuteAsync("INSERT INTO berp.DatiCaricamenti (tabella, righe, origine, utente) VALUES (@tabella, @righe, @origine, @utente)",
                        new { tabella, righe, origine = Taglia($"finanziamenti dell'esercizio storico {anno}: {c.fonte}", 400), utente = Taglia(utente, 100) }, tx);
                await tx.CommitAsync();
                log.Add($"Finanziamenti dell'esercizio {anno} registrati.");
            }
            else
            {
                await tx.RollbackAsync();
                log.Add("Simulazione: nessuna modifica scritta nel database.");
            }
            return new Esito(anno, simulazione, log);
        }
        catch
        {
            if (tx.Connection is not null) await tx.RollbackAsync();
            throw;
        }
    }

    /// <summary>
    /// Crea i finanziamenti dell'anagrafica che mancano (stesso codice), poi scrive stock al 1° gennaio e variazioni dell'anno.
    /// soloMancanti: salta i finanziamenti che per l'anno hanno già stock o variazioni (esercizio già caricato).
    /// Restituisce quanti finanziamenti, stock e variazioni ha scritto.
    /// </summary>
    static async Task<(int, int, int)> FinanziamentiAsync(SqlConnection cn, SqlTransaction tx, Finanziamenti fin, int anno, string origine, bool soloMancanti, List<string> log)
    {
        var it = CultureInfo.GetCultureInfo("it-IT");
        var finDb = (await cn.QueryAsync<(int id, string codice)>("SELECT id, codice FROM berp.Finanziamenti", transaction: tx))
            .GroupBy(x => x.codice, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().id, StringComparer.OrdinalIgnoreCase);
        var idConti = (await cn.QueryAsync<(int id, string codice)>("SELECT id, codice FROM berp.Conti", transaction: tx)).ToDictionary(x => x.codice, x => x.id, StringComparer.OrdinalIgnoreCase);
        int? Id(string? codice) => codice is not null && idConti.TryGetValue(codice, out var id) ? id : null;

        var creati = new List<string>(); var estinti = 0; var senzaConto = new List<string>();
        foreach (var a in fin.anagrafica ?? [])
        {
            if (finDb.ContainsKey(a.codice)) continue;
            if (Id(a.contoDebito) is not int debito) { senzaConto.Add(a.codice); continue; }
            var note = $"Creato dall'esercizio storico {anno} ({origine})" + (a.attivo ? "" : $": estinto nel {anno}") +
                       (a.debitoFine is decimal d ? $", debito residuo al 31/12/{anno} € {d.ToString("N2", it)}" : "") + ".";
            var id = await cn.ExecuteScalarAsync<int>(@"INSERT INTO berp.Finanziamenti (codice, descrizione, tipo, contoDebitoId, contoBancaId, contoInteressiId, contoSpeseId, attivo, note)
                OUTPUT INSERTED.id VALUES (@codice, @descrizione, @tipo, @debito, @banca, @interessi, @spese, @attivo, @note)",
                new { codice = Taglia(a.codice, 30), descrizione = Taglia(a.descrizione, 200), tipo = Taglia(a.tipo, 20) ?? "FINANZIAMENTO", debito,
                      banca = Id(a.contoBanca), interessi = Id(a.contoInteressi), spese = Id(a.contoSpese), a.attivo, note = Taglia(note, 1000) }, tx);
            finDb[a.codice] = id; creati.Add(a.codice); if (!a.attivo) estinti++;
        }
        if (fin.anagrafica is not null)
            log.Add($"Anagrafica dei finanziamenti: {creati.Count} creati" + (estinti > 0 ? $" ({estinti} estinti, segnati come non attivi)" : "") +
                    $", {fin.anagrafica.Count - creati.Count - senzaConto.Count} c'erano già e non sono stati toccati" +
                    (senzaConto.Count > 0 ? $"; saltati {senzaConto.Count} senza il conto del debito nel piano dei conti: {string.Join(", ", senzaConto)}" : "") + ".");

        // con l'esercizio già caricato: si salta il finanziamento che per l'anno ha già stock o variazioni
        var giaFatti = new HashSet<int>();
        HashSet<int> idMov = [];
        if (soloMancanti)
        {
            giaFatti = (await cn.QueryAsync<int>(@"SELECT finanziamentoId FROM berp.FinanziamentiStock WHERE anno = @anno
                UNION SELECT finanziamentoId FROM berp.FinanziamentiVariazioni WHERE data >= @da AND data < @a",
                new { anno, da = new DateTime(anno, 1, 1), a = new DateTime(anno + 1, 1, 1) }, tx)).ToHashSet();
            idMov = (await cn.QueryAsync<int>("SELECT id FROM berp.Movimenti WHERE anno = @anno", new { anno }, tx)).ToHashSet();
        }
        int stock = 0, giaStock = 0, nVar = 0; var sconosciuti = new HashSet<string>(); var saltati = new HashSet<string>();
        foreach (var s in fin.stock ?? [])
        {
            if (!finDb.TryGetValue(s.codice, out var fid)) { sconosciuti.Add(s.codice); continue; }
            if (giaFatti.Contains(fid)) { saltati.Add(s.codice); continue; }
            var n = await cn.ExecuteAsync(@"IF NOT EXISTS (SELECT 1 FROM berp.FinanziamentiStock WHERE finanziamentoId = @fid AND anno = @anno)
                INSERT INTO berp.FinanziamentiStock (finanziamentoId, anno, stock, nota) VALUES (@fid, @anno, @stock, @nota)", new { fid, anno, s.stock, nota = Taglia(s.nota, 500) }, tx);
            if (n > 0) stock++; else giaStock++;
        }
        foreach (var v in fin.variazioni ?? [])
        {
            if (!finDb.TryGetValue(v.codice, out var fid)) { sconosciuti.Add(v.codice); continue; }
            if (giaFatti.Contains(fid)) { saltati.Add(v.codice); continue; }
            var movimentoId = soloMancanti && v.movimentoId is int m && !idMov.Contains(m) ? null : v.movimentoId;   // collegamento solo a registrazioni che esistono
            nVar += await cn.ExecuteAsync(@"INSERT INTO berp.FinanziamentiVariazioni (finanziamentoId, data, tipo, quotaCapitale, quotaInteressi, spese, contoBancaId, descrizione, movimentoId, origine)
                VALUES (@fid, @data, @tipo, @quotaCapitale, @quotaInteressi, @spese, @banca, @descrizione, @movimentoId, @origine)",
                new { fid, data = Data(v.data), v.tipo, v.quotaCapitale, v.quotaInteressi, v.spese, banca = Id(v.contoBanca), descrizione = Taglia(v.descrizione, 500), movimentoId, origine = Taglia(origine, 10) }, tx);
        }
        log.Add($"Finanziamenti: stock al 01/01/{anno} per {stock} finanziamenti" + (giaStock > 0 ? $" ({giaStock} avevano già lo stock e non sono stati toccati)" : "") +
                $", {nVar} variazioni" + (saltati.Count > 0 ? $"; {saltati.Count} finanziamenti avevano già i dati del {anno} e non sono stati toccati" : "") +
                (sconosciuti.Count > 0 ? $"; saltati {sconosciuti.Count} conti che non sono fra i finanziamenti: {string.Join(", ", sconosciuti.Order())}" : "") + ".");
        return (creati.Count, stock, nVar);
    }

    static string? Taglia(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
