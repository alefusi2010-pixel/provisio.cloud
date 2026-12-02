using Dapper;
using Previsio.Core.Berp;
using Previsio.Core.Data;

namespace Previsio.Importer;

/// <summary>
/// Crea o aggiorna un utente di Previsio. La password si digita al prompt (non resta nella cronologia della shell)
/// oppure arriva dalla variabile d'ambiente PREVISIO_PASSWORD.
///   utente --username paolo --ruolo ADMIN [--nome "Paolo"] [--email x@y.it]
///   utente --username paolo --disattiva | --elenco
/// </summary>
public static class Utenti
{
    static readonly string[] Ruoli = ["ADMIN", "CONTABILE", "LETTURA"];

    public static async Task<int> EseguiAsync(Db db, Opzioni o)
    {
        using var c = await db.ApriAsync();
        if (o.Has("elenco"))
        {
            foreach (var u in await c.QueryAsync<(string username, string ruolo, bool attivo, DateTime? ultimoAccesso)>(
                "SELECT username, ruolo, attivo, ultimoAccesso FROM previsio.Utenti ORDER BY username"))
                Console.WriteLine($"  {u.username,-20} {u.ruolo,-10} {(u.attivo ? "attivo" : "disattivato"),-12} {u.ultimoAccesso:yyyy-MM-dd HH:mm}");
            return 0;
        }
        var username = o.Get("username")?.Trim() ?? throw new ArgumentException("Indica --username");
        if (o.Has("disattiva"))
            return await c.ExecuteAsync("UPDATE previsio.Utenti SET attivo = 0 WHERE username = @username", new { username });

        var ruolo = (o.Get("ruolo") ?? "LETTURA").ToUpperInvariant();
        if (!Ruoli.Contains(ruolo)) throw new ArgumentException("Ruolo non valido: ADMIN, CONTABILE o LETTURA");
        var pwd = Environment.GetEnvironmentVariable("PREVISIO_PASSWORD") ?? LeggiPassword();
        if (pwd.Length < 10) throw new ArgumentException("La password deve avere almeno 10 caratteri.");
        var hash = Password.Hash(pwd);
        return await c.ExecuteAsync(@"MERGE previsio.Utenti AS t USING (SELECT @username AS username) AS s ON t.username = s.username
            WHEN MATCHED THEN UPDATE SET ruolo = @ruolo, passwordHash = @hash, attivo = 1, tentativiFalliti = 0, bloccatoFino = NULL,
                nome = COALESCE(@nome, t.nome), email = COALESCE(@email, t.email)
            WHEN NOT MATCHED THEN INSERT (username, nome, email, ruolo, passwordHash) VALUES (@username, @nome, @email, @ruolo, @hash);",
            new { username, ruolo, hash, nome = o.Get("nome"), email = o.Get("email") });
    }

    static string LeggiPassword()
    {
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        string Leggi(string prompt)
        {
            Console.Write(prompt);
            var s = new System.Text.StringBuilder();
            while (true)
            {
                var k = Console.ReadKey(intercept: true);
                if (k.Key == ConsoleKey.Enter) break;
                if (k.Key == ConsoleKey.Backspace) { if (s.Length > 0) s.Length--; }
                else if (!char.IsControl(k.KeyChar)) s.Append(k.KeyChar);
            }
            Console.WriteLine();
            return s.ToString();
        }
        var p1 = Leggi("Password: ");
        if (Leggi("Ripeti la password: ") != p1) throw new ArgumentException("Le due password non coincidono.");
        return p1;
    }
}
