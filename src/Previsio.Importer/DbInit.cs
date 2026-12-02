using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Previsio.Importer;

/// <summary>
/// Crea il database se manca ed esegue gli script SQL in ordine. Gli script sono idempotenti: creano solo ciò che manca
/// e non cancellano mai tabelle o dati. Assegna i permessi agli account Windows indicati.
/// </summary>
public static partial class DbInit
{
    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Go();
    [GeneratedRegex(@"^[\w\\ .$-]+$")] private static partial Regex NomeLogin();
    [GeneratedRegex(@"\b(DROP\s+(TABLE|SCHEMA|DATABASE)|TRUNCATE\s+TABLE)\b", RegexOptions.IgnoreCase)] private static partial Regex Distruttivo();

    public static async Task<int> EseguiAsync(string connectionString, string cartellaSql, string? utenteWeb)
    {
        var b = new SqlConnectionStringBuilder(connectionString);
        var nomeDb = b.InitialCatalog;
        if (string.IsNullOrWhiteSpace(nomeDb)) throw new InvalidOperationException("La stringa di connessione deve indicare Database=...");

        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ToString();
        using (var c = new SqlConnection(master))
        {
            await c.OpenAsync();
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.databases WHERE name = @nomeDb", new { nomeDb }) == 0)
            {
                Console.WriteLine($"Creo il database {nomeDb}…");
                await c.ExecuteAsync($"CREATE DATABASE [{nomeDb.Replace("]", "]]")}]");
            }
        }

        var script = Directory.GetFiles(cartellaSql, "*.sql").OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (script.Count == 0) throw new FileNotFoundException($"Nessuno script SQL in {cartellaSql}");
        // protezione: nessuno script deve contenere istruzioni che cancellano tabelle o dati
        foreach (var f in script)
            if (Distruttivo().IsMatch(await File.ReadAllTextAsync(f)))
                throw new InvalidOperationException($"{Path.GetFileName(f)} contiene DROP/TRUNCATE: non lo eseguo.");

        var lotti = 0;
        using (var c = new SqlConnection(connectionString))
        {
            await c.OpenAsync();
            foreach (var f in script)
            {
                Console.WriteLine($"Eseguo {Path.GetFileName(f)}…");
                foreach (var lotto in Go().Split(await File.ReadAllTextAsync(f)).Where(x => !string.IsNullOrWhiteSpace(x)))
                {
                    await c.ExecuteAsync(lotto, commandTimeout: 300);
                    lotti++;
                }
            }
            if (!string.IsNullOrWhiteSpace(utenteWeb)) await ConcediAsync(c, utenteWeb, "db_datareader", "db_datawriter");
        }
        return lotti;
    }

    private static async Task ConcediAsync(SqlConnection c, string login, params string[] ruoli)
    {
        if (!NomeLogin().IsMatch(login)) throw new ArgumentException($"Nome account non valido: {login}");
        var q = login.Replace("]", "]]");
        var s = login.Replace("'", "''");
        Console.WriteLine($"Permessi per {login}: {string.Join(", ", ruoli)}");
        await c.ExecuteAsync($"IF SUSER_ID(N'{s}') IS NULL CREATE LOGIN [{q}] FROM WINDOWS;", commandTimeout: 60);
        await c.ExecuteAsync($"IF USER_ID(N'{s}') IS NULL CREATE USER [{q}] FOR LOGIN [{q}];");
        foreach (var r in ruoli) await c.ExecuteAsync($"ALTER ROLE [{r}] ADD MEMBER [{q}];");
    }
}
