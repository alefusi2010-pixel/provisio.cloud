using System.Globalization;
using System.Text.Json;

namespace Previsio.Core.Prospetto;

/// <summary>
/// Carta intestata dei business plan: logo (PNG o JPEG, da prospetto.CartaIntestata) e dati della società dai parametri dell'azienda di BERP
/// (berp.Parametri: ragione sociale, sede, P.IVA, C.F., REA, capitale sociale, contatti). Niente di questo sta nel repository.
/// </summary>
public sealed record CartaIntestata(string ragioneSociale, string? sede, string? contatti, string? datiLegali, byte[]? logo)
{
    static readonly CultureInfo It = CultureInfo.GetCultureInfo("it-IT");
    public const string RagioneSocialePredefinita = "Active Network S.p.A.";

    /// <summary>Dai parametri dell'azienda (JSON di berp.Parametri, può mancare) e dal logo.</summary>
    public static CartaIntestata Da(string? parametri, byte[]? logo)
    {
        Dictionary<string, string> v = new(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(parametri))
        {
            try
            {
                using var d = JsonDocument.Parse(parametri);
                if (d.RootElement.ValueKind == JsonValueKind.Object)
                    foreach (var p in d.RootElement.EnumerateObject())
                    {
                        var s = p.Value.ValueKind switch
                        {
                            JsonValueKind.String => p.Value.GetString(),
                            JsonValueKind.Number => p.Value.GetDecimal().ToString(CultureInfo.InvariantCulture),
                            _ => null
                        };
                        if (!string.IsNullOrWhiteSpace(s)) v[p.Name] = s.Trim();
                    }
            }
            catch (JsonException) { }
        }
        string? G(string k) => v.TryGetValue(k, out var s) ? s : null;
        string? Unisci(string sep, params string?[] parti) { var l = parti.Where(x => !string.IsNullOrWhiteSpace(x)).ToList(); return l.Count == 0 ? null : string.Join(sep, l); }

        var comune = Unisci(" ", G("cap"), G("comune"), G("provincia") is { } pr ? $"({pr})" : null);
        var sede = Unisci(", ", G("indirizzo"), comune);
        var contatti = Unisci(" · ", G("telefono") is { } t ? "Tel. " + t : null, G("email"), G("pec") is { } pec ? "PEC " + pec : null);
        string? capitale = null;
        if (G("capitaleSociale") is { } cs)
            capitale = decimal.TryParse(cs.Replace("€", "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var c) || decimal.TryParse(cs.Replace("€", "").Trim(), NumberStyles.Number, It, out c)
                ? "Capitale sociale € " + c.ToString(c == Math.Round(c) ? "N0" : "N2", It) : "Capitale sociale " + cs;
        var rea = G("reaNumero") is { } rn ? "REA " + (G("reaUfficio") is { } ru ? ru + "-" : "") + rn : null;
        var piva = G("partitaIVA");
        var cf = G("codiceFiscale");
        var legali = Unisci(" · ", sede is null ? null : "Sede legale " + sede, piva is null ? null : "P.IVA " + piva,
            cf is null || cf == piva ? null : "C.F. " + cf, rea, capitale);
        return new CartaIntestata(G("ragioneSociale") ?? RagioneSocialePredefinita, sede, contatti, legali, logo is { Length: > 0 } ? logo : null);
    }

    /// <summary>Tipo dell'immagine dai primi byte: "png", "jpeg" o null se non è un'immagine accettata.</summary>
    public static string? TipoImmagine(ReadOnlySpan<byte> b) =>
        b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? "png"
        : b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "jpeg"
        : null;
}
