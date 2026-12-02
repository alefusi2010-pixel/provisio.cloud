using System.Globalization;

namespace Previsio.Core.Ifm;

/// <summary>Differenze di un contratto tra il database e l'Excel caricato.</summary>
public sealed record DifferenzaContratto
{
    public string Id { get; init; } = "";
    public string? Banca { get; init; }
    /// <summary>nuovo · modificato · invariato</summary>
    public string Stato { get; init; } = "";
    public List<CampoCambiato> Campi { get; init; } = [];
    public int RatePrima { get; init; }
    public int RateDopo { get; init; }
    /// <summary>Rate aggiunte, tolte o con importi diversi (rata, interessi, capitale).</summary>
    public int RateCambiate { get; init; }
    /// <summary>Rate del file con interessi e quota capitale (piano della banca).</summary>
    public int RateConPiano { get; init; }
    public bool RateNelFile { get; init; }
}

public sealed record CampoCambiato(string Colonna, string? Prima, string? Dopo);

public sealed record EsitoExcelFinanziamenti
{
    public List<string> Errori { get; init; } = [];
    public List<DifferenzaContratto> Contratti { get; init; } = [];
    /// <summary>Contratti nel database ma non nel file: restano come sono.</summary>
    public List<string> NonNelFile { get; init; } = [];
    public List<object?[]> Finanziamenti { get; init; } = [];
    public List<object?[]> Rate { get; init; } = [];
    public bool CiSonoModifiche => Contratti.Any(c => c.Stato != "invariato");
}

/// <summary>
/// Excel dei finanziamenti del cruscotto IFM: modello da scaricare (fogli «Finanziamenti» e «Rate», con interessi e
/// quota capitale per rata) e caricamento che aggiorna o aggiunge i contratti presenti nel file, lasciando gli altri.
/// Le rate di un contratto si sostituiscono solo se il file ne contiene almeno una per quel contratto.
/// </summary>
public static class FinanziamentiExcel
{
    public const string FoglioFinanziamenti = "Finanziamenti", FoglioRate = "Rate";
    /// <summary>Scarto ammesso tra rata e interessi + quota capitale (arrotondamenti dei piani delle banche).</summary>
    public const decimal Tolleranza = 0.05m;

    /// <summary>Colonne che il file può non avere (modelli più vecchi): per i contratti già presenti resta il valore attuale.</summary>
    public static readonly IReadOnlySet<string> Facoltative = new HashSet<string> { "periodicita_rata_in_mesi", "quota_interessi", "quota_capitale" };
    /// <summary>Colonne di testo che nel file sono spesso date Excel (es. fine_mutuo calcolata con una formula): si leggono come AAAA-MM-GG.</summary>
    public static readonly IReadOnlySet<string> TestoComeData = new HashSet<string> { "fine_mutuo" };

    public static TabellaIfm TabellaFinanziamenti => SchemaDatiIfm.Trova("finanziamenti")!;
    public static TabellaIfm TabellaRate => SchemaDatiIfm.Trova("rate_finanziamenti")!;

    private static int Pos(TabellaIfm t, string colonna) => t.Colonne.ToList().FindIndex(c => c.Nome == colonna);

    /// <summary>Modello da compilare, già riempito con i dati attuali.</summary>
    public static byte[] Modello(IReadOnlyList<object?[]> finanziamenti, IReadOnlyList<object?[]> rate)
    {
        HashSet<int> Date(TabellaIfm t) => t.Colonne.Select((c, i) => (c, i)).Where(x => x.c.Tipo is TipoColonnaIfm.Data or TipoColonnaIfm.Mese || TestoComeData.Contains(x.c.Nome)).Select(x => x.i).ToHashSet();
        var posFine = Pos(TabellaFinanziamenti, "fine_mutuo");
        finanziamenti = finanziamenti.Select(r =>
        {
            var c = (object?[])r.Clone();
            if (c[posFine] is string sf && ConvertiDatiIfm.ProvaData(sf, false, out var df)) c[posFine] = df;
            return c;
        }).ToList();
        var istruzioni = new List<object?[]>
        {
            new object?[] { "Come si usa", "Si compilano i fogli Finanziamenti e Rate e si ricarica il file dalla pagina Finanziamenti del cruscotto. Prima di salvare il cruscotto mostra le differenze." },
            new object?[] { "Contratti", "Una riga per contratto. La colonna id (es. Fin.4) identifica il contratto: i contratti del file si aggiornano o si aggiungono, quelli assenti restano come sono." },
            new object?[] { "Rate", "Una riga per rata: mese (va bene qualsiasi giorno del mese della rata), id_finanziamento, rata, quota_interessi, quota_capitale. Interessi + capitale devono dare la rata (scarto massimo 5 centesimi). Se la rata è vuota si calcola come somma." },
            new object?[] { "Piano della banca", "Interessi e capitale vuoti = il cruscotto li stima dal debito residuo e dal tasso. Inseriti = valgono quelli." },
            new object?[] { "Rate di un contratto", "Se il file contiene almeno una rata di un contratto, le sue rate vengono sostituite tutte con quelle del file. Se non ne contiene, le rate restano come sono." },
            new object?[] { "Date e numeri", "Date come data Excel o AAAA-MM-GG o GG/MM/AAAA. Numeri con la virgola o con il punto decimale; tassi come decimali (5% = 0,05)." },
            new object?[] { "Colonne", "I nomi delle colonne possono avere maiuscole, accenti e spazi (es. «Periodicità rata in mesi»). Le formule vanno bene: si legge il valore calcolato." },
        };
        return Xlsx.Scrivi([
            new FoglioXlsx(FoglioFinanziamenti, TabellaFinanziamenti.Colonne.Select(c => c.Nome).ToList(), finanziamenti, Date(TabellaFinanziamenti)),
            new FoglioXlsx(FoglioRate, TabellaRate.Colonne.Select(c => c.Nome).ToList(), rate, Date(TabellaRate)),
            new FoglioXlsx("Istruzioni", ["Argomento", "Cosa fare"], istruzioni, null, 60),
        ]);
    }

    /// <summary>Legge l'Excel caricato e lo confronta con i dati attuali. Se non ci sono errori, Finanziamenti e Rate sono le tabelle aggiornate da salvare.</summary>
    public static EsitoExcelFinanziamenti Elabora(Stream excel, IReadOnlyList<object?[]> finDb, IReadOnlyList<object?[]> rateDb)
    {
        Dictionary<string, List<CellaXlsx?[]>> fogli;
        try { fogli = Xlsx.Leggi(excel); }
        catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException or IOException)
        {
            return new EsitoExcelFinanziamenti { Errori = [$"Il file non è un Excel .xlsx leggibile: {ex.Message}"] };
        }
        var errori = new List<string>();
        var assenti = new HashSet<string>();
        List<Dictionary<string, string>> Tab(string nome, TabellaIfm t)
        {
            if (!fogli.TryGetValue(nome, out var righe)) { errori.Add($"Manca il foglio «{nome}»: usa il modello scaricato dal cruscotto."); return []; }
            var date = t.Colonne.Where(c => c.Tipo is TipoColonnaIfm.Data or TipoColonnaIfm.Mese || TestoComeData.Contains(c.Nome)).Select(c => c.Nome).ToHashSet();
            var tab = Xlsx.ComeTabella(righe, date);
            if (tab.Count > 0)
            {
                assenti.UnionWith(t.Colonne.Select(c => c.Nome).Where(c => Facoltative.Contains(c) && !tab[0].ContainsKey(c)));
                var mancanti = t.Colonne.Select(c => c.Nome).Where(c => !Facoltative.Contains(c) && !tab[0].ContainsKey(c)).ToList();
                if (mancanti.Count > 0) errori.Add($"Nel foglio «{nome}» mancano le colonne: {string.Join(", ", mancanti)}.");
            }
            return tab;
        }
        var finTab = Tab(FoglioFinanziamenti, TabellaFinanziamenti);
        var rateTab = Tab(FoglioRate, TabellaRate);
        if (errori.Count > 0) return new EsitoExcelFinanziamenti { Errori = errori };

        var (finFile, e1) = ConvertiDatiIfm.Converti(TabellaFinanziamenti, finTab);
        var (rateFile, e2) = ConvertiDatiIfm.Converti(TabellaRate, rateTab);
        errori.AddRange(e1.Select(x => x.Replace("finanziamenti,", $"Foglio {FoglioFinanziamenti},")));
        errori.AddRange(e2.Select(x => x.Replace("rate_finanziamenti,", $"Foglio {FoglioRate},")));
        if (finFile.Count == 0 && rateFile.Count == 0) errori.Add("Il file non contiene né contratti né rate.");
        if (errori.Count > 0) return new EsitoExcelFinanziamenti { Errori = errori };
        return Unisci(finDb, rateDb, finFile, rateFile, assenti);
    }

    /// <summary>Unione per contratto: i contratti del file sostituiscono quelli con lo stesso id o si aggiungono in fondo.</summary>
    public static EsitoExcelFinanziamenti Unisci(IReadOnlyList<object?[]> finDb, IReadOnlyList<object?[]> rateDb, IReadOnlyList<object?[]> finFile, IReadOnlyList<object?[]> rateFile, IReadOnlySet<string>? colonneAssenti = null)
    {
        var tf = TabellaFinanziamenti; var tr = TabellaRate;
        int fId = Pos(tf, "id"), fBanca = Pos(tf, "banca");
        int rMese = Pos(tr, "mese"), rId = Pos(tr, "id_finanziamento"), rRata = Pos(tr, "rata"), rInt = Pos(tr, "quota_interessi"), rCap = Pos(tr, "quota_capitale");
        var cmp = StringComparer.OrdinalIgnoreCase;
        string Id(object?[] r, int k) => Convert.ToString(r[k], CultureInfo.InvariantCulture)?.Trim() ?? "";
        var errori = new List<string>();

        // rate del file: contratto esistente, una sola rata per mese, interessi + capitale = rata
        var idsFile = finFile.Select(r => Id(r, fId)).ToHashSet(cmp);
        var idsDb = finDb.Select(r => Id(r, fId)).ToHashSet(cmp);
        var rateOk = new List<object?[]>();
        var visti = new HashSet<string>(cmp);
        for (var i = 0; i < rateFile.Count; i++)
        {
            var r = (object?[])rateFile[i].Clone();
            var riga = $"Foglio {FoglioRate}, riga {i + 2}";
            var id = Id(r, rId);
            if (id == "") { errori.Add($"{riga}: manca id_finanziamento"); continue; }
            if (!idsFile.Contains(id) && !idsDb.Contains(id)) { errori.Add($"{riga}: il finanziamento «{id}» non esiste né nel foglio {FoglioFinanziamenti} né nel cruscotto"); continue; }
            if (r[rMese] is not DateTime mese) { errori.Add($"{riga}: manca il mese"); continue; }
            if (!visti.Add($"{id}|{mese:yyyy-MM}")) { errori.Add($"{riga}: la rata di {mese:MM/yyyy} di «{id}» è ripetuta"); continue; }
            var interessi = r[rInt] as decimal?; var capitale = r[rCap] as decimal?; var rata = r[rRata] as decimal?;
            if ((interessi is null) != (capitale is null)) { errori.Add($"{riga}: indica sia quota_interessi sia quota_capitale, oppure nessuna delle due"); continue; }
            if (interessi is not null && capitale is not null)
            {
                if (rata is null) r[rRata] = interessi + capitale;
                else if (Math.Abs(interessi.Value + capitale.Value - rata.Value) > Tolleranza)
                { errori.Add($"{riga}: interessi {interessi:0.00} + capitale {capitale:0.00} non danno la rata {rata:0.00}"); continue; }
            }
            else if (rata is null) { errori.Add($"{riga}: manca la rata"); continue; }
            r[rId] = idsFile.Contains(id) ? finFile.Select(x => Id(x, fId)).First(x => cmp.Equals(x, id)) : idsDb.First(x => cmp.Equals(x, id));
            rateOk.Add(r);
        }
        if (errori.Count > 0) return new EsitoExcelFinanziamenti { Errori = errori };

        // contratti: stessi id sostituiti al loro posto, nuovi in fondo
        var nuoviFin = finDb.Select(r => (object?[])r.Clone()).ToList();
        var differenze = new List<DifferenzaContratto>();
        var idsConRate = rateOk.Select(r => Id(r, rId)).ToHashSet(cmp);
        var assentiFin = tf.Colonne.Select((c, k) => (c, k)).Where(x => colonneAssenti?.Contains(x.c.Nome) == true).Select(x => x.k).ToList();
        foreach (var daFile in finFile)
        {
            var id = Id(daFile, fId);
            var pos = nuoviFin.FindIndex(r => cmp.Equals(Id(r, fId), id));
            var prima = pos >= 0 ? nuoviFin[pos] : null;
            var f = (object?[])daFile.Clone();
            if (prima is not null) foreach (var k in assentiFin) f[k] = prima[k];
            List<CampoCambiato> campi = prima is null ? [] : tf.Colonne.Select((c, k) => (c, k)).Where(x => !Uguali(prima[x.k], f[x.k]))
                .Select(x => new CampoCambiato(x.c.Nome, Mostra(prima[x.k]), Mostra(f[x.k]))).ToList();
            if (pos >= 0) nuoviFin[pos] = (object?[])f.Clone(); else nuoviFin.Add((object?[])f.Clone());

            var vecchie = rateDb.Where(r => cmp.Equals(Id(r, rId), id)).ToList();
            var nuove = rateOk.Where(r => cmp.Equals(Id(r, rId), id)).ToList();
            var cambiate = 0;
            if (idsConRate.Contains(id))
            {
                var perMese = vecchie.Where(r => r[rMese] is DateTime).GroupBy(r => ((DateTime)r[rMese]!).ToString("yyyy-MM")).ToDictionary(g => g.Key, g => g.First());
                foreach (var n in nuove)
                {
                    var k = ((DateTime)n[rMese]!).ToString("yyyy-MM");
                    if (!perMese.Remove(k, out var v) || !Uguali(v[rRata], n[rRata]) || !Uguali(v[rInt], n[rInt]) || !Uguali(v[rCap], n[rCap])) cambiate++;
                }
                cambiate += perMese.Count;
            }
            differenze.Add(new DifferenzaContratto
            {
                Id = id,
                Banca = Mostra(f[fBanca]),
                Stato = prima is null ? "nuovo" : campi.Count > 0 || cambiate > 0 ? "modificato" : "invariato",
                Campi = campi,
                RatePrima = vecchie.Count,
                RateDopo = idsConRate.Contains(id) ? nuove.Count : vecchie.Count,
                RateCambiate = cambiate,
                RateConPiano = nuove.Count(r => r[rInt] is not null),
                RateNelFile = idsConRate.Contains(id),
            });
        }
        // contratti presenti solo nel database ma con rate nel file
        foreach (var id in idsConRate.Where(x => !idsFile.Contains(x)))
        {
            var vecchie = rateDb.Where(r => cmp.Equals(Id(r, rId), id)).ToList();
            var nuove = rateOk.Where(r => cmp.Equals(Id(r, rId), id)).ToList();
            var perMese = vecchie.Where(r => r[rMese] is DateTime).GroupBy(r => ((DateTime)r[rMese]!).ToString("yyyy-MM")).ToDictionary(g => g.Key, g => g.First());
            var cambiate = nuove.Count(n => !perMese.Remove(((DateTime)n[rMese]!).ToString("yyyy-MM"), out var v) || !Uguali(v[rRata], n[rRata]) || !Uguali(v[rInt], n[rInt]) || !Uguali(v[rCap], n[rCap])) + perMese.Count;
            var fin = finDb.FirstOrDefault(r => cmp.Equals(Id(r, fId), id));
            differenze.Add(new DifferenzaContratto
            {
                Id = Id(fin!, fId), Banca = Mostra(fin![fBanca]), Stato = cambiate > 0 ? "modificato" : "invariato",
                RatePrima = vecchie.Count, RateDopo = nuove.Count, RateCambiate = cambiate, RateConPiano = nuove.Count(r => r[rInt] is not null), RateNelFile = true,
            });
        }

        // rate: quelle dei contratti senza rate nel file restano, le altre arrivano dal file; ordine per mese e contratto
        var ordine = nuoviFin.Select((r, i) => (Id(r, fId), i)).GroupBy(x => x.Item1, cmp).ToDictionary(g => g.Key, g => g.First().i, cmp);
        var nuoveRate = rateDb.Where(r => !idsConRate.Contains(Id(r, rId))).Select(r => (object?[])r.Clone()).Concat(rateOk)
            .OrderBy(r => r[rMese] as DateTime? ?? DateTime.MaxValue).ThenBy(r => ordine.TryGetValue(Id(r, rId), out var o) ? o : int.MaxValue).ToList();

        return new EsitoExcelFinanziamenti
        {
            Contratti = differenze,
            NonNelFile = finDb.Select(r => Id(r, fId)).Where(x => !idsFile.Contains(x) && !idsConRate.Contains(x)).ToList(),
            Finanziamenti = nuoviFin,
            Rate = nuoveRate,
        };
    }

    private static bool Uguali(object? a, object? b) => (a, b) switch
    {
        (null, null) => true,
        (decimal x, decimal y) => x == y,
        (DateTime x, DateTime y) => x.Date == y.Date,
        (string x, string y) => string.Equals(x.Trim(), y.Trim(), StringComparison.Ordinal),
        _ => Equals(a, b),
    };

    private static string? Mostra(object? v) => v switch
    {
        null => null,
        DateTime d => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
        decimal d => d.ToString("0.############", CultureInfo.InvariantCulture),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture),
    };
}
