using Previsio.Core.Data;
using Previsio.Core.Ifm;

namespace Previsio.Importer;

/// <summary>
/// Comando «ifm-dati»: carica nelle tabelle dello schema ifm i dati di base del cruscotto IFM, cioè i file
/// &lt;tabella&gt;.csv estratti dal file Excel (stesso formato dei vecchi IFM/data/*.csv, vedi IFM/SCHEMA.md).
/// I CSV restano fuori dal repository e dal sito: sul server in C:\Previsio\config\ifm-dati.
///   ifm-dati --cartella C:\Previsio\config\ifm-dati                 carica tutti i file presenti
///   ifm-dati --cartella … --tabelle fidi,finanziamenti                solo queste tabelle
///   ifm-dati --cartella … --solo-vuote                                solo le tabelle ancora vuote (usato da installa.ps1)
/// Se anche un solo valore non va bene non cambia nulla: tutte le tabelle si sostituiscono in una sola transazione.
/// </summary>
public static class IfmDati
{
    public static async Task<int> EseguiAsync(Db db, string? cartella, string? tabelle, bool soloVuote)
    {
        if (string.IsNullOrWhiteSpace(cartella)) throw new ArgumentException("Indica la cartella dei CSV: ifm-dati --cartella <percorso>");
        if (!Directory.Exists(cartella)) throw new DirectoryNotFoundException($"Cartella non trovata: {cartella}");

        var (dati, errori, mancanti) = ConvertiDatiIfm.LeggiCartella(cartella, tabelle?.Split(',', StringSplitOptions.RemoveEmptyEntries));
        if (errori.Count > 0)
            throw new InvalidDataException($"{errori.Count} valori non validi, nessuna tabella modificata. " + string.Join(" · ", errori.Take(20)));
        if (mancanti.Count > 0) Console.WriteLine($"File non presenti (tabelle lasciate come sono): {string.Join(", ", mancanti)}");

        var store = new SqlDatiIfm(db);
        if (soloVuote)
        {
            var conteggi = await store.ConteggiAsync();
            var piene = dati.Where(d => conteggi.TryGetValue(d.Tabella.Nome, out var n) && n > 0).Select(d => d.Tabella.Nome).ToList();
            if (piene.Count > 0) Console.WriteLine($"Già caricate, non toccate: {string.Join(", ", piene)}");
            dati = dati.Where(d => !piene.Contains(d.Tabella.Nome)).ToList();
        }
        if (dati.Count == 0) { Console.WriteLine("Nessuna tabella da caricare."); return 0; }

        await store.SostituisciAsync(dati, Path.GetFullPath(cartella), Environment.UserName);
        foreach (var (t, righe) in dati) Console.WriteLine($"  {t.TabellaSql}: {righe.Count} righe");
        return dati.Sum(d => d.Righe.Count);
    }
}
