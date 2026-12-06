using System.Net;
using System.Net.Mail;
using System.Text.RegularExpressions;

namespace Previsio.Web;

/// <summary>
/// Invio di posta con SMTP. Configurazione sul server (appsettings.Production.json, mai nel repository):
/// "Posta": { "Host": "...", "Porta": 587, "Ssl": true, "Utente": "...", "Password": "...", "Mittente": "...", "NomeMittente": "..." }.
/// </summary>
public static partial class Posta
{
    public static bool Configurata(IConfiguration conf) => !string.IsNullOrWhiteSpace(conf["Posta:Host"]) && !string.IsNullOrWhiteSpace(conf["Posta:Mittente"]);

    [GeneratedRegex(@"^[^@\s,;<>""]+@[^@\s,;<>""]+\.[^@\s,;<>""]+$")]
    private static partial Regex Formato();

    /// <summary>Indirizzi separati da virgola, punto e virgola o spazi; null se uno non è valido o non ce n'è nessuno (massimo 10).</summary>
    public static List<string>? Indirizzi(string? testo)
    {
        var l = (testo ?? "").Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return l.Count is 0 or > 10 || l.Any(x => x.Length > 200 || !Formato().IsMatch(x)) ? null : l;
    }

    public static async Task InviaAsync(IConfiguration conf, IReadOnlyList<string> a, string oggetto, string testo, string nomeAllegato, byte[] allegato, string? rispondiA = null)
    {
        using var m = new MailMessage { From = new MailAddress(conf["Posta:Mittente"]!, conf["Posta:NomeMittente"] ?? "Previsio"), Subject = oggetto, Body = testo };
        foreach (var x in a) m.To.Add(x);
        if (!string.IsNullOrWhiteSpace(rispondiA) && Formato().IsMatch(rispondiA)) m.ReplyToList.Add(rispondiA);
        using var ms = new MemoryStream(allegato);
        m.Attachments.Add(new Attachment(ms, nomeAllegato, "application/pdf"));
        using var c = new SmtpClient(conf["Posta:Host"], int.TryParse(conf["Posta:Porta"], out var p) ? p : 587)
        {
            EnableSsl = !string.Equals(conf["Posta:Ssl"], "false", StringComparison.OrdinalIgnoreCase),
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = 60_000,
        };
        if (!string.IsNullOrWhiteSpace(conf["Posta:Utente"])) c.Credentials = new NetworkCredential(conf["Posta:Utente"], conf["Posta:Password"]);
        await c.SendMailAsync(m);
    }
}
