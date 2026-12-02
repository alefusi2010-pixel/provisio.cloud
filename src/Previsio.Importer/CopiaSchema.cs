using Dapper;
using Microsoft.Data.SqlClient;

namespace Previsio.Importer;

/// <summary>
/// Copia i dati di uno schema (es. ifm) da un altro database (es. quello di tariffe.vip) a Previsio. Il database di origine
/// è solo letto. Si riempiono soltanto le tabelle di destinazione vuote, tutto in una transazione; --simulazione annulla alla fine.
/// </summary>
public static class CopiaSchema
{
    public static async Task<int> EseguiAsync(string destinazione, string? origine, string schema, bool simulazione)
    {
        if (string.IsNullOrWhiteSpace(origine)) throw new ArgumentException("Indica il database di origine: --da \"Server=...;Database=...\" oppure ConnectionStrings:Origine");
        using var src = new SqlConnection(origine);
        using var dst = new SqlConnection(destinazione);
        await src.OpenAsync(); await dst.OpenAsync();
        var tabelle = (await src.QueryAsync<string>("SELECT t.name FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = @schema ORDER BY t.name", new { schema })).ToList();
        if (tabelle.Count == 0) throw new InvalidOperationException($"Nessuna tabella {schema}.* nel database di origine.");
        using var tx = dst.BeginTransaction();
        var totale = 0;
        foreach (var t in tabelle)
        {
            var nome = $"[{schema}].[{t}]";
            if (await dst.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.tables WHERE object_id = OBJECT_ID(@n)", new { n = nome }, tx) == 0)
            { Console.WriteLine($"  {nome}: manca in Previsio (esegui prima db-init), salto."); continue; }
            if (await dst.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {nome}", transaction: tx) > 0)
            { Console.WriteLine($"  {nome}: già con dati, non toccata."); continue; }
            var colSrc = (await src.QueryAsync<string>("SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(@n) AND is_computed = 0", new { n = nome })).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var colDst = (await dst.QueryAsync<string>("SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(@n) AND is_computed = 0 AND system_type_id <> 189", new { n = nome }, tx)).ToList();
            var comuni = colDst.Where(colSrc.Contains).ToList();
            var mancanti = colSrc.Except(colDst, StringComparer.OrdinalIgnoreCase).ToList();
            if (mancanti.Count > 0) Console.WriteLine($"  {nome}: colonne non presenti in Previsio, ignorate: {string.Join(", ", mancanti)}");
            var elenco = string.Join(", ", comuni.Select(c => $"[{c}]"));
            using var cmd = new SqlCommand($"SELECT {elenco} FROM {nome}", src) { CommandTimeout = 600 };
            using var r = await cmd.ExecuteReaderAsync();
            using var bulk = new SqlBulkCopy(dst, SqlBulkCopyOptions.KeepIdentity | SqlBulkCopyOptions.CheckConstraints, tx) { DestinationTableName = nome, BulkCopyTimeout = 600 };
            foreach (var c in comuni) bulk.ColumnMappings.Add(c, c);
            await bulk.WriteToServerAsync(r);
            var n = await dst.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {nome}", transaction: tx);
            Console.WriteLine($"  {nome}: {n} righe");
            totale += n;
        }
        if (simulazione) { tx.Rollback(); Console.WriteLine("Simulazione: nessuna modifica salvata."); }
        else tx.Commit();
        return totale;
    }
}
