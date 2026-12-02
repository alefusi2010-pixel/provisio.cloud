using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Previsio.Core.Berp;

public sealed record Bonifico(string Beneficiario, string Iban, decimal Importo, string Causale, string EndToEndId);
public sealed record Ordinante(string Codice, string Descrizione, string? Iban, string? Bic, string? CodiceCUC);
public sealed record Azienda(string RagioneSociale, string? PartitaIVA, string? CodiceFiscale);

/// <summary>Flussi di bonifici SEPA (pain.001.001.03) e CBI (CBIPaymentRequest.00.04.00), come nell'anteprima di BERP.</summary>
public static class Bonifici
{
    public static string NormalizzaIban(string? s) => Regex.Replace(s ?? "", @"\s", "").ToUpperInvariant();

    public static bool IbanValido(string? s)
    {
        var i = NormalizzaIban(s);
        if (!Regex.IsMatch(i, "^[A-Z]{2}[0-9]{2}[A-Z0-9]{10,30}$") || (i.StartsWith("IT") && i.Length != 27)) return false;
        var num = new StringBuilder();
        foreach (var c in i[4..] + i[..4]) num.Append(char.IsDigit(c) ? c.ToString() : (c - 55).ToString(CultureInfo.InvariantCulture));
        return BigInteger.Parse(num.ToString()) % 97 == 1;
    }

    /// <summary>Testo ammesso nei flussi SEPA: senza accenti e caratteri speciali, tagliato alla lunghezza massima.</summary>
    public static string Testo(string? s, int max)
    {
        var t = (s ?? "").Normalize(NormalizationForm.FormD);
        t = new string(t.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        t = Regex.Replace(t, @"[^A-Za-z0-9/\-?:().,'+ ]", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        return t.Length > max ? t[..max] : t;
    }

    static string Xml(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&apos;");
    static string Euro(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture);

    public static List<string> Controlla(IReadOnlyList<Bonifico> bonifici, Ordinante banca, string formato)
    {
        var err = new List<string>();
        if (bonifici.Count == 0) err.Add("Nessun bonifico da inserire nel flusso.");
        if (!IbanValido(banca.Iban)) err.Add($"Banca {banca.Descrizione}: IBAN aziendale mancante o non valido.");
        else if (formato == "CBI" && !NormalizzaIban(banca.Iban).StartsWith("IT")) err.Add("Il formato CBI richiede un conto ordinante italiano.");
        if (formato == "CBI" && string.IsNullOrWhiteSpace(banca.CodiceCUC)) err.Add("Il formato CBI richiede il codice CUC dell'azienda (lo fornisce la banca con il contratto CBI).");
        foreach (var b in bonifici)
        {
            if (!IbanValido(b.Iban)) err.Add($"{b.Beneficiario}: IBAN mancante o non valido.");
            if (b.Importo <= 0) err.Add($"{b.Beneficiario}: importo non positivo.");
        }
        return err;
    }

    /// <summary>Causale "Saldo fatt. 12 del 01/02/26, …" entro 140 caratteri.</summary>
    public static string Causale(IEnumerable<(string? numero, string? data)> fatture)
    {
        var elenco = fatture.Where(f => !string.IsNullOrEmpty(f.numero))
            .Select(f => f.data is { Length: >= 10 } d ? $"{f.numero} del {d[8..10]}/{d[5..7]}/{d[2..4]}" : f.numero!)
            .Distinct().ToList();
        var tutto = "Saldo fatt. " + string.Join(", ", elenco);
        if (tutto.Length <= 140) return tutto;
        var s = "Saldo fatt. "; var n = 0;
        foreach (var f in elenco)
        {
            var prova = s + (n > 0 ? ", " : "") + f;
            if (prova.Length > 120) break;
            s = prova; n++;
        }
        return $"{s} e altre {elenco.Count - n}";
    }

    public static string Flusso(string formato, IReadOnlyList<Bonifico> bonifici, Ordinante banca, Azienda azienda, string dataEsecuzione, string msgId, string creazione)
    {
        var cbi = formato == "CBI";
        var ns = cbi ? "urn:CBI:xsd:CBIPaymentRequest.00.04.00" : "urn:iso:std:iso:20022:tech:xsd:pain.001.001.03";
        var iban = NormalizzaIban(banca.Iban);
        var cuc = (banca.CodiceCUC ?? "").Trim();
        var totale = Euro(bonifici.Sum(b => Math.Round(b.Importo, 2, MidpointRounding.AwayFromZero)));
        var sb = new List<string>();
        var liv = 0;
        void Apri(string t, string attr = "") { sb.Add($"{new string(' ', liv * 2)}<{t}{attr}>"); liv++; }
        void Chiudi(string t) { liv--; sb.Add($"{new string(' ', liv * 2)}</{t}>"); }
        void Val(string t, string v, string attr = "") => sb.Add($"{new string(' ', liv * 2)}<{t}{attr}>{Xml(v)}</{t}>");
        void IdOrg(string id, string? issr)
        {
            Apri("Id"); Apri("OrgId"); Apri("Othr"); Val("Id", id); if (!string.IsNullOrEmpty(issr)) Val("Issr", issr); Chiudi("Othr"); Chiudi("OrgId"); Chiudi("Id");
        }
        var nome = Testo(azienda.RagioneSociale, 70);
        sb.Add("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        if (cbi) Apri("CBIPaymentRequest", $" xmlns=\"{ns}\""); else { Apri("Document", $" xmlns=\"{ns}\""); Apri("CstmrCdtTrfInitn"); }
        Apri("GrpHdr");
        Val("MsgId", Testo(msgId, 35)); Val("CreDtTm", creazione); Val("NbOfTxs", bonifici.Count.ToString(CultureInfo.InvariantCulture)); Val("CtrlSum", totale);
        Apri("InitgPty"); Val("Nm", nome);
        if (cbi) IdOrg(cuc, "CBI"); else IdOrg(azienda.PartitaIVA is { Length: > 0 } p ? p : azienda.CodiceFiscale ?? "", null);
        Chiudi("InitgPty"); Chiudi("GrpHdr");
        Apri("PmtInf");
        Val("PmtInfId", Testo($"{msgId}-1", 35)); Val("PmtMtd", "TRF");
        if (!cbi) { Val("BtchBookg", "false"); Val("NbOfTxs", bonifici.Count.ToString(CultureInfo.InvariantCulture)); Val("CtrlSum", totale); }
        Apri("PmtTpInf"); if (cbi) Val("InstrPrty", "NORM"); Apri("SvcLvl"); Val("Cd", "SEPA"); Chiudi("SvcLvl"); Chiudi("PmtTpInf");
        Val("ReqdExctnDt", dataEsecuzione);
        Apri("Dbtr"); Val("Nm", nome); if (cbi) IdOrg(cuc, "CBI"); Chiudi("Dbtr");
        Apri("DbtrAcct"); Apri("Id"); Val("IBAN", iban); Chiudi("Id"); Chiudi("DbtrAcct");
        Apri("DbtrAgt"); Apri("FinInstnId");
        if (cbi) { Apri("ClrSysMmbId"); Val("MmbId", iban.Substring(5, 5)); Chiudi("ClrSysMmbId"); }
        else if (!string.IsNullOrEmpty(banca.Bic)) Val("BIC", banca.Bic);
        else { Apri("Othr"); Val("Id", "NOTPROVIDED"); Chiudi("Othr"); }
        Chiudi("FinInstnId"); Chiudi("DbtrAgt");
        Val("ChrgBr", "SLEV");
        for (var i = 0; i < bonifici.Count; i++)
        {
            var b = bonifici[i];
            Apri("CdtTrfTxInf");
            Apri("PmtId"); Val("InstrId", (i + 1).ToString(CultureInfo.InvariantCulture)); Val("EndToEndId", Testo(b.EndToEndId, 35)); Chiudi("PmtId");
            if (cbi) { Apri("PmtTpInf"); Apri("CtgyPurp"); Val("Cd", "SUPP"); Chiudi("CtgyPurp"); Chiudi("PmtTpInf"); }
            Apri("Amt"); Val("InstdAmt", Euro(b.Importo), " Ccy=\"EUR\""); Chiudi("Amt");
            Apri("Cdtr"); Val("Nm", Testo(b.Beneficiario, 70)); Chiudi("Cdtr");
            Apri("CdtrAcct"); Apri("Id"); Val("IBAN", NormalizzaIban(b.Iban)); Chiudi("Id"); Chiudi("CdtrAcct");
            Apri("RmtInf"); Val("Ustrd", Testo(b.Causale, 140)); Chiudi("RmtInf");
            Chiudi("CdtTrfTxInf");
        }
        Chiudi("PmtInf");
        if (!cbi) Chiudi("CstmrCdtTrfInitn");
        Chiudi(cbi ? "CBIPaymentRequest" : "Document");
        return string.Join("\n", sb) + "\n";
    }
}

/// <summary>Password degli utenti: PBKDF2-SHA256, 210.000 iterazioni, sale casuale.</summary>
public static class Password
{
    const int Iterazioni = 210_000;

    public static string Hash(string password)
    {
        var sale = RandomNumberGenerator.GetBytes(16);
        var h = Rfc2898DeriveBytes.Pbkdf2(password, sale, Iterazioni, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterazioni}${Convert.ToBase64String(sale)}${Convert.ToBase64String(h)}";
    }

    public static bool Verifica(string password, string? hash)
    {
        var p = (hash ?? "").Split('$');
        if (p.Length != 4 || p[0] != "pbkdf2-sha256" || !int.TryParse(p[1], out var it)) return false;
        var sale = Convert.FromBase64String(p[2]);
        var atteso = Convert.FromBase64String(p[3]);
        var h = Rfc2898DeriveBytes.Pbkdf2(password, sale, it, HashAlgorithmName.SHA256, atteso.Length);
        return CryptographicOperations.FixedTimeEquals(h, atteso);
    }
}
