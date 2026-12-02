using System.Data;
using Microsoft.Data.SqlClient;

namespace Previsio.Core.Data;

/// <summary>Crea connessioni SQL Server dalla stringa "ConnectionStrings:Previsio".</summary>
public sealed class Db
{
    public string ConnectionString { get; }
    public Db(string connectionString) => ConnectionString = connectionString;

    public SqlConnection Apri()
    {
        var c = new SqlConnection(ConnectionString);
        c.Open();
        return c;
    }

    public async Task<SqlConnection> ApriAsync(CancellationToken ct = default)
    {
        var c = new SqlConnection(ConnectionString);
        await c.OpenAsync(ct);
        return c;
    }
}
