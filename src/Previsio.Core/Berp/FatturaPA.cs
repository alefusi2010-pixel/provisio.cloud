using System.Formats.Asn1;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Previsio.Core.Berp;

/// <summary>
/// Lettura delle fatture elettroniche ricevute dai fornitori (FatturaPA / SDI): file .xml, .xml.p7m firmati
/// (anche in base64) e archivi .zip che li contengono. Un file può avere più fatture (lotto): una per ogni FatturaElettronicaBody.
/// Non tocca il database: restituisce testata, righe di dettaglio, riepiloghi IVA e pagamenti di ogni fattura.
/// </summary>
public static class FatturaPA
{
    public sealed record Riga(int NumeroLinea, string? TipoCessionePrestazione, string? CodiceArticolo, string Descrizione,
        decimal? Quantita, string? UnitaMisura, DateTime? DataInizioPeriodo, DateTime? DataFinePeriodo,
        decimal PrezzoUnitario, decimal? ScontoPerc, decimal? ScontoImporto, decimal PrezzoTotale,
        decimal AliquotaIVA, string? Natura, bool Ritenuta, string? RiferimentoAmministrazione);

    public sealed record Riepilogo(decimal Aliquota, string? Natura, decimal Imponibile, decimal Imposta, string? Esigibilita, string? RiferimentoNormativo);

    public sealed record Pagamento(string? Condizioni, string? Modalita, DateTime? DataScadenza, decimal Importo, string? Iban, string? Istituto);

    public sealed record Fattura(
        string NomeFile, string Hash, int Indice,
        string IdPaeseFornitore, string IdCodiceFornitore, string? CodiceFiscaleFornitore, string DenominazioneFornitore,
        string? IndirizzoFornitore, string? IdFiscaleCliente, string? DenominazioneCliente,
        string TipoDocumento, string Divisa, string Numero, DateTime Data,
        decimal Imponibile, decimal Imposta, decimal Totale, decimal? TotaleDichiarato, decimal Ritenuta, decimal Bollo, string? Causale,
        List<Riga> Righe, List<Riepilogo> Riepiloghi, List<Pagamento> Pagamenti, string Xml)
    {
        /// <summary>Partita IVA con il paese davanti (es. IT01234567890): è la chiave del fornitore.</summary>
        public string IdFiscaleFornitore => IdPaeseFornitore + IdCodiceFornitore;
    }

    public sealed record Esito(List<Fattura> Fatture, List<string> Errori);

    static FatturaPA() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Legge un file caricato: .xml, .p7m o .zip (anche con dentro altri .zip).</summary>
    public static Esito Leggi(string nomeFile, byte[] contenuto)
    {
        var esito = new Esito([], []);
        Leggi(nomeFile, contenuto, esito, 0);
        return esito;
    }

    static void Leggi(string nomeFile, byte[] dati, Esito esito, int livello)
    {
        if (dati.Length == 0) { esito.Errori.Add($"{nomeFile}: file vuoto."); return; }
        if (dati.Length > 4 && dati[0] == 'P' && dati[1] == 'K' && dati[2] == 3 && dati[3] == 4)
        {
            if (livello > 2) { esito.Errori.Add($"{nomeFile}: troppi archivi uno dentro l'altro."); return; }
            try
            {
                using var zip = new ZipArchive(new MemoryStream(dati), ZipArchiveMode.Read);
                var n = 0;
                foreach (var voce in zip.Entries)
                {
                    if (voce.FullName.EndsWith('/') || voce.Name.StartsWith('.') || voce.FullName.Contains("__MACOSX")) continue;
                    var est = Path.GetExtension(voce.Name).ToLowerInvariant();
                    if (est is not (".xml" or ".p7m" or ".zip")) continue;
                    // i metadati che lo SDI mette accanto a ogni fattura negli zip scaricati dal portale non sono fatture
                    if (voce.Name.EndsWith("_metaDato.xml", StringComparison.OrdinalIgnoreCase)) continue;
                    if (voce.Length > 50_000_000) { esito.Errori.Add($"{nomeFile}/{voce.FullName}: file troppo grande."); continue; }
                    using var s = voce.Open();
                    var ms = new MemoryStream();
                    s.CopyTo(ms);
                    n++;
                    Leggi($"{nomeFile}/{voce.FullName}", ms.ToArray(), esito, livello + 1);
                }
                if (n == 0) esito.Errori.Add($"{nomeFile}: nell'archivio non ci sono file .xml o .p7m.");
            }
            catch (InvalidDataException) { esito.Errori.Add($"{nomeFile}: archivio .zip non leggibile."); }
            return;
        }

        byte[] xml;
        try { xml = EstraiXml(dati); }
        catch (Exception e) when (e is AsnContentException or CryptographicException or FormatException or InvalidDataException)
        {
            esito.Errori.Add($"{nomeFile}: file firmato (.p7m) non leggibile ({e.Message}).");
            return;
        }

        XDocument doc;
        try
        {
            using var r = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc = XDocument.Load(r);
        }
        catch (Exception e) when (e is XmlException or ArgumentException or NotSupportedException)
        {
            esito.Errori.Add($"{nomeFile}: XML non valido ({e.Message}).");
            return;
        }
        if (doc.Root is null || doc.Root.Name.LocalName != "FatturaElettronica")
        {
            esito.Errori.Add($"{nomeFile}: non è una fattura elettronica (FatturaElettronica).");
            return;
        }
        try { esito.Fatture.AddRange(Interpreta(nomeFile, doc, xml)); }
        catch (FormatException e) { esito.Errori.Add($"{nomeFile}: {e.Message}"); }
    }

    /// <summary>Contenuto XML di un file: se è firmato CAdES (.p7m, binario DER/BER o base64) estrae il documento firmato.</summary>
    public static byte[] EstraiXml(byte[] dati)
    {
        var inizio = 0;
        while (inizio < dati.Length && (dati[inizio] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t')) inizio++;
        if (inizio < dati.Length && dati[inizio] == '<') return dati;
        if (inizio + 2 < dati.Length && dati[inizio] == 0xEF && dati[inizio + 1] == 0xBB && dati[inizio + 2] == 0xBF) return dati;
        if (inizio < dati.Length && dati[inizio] != 0x30)
        {
            // p7m salvato in base64 (a volte con intestazioni PEM)
            var testo = Encoding.ASCII.GetString(dati);
            var righe = testo.Split('\n').Select(r => r.Trim()).Where(r => r.Length > 0 && !r.StartsWith("-----"));
            dati = Convert.FromBase64String(string.Concat(righe));
        }
        // ContentInfo { contentType, [0] SignedData { version, digestAlgorithms, encapContentInfo { eContentType, [0] eContent } ... } }
        var ci = new AsnReader(dati, AsnEncodingRules.BER).ReadSequence();
        ci.ReadObjectIdentifier();
        var sd = ci.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
        sd.ReadInteger();
        sd.ReadSetOf();
        var eci = sd.ReadSequence();
        eci.ReadObjectIdentifier();
        if (!eci.HasData) throw new InvalidDataException("la firma non contiene il documento (firma separata)");
        var contenuto = eci.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadOctetString();
        // alcuni p7m sono firmati due volte: il contenuto è a sua volta un p7m
        return contenuto.Length > 0 && contenuto[0] == 0x30 ? EstraiXml(contenuto) : contenuto;
    }

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static XElement? E(XElement? x, params string[] percorso)
    {
        foreach (var p in percorso)
        {
            if (x is null) return null;
            x = x.Elements().FirstOrDefault(e => e.Name.LocalName == p);
        }
        return x;
    }
    static IEnumerable<XElement> Tutti(XElement? x, string nome) => x?.Elements().Where(e => e.Name.LocalName == nome) ?? [];
    static string? S(XElement? x, params string[] p) { var v = E(x, p)?.Value.Trim(); return string.IsNullOrEmpty(v) ? null : v; }
    static decimal? Dn(XElement? x, params string[] p) => S(x, p) is { } v && decimal.TryParse(v, NumberStyles.Number, Inv, out var d) ? d : null;
    static decimal D(XElement? x, params string[] p) => Dn(x, p) ?? 0;
    static DateTime? Dt(XElement? x, params string[] p) =>
        S(x, p) is { } v && DateTime.TryParseExact(v.Length >= 10 ? v[..10] : v, "yyyy-MM-dd", Inv, DateTimeStyles.None, out var d) ? d : null;
    static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    static IEnumerable<Fattura> Interpreta(string nomeFile, XDocument doc, byte[] xml)
    {
        var hash = Convert.ToHexString(SHA256.HashData(xml));
        var testo = DecodificaXml(xml);
        var testata = E(doc.Root, "FatturaElettronicaHeader");
        var ced = E(testata, "CedentePrestatore");
        var anaCed = E(ced, "DatiAnagrafici");
        var paese = S(anaCed, "IdFiscaleIVA", "IdPaese") ?? "IT";
        var codice = S(anaCed, "IdFiscaleIVA", "IdCodice") ?? S(anaCed, "CodiceFiscale")
            ?? throw new FormatException("manca la partita IVA o il codice fiscale del fornitore.");
        var den = S(anaCed, "Anagrafica", "Denominazione")
            ?? string.Join(" ", new[] { S(anaCed, "Anagrafica", "Nome"), S(anaCed, "Anagrafica", "Cognome") }.Where(s => s is not null));
        var sede = E(ced, "Sede");
        var indirizzo = string.Join(", ", new[] { S(sede, "Indirizzo"), S(sede, "CAP"), S(sede, "Comune"), S(sede, "Provincia") }.Where(s => s is not null));
        var anaCes = E(testata, "CessionarioCommittente", "DatiAnagrafici");
        var cliente = S(anaCes, "IdFiscaleIVA", "IdCodice") is { } pc ? (S(anaCes, "IdFiscaleIVA", "IdPaese") ?? "") + pc : S(anaCes, "CodiceFiscale");
        var denCliente = S(anaCes, "Anagrafica", "Denominazione")
            ?? string.Join(" ", new[] { S(anaCes, "Anagrafica", "Nome"), S(anaCes, "Anagrafica", "Cognome") }.Where(s => s is not null));

        var corpi = Tutti(doc.Root, "FatturaElettronicaBody").ToList();
        if (corpi.Count == 0) throw new FormatException("la fattura non ha il corpo (FatturaElettronicaBody).");
        for (var i = 0; i < corpi.Count; i++)
        {
            var b = corpi[i];
            var g = E(b, "DatiGenerali", "DatiGeneraliDocumento");
            var numero = S(g, "Numero") ?? throw new FormatException("manca il numero della fattura.");
            var data = Dt(g, "Data") ?? throw new FormatException($"manca la data della fattura {numero}.");
            var beni = E(b, "DatiBeniServizi");
            var righe = Tutti(beni, "DettaglioLinee").Select((l, k) =>
            {
                var sconto = E(l, "ScontoMaggiorazione");
                var segno = S(sconto, "Tipo") == "MG" ? -1 : 1;
                return new Riga(
                    (int?)Dn(l, "NumeroLinea") ?? k + 1, S(l, "TipoCessionePrestazione"),
                    string.Join(" ", Tutti(l, "CodiceArticolo").Select(c => S(c, "CodiceValore")).Where(s => s is not null)) is { Length: > 0 } ca ? ca : null,
                    S(l, "Descrizione") ?? "", Dn(l, "Quantita"), S(l, "UnitaMisura"), Dt(l, "DataInizioPeriodo"), Dt(l, "DataFinePeriodo"),
                    D(l, "PrezzoUnitario"), Dn(sconto, "Percentuale") * segno, Dn(sconto, "Importo") * segno, D(l, "PrezzoTotale"),
                    D(l, "AliquotaIVA"), S(l, "Natura"), S(l, "Ritenuta") == "SI", S(l, "RiferimentoAmministrazione"));
            }).ToList();
            var riep = Tutti(beni, "DatiRiepilogo").Select(r => new Riepilogo(D(r, "AliquotaIVA"), S(r, "Natura"), D(r, "ImponibileImporto"),
                D(r, "Imposta"), S(r, "EsigibilitaIVA"), S(r, "RiferimentoNormativo"))).ToList();
            var pag = Tutti(b, "DatiPagamento").SelectMany(p => Tutti(p, "DettaglioPagamento").Select(d => new Pagamento(
                S(p, "CondizioniPagamento"), S(d, "ModalitaPagamento"), Dt(d, "DataScadenzaPagamento"), D(d, "ImportoPagamento"),
                S(d, "IBAN"), S(d, "IstitutoFinanziario")))).ToList();
            var imponibile = R2(riep.Sum(r => r.Imponibile));
            var imposta = R2(riep.Sum(r => r.Imposta));
            var ritenuta = R2(Tutti(g, "DatiRitenuta").Sum(r => D(r, "ImportoRitenuta")));
            var bollo = D(g, "DatiBollo", "ImportoBollo");
            var dichiarato = Dn(g, "ImportoTotaleDocumento");
            var causale = string.Join(" ", Tutti(g, "Causale").Select(c => c.Value.Trim()).Where(s => s.Length > 0));
            yield return new Fattura(nomeFile, hash, i + 1, paese, codice, S(anaCed, "CodiceFiscale"), den, indirizzo.Length > 0 ? indirizzo : null,
                cliente, denCliente.Length > 0 ? denCliente : null,
                S(g, "TipoDocumento") ?? "TD01", S(g, "Divisa") ?? "EUR", numero, data,
                imponibile, imposta, dichiarato ?? R2(imponibile + imposta), dichiarato, ritenuta, bollo, causale.Length > 0 ? causale : null,
                righe, riep, pag, testo);
        }
    }

    /// <summary>Testo dell'XML con la codifica dichiarata (UTF-8 se non c'è), da salvare così com'è.</summary>
    static string DecodificaXml(byte[] xml)
    {
        using var r = new StreamReader(new MemoryStream(xml), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var testa = Encoding.ASCII.GetString(xml, 0, Math.Min(xml.Length, 200));
        var m = System.Text.RegularExpressions.Regex.Match(testa, "encoding=[\"']([A-Za-z0-9_-]+)[\"']");
        if (m.Success && !m.Groups[1].Value.StartsWith("utf", StringComparison.OrdinalIgnoreCase))
        {
            try { return Encoding.GetEncoding(m.Groups[1].Value).GetString(xml); } catch (ArgumentException) { }
        }
        return r.ReadToEnd();
    }
}
