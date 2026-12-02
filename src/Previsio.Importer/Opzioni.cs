namespace Previsio.Importer;

/// <summary>Riga di comando: primo argomento il comando, poi coppie --opzione valore (o --flag).</summary>
public sealed class Opzioni
{
    public string? Comando { get; private init; }
    private readonly Dictionary<string, string?> _v = new(StringComparer.OrdinalIgnoreCase);

    public static Opzioni Parse(string[] args)
    {
        var o = new Opzioni { Comando = args.Length > 0 ? args[0].ToLowerInvariant() : null };
        for (var i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            var k = args[i][2..];
            var v = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null;
            o._v[k] = v;
        }
        return o;
    }

    public string? Get(string k) => _v.TryGetValue(k, out var v) ? v : null;
    public bool Has(string k) => _v.ContainsKey(k);
}
