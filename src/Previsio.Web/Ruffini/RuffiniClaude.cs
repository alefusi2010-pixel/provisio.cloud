using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;
using static Previsio.Web.Ruffini.RuffiniLogica;

namespace Previsio.Web.Ruffini;

/// <summary>
/// Le tre chiamate a Claude del diario: trascrizione delle scansioni, preparazione delle domande, correzione.
/// La chiave resta sul server: Ruffini:ChiaveApi (o Assistente:ChiaveApi) in C:\Previsio\config\appsettings.Production.json.
/// </summary>
public sealed class RuffiniClaude
{
    readonly IConfiguration cfg;
    public RuffiniClaude(IConfiguration cfg) => this.cfg = cfg;

    string? Chiave => new[] { cfg["Ruffini:ChiaveApi"], cfg["Assistente:ChiaveApi"], Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") }
        .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
    string Modello => cfg["Ruffini:Modello"] is { Length: > 0 } m ? m : "claude-opus-5-5";
    public bool Configurato => Chiave is not null;
    /// <summary>Limiti di ogni singola chiamata a Claude (vedi ChiediAsync).</summary>
    public static readonly TimeSpan DurataMassima = TimeSpan.FromMinutes(12), SilenzioMassimo = TimeSpan.FromMinutes(3);

    AnthropicClient Client() => new() { ApiKey = Chiave ?? throw new InvalidOperationException("Manca la chiave di Claude (Ruffini:ChiaveApi nella configurazione del server).") };

    async Task<string> ChiediAsync(List<ContentBlockParam> contenuto, Effort effort, CancellationToken ct)
    {
        var p = new MessageCreateParams
        {
            Model = Modello,
            MaxTokens = 64000,
            OutputConfig = new OutputConfig { Effort = effort },
            Messages = [new UserMessageParam { Content = contenuto }],
        };
        var sb = new StringBuilder();
        string? stop = null;
        // Due limiti per chiamata, così un flusso bloccato diventa un errore visibile invece di una rotellina infinita:
        // durata massima complessiva e silenzio massimo tra un evento e l'altro.
        using var totale = CancellationTokenSource.CreateLinkedTokenSource(ct);
        totale.CancelAfter(DurataMassima);
        using var silenzio = CancellationTokenSource.CreateLinkedTokenSource(totale.Token);
        silenzio.CancelAfter(SilenzioMassimo);
        try
        {
            await foreach (var ev in Client().Messages.CreateStreaming(p, silenzio.Token))
            {
                silenzio.CancelAfter(SilenzioMassimo);
                if (ev.TryPickContentBlockDelta(out var d) && d.Delta.TryPickText(out var t)) sb.Append(t.Text);
                else if (ev.TryPickDelta(out var md) && md.Delta.StopReason is { } sr) stop = sr.ToString();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(totale.IsCancellationRequested
                ? $"Claude non ha finito entro {DurataMassima.TotalMinutes:0} minuti: riprova."
                : $"Claude ha smesso di rispondere per più di {SilenzioMassimo.TotalMinutes:0} minuti: riprova.");
        }
        if (stop is not null && stop.Contains("refusal", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Claude ha rifiutato la richiesta.");
        if (stop is not null && stop.Contains("max_tokens", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La risposta di Claude è stata troncata.");
        return sb.ToString();
    }

    public sealed record File(string tipoContenuto, byte[] dati);

    /// <summary>Trascrive un gruppo di immagini o un PDF.</summary>
    public Task<string> TrascriviAsync(IReadOnlyList<File> file, string materia, string titolo, string intervallo, CancellationToken ct)
    {
        var c = new List<ContentBlockParam>();
        foreach (var f in file)
        {
            var b64 = Convert.ToBase64String(f.dati);
            if (f.tipoContenuto == "application/pdf") c.Add(new DocumentBlockParam { Source = new Base64PdfSource { Data = b64 } });
            else c.Add(new ImageBlockParam { Source = new Base64ImageSource { Data = b64, MediaType = f.tipoContenuto switch
            {
                "image/png" => MediaType.ImagePng,
                "image/webp" => MediaType.ImageWebP,
                "image/gif" => MediaType.ImageGif,
                _ => MediaType.ImageJpeg,
            } } });
        }
        c.Add(new TextBlockParam { Text = $"""
            Questi file sono pagine scannerizzate ({intervallo}) di un libro di testo o di appunti di {NomeMateria(materia)} per la terza classe del liceo scientifico, argomento "{titolo}".
            Trascrivi fedelmente tutto il contenuto didattico in italiano: testo, definizioni, formule (in notazione leggibile, es. x^2), esempi, esercizi svolti, didascalie e contenuto di tabelle o figure rilevanti.
            Indica l'inizio di ogni pagina con "--- Pagina N ---". Non aggiungere commenti tuoi.
            """ });
        return ChiediAsync(c, Effort.Low, ct);
    }

    /// <summary>
    /// Trasforma la trascrizione automatica di una lezione registrata in appunti di studio ordinati, completi e fedeli.
    /// </summary>
    public Task<string> AppuntiAsync(string trascrizione, string materia, string titolo, string nomeFile, CancellationToken ct) =>
        ChiediAsync([new TextBlockParam { Text = $"""
            Questa è la trascrizione automatica (con gli orari tra parentesi quadre) della lezione registrata "{nomeFile}" di {NomeMateria(materia)}
            per la terza classe del liceo scientifico, argomento "{titolo}". La trascrizione può contenere errori di riconoscimento, ripetizioni,
            frasi spezzate, interruzioni e parti non legate alla lezione (appello, chiacchiere, rumori).

            Scrivi gli APPUNTI DI STUDIO della lezione in italiano, da usare per ripassare e per preparare domande di verifica:
            - fedeli a quello che ha spiegato il docente: non aggiungere argomenti che nella lezione non ci sono;
            - completi: definizioni, concetti, date, nomi, opere, formule (in notazione leggibile, es. x^2), esempi, esercizi svolti e collegamenti fatti in classe;
            - ordinati per argomento con titoletti brevi ("## ...") ed elenchi puntati dove servono; correggi le parole riconosciute male quando il contesto lo rende chiaro;
            - alla fine di ogni sezione indica tra parentesi il minuto della registrazione da cui proviene (es. "(min 12)");
            - se il docente ha detto che qualcosa sarà nella verifica o all'interrogazione, o ha assegnato compiti, mettilo in una sezione finale "## Indicazioni del docente".
            Non aggiungere commenti tuoi prima o dopo gli appunti.

            TRASCRIZIONE:
            {trascrizione}
            """ }], Effort.Medium, ct);

    /// <summary>Prepara n domande complesse dal testo trascritto, evitando quelle già fatte.</summary>
    public async Task<List<Domanda>> DomandeAsync(string testo, string materia, int n, IReadOnlyList<string> daEvitare, CancellationToken ct)
    {
        var evita = daEvitare.Count > 0 ? "Non ripetere né riformulare queste domande già preparate: " + JsonSerializer.Serialize(daEvitare) + "\n" : "";
        var r = await ChiediAsync([new TextBlockParam { Text = $"""
            Sei un docente esperto di {NomeMateria(materia)} al liceo scientifico italiano (classe terza). Il materiale può contenere sia testo di libri o appunti scannerizzati sia appunti di lezioni registrate. Sulla base ESCLUSIVAMENTE del materiale qui sotto, scrivi {n} domande COMPLESSE da interrogazione o verifica: non domande di semplice memoria, ma domande che richiedono di spiegare, collegare concetti, confrontare, motivare, applicare a un caso o risolvere un esercizio (per le materie scientifiche includi problemi con calcoli). Varia le parti del materiale coperte.
            {evita}Per ogni domanda dai la risposta corretta completa ma concisa (massimo 120 parole), da 2 a 4 punti chiave che una buona risposta deve contenere e il riferimento (numero di pagina, oppure nome della lezione registrata e minuto) se presente.
            Rispondi SOLO con un array JSON di oggetti {"{"}"q":"domanda","a":"risposta corretta","k":["punto chiave"],"p":"pagina"{"}"}.

            MATERIALE:
            {testo}
            """ }], Effort.High, ct);
        return Pulisci(EstraiArray<Domanda>(r));
    }

    public sealed record DaCorreggere(int n, string domanda, string risposta_attesa, string[] punti_chiave, string risposta_studente);

    /// <summary>Corregge le risposte: voto 0-10 e commento per ognuna.</summary>
    public async Task<List<Valutazione>> CorreggiAsync(string materia, string titolo, IReadOnlyList<DaCorreggere> domande, CancellationToken ct)
    {
        var r = await ChiediAsync([new TextBlockParam { Text = $"""
            Sei un docente di liceo scientifico italiano (classe terza) e correggi un test di {NomeMateria(materia)} sull'argomento "{titolo}".
            Per ogni domanda confronta la risposta dello studente con la risposta attesa e i punti chiave. Assegna un voto intero da 0 a 10 (10 = completa, corretta e ben argomentata; 6 = sufficiente, coglie l'essenziale; 0 = assente o sbagliata). Sii rigoroso ma equo: premia il ragionamento corretto anche se espresso con parole diverse; per esercizi di matematica o fisica valuta procedimento e risultato. Una risposta vuota vale 0.
            Scrivi un commento breve (massimo 2 frasi, in italiano, rivolto allo studente con il "tu") che dica cosa manca o cosa è sbagliato.
            Rispondi SOLO con un array JSON, nello stesso ordine, di oggetti {"{"}"n":numero,"voto":intero,"commento":"..."{"}"}.

            DOMANDE E RISPOSTE:
            {JsonSerializer.Serialize(domande)}
            """ }], Effort.Medium, ct);
        return EstraiArray<Valutazione>(r).ToList();
    }
}
