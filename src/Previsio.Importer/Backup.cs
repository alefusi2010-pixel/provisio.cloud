using Dapper;
using Microsoft.Data.SqlClient;

namespace Previsio.Importer;

/// <summary>Backup completo COPY_ONLY (non altera la catena dei backup esistenti) di uno o più database.</summary>
public static class Backup
{
    public static async Task<int> EseguiAsync(string connectionString, string cartella, string? altriDb)
    {
        Directory.CreateDirectory(cartella);
        var nomi = new List<string> { new SqlConnectionStringBuilder(connectionString).InitialCatalog };
        if (!string.IsNullOrWhiteSpace(altriDb)) nomi.AddRange(altriDb.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ToString();
        using var c = new SqlConnection(master);
        await c.OpenAsync();
        var fatti = 0;
        foreach (var nome in nomi.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.databases WHERE name = @nome", new { nome }) == 0)
            { Console.WriteLine($"Database {nome} non presente: salto."); continue; }
            var file = Path.Combine(cartella, $"{nome}-{DateTime.Now:yyyyMMdd-HHmmss}.bak");
            Console.WriteLine($"Backup di {nome} in {file}…");
            await c.ExecuteAsync($"BACKUP DATABASE [{nome.Replace("]", "]]")}] TO DISK = @file WITH COPY_ONLY, INIT, CHECKSUM", new { file }, commandTimeout: 3600);
            await c.ExecuteAsync("RESTORE VERIFYONLY FROM DISK = @file WITH CHECKSUM", new { file }, commandTimeout: 3600);
            fatti++;
        }
        return fatti;
    }
}
