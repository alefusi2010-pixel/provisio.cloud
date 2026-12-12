using System.Diagnostics;
using System.Text;
using Whisper.net;

namespace Previsio.Web.Ruffini;

/// <summary>
/// Trascrizione delle lezioni registrate (.m4a, .mp3, .wav…) sul server, senza servizi esterni:
/// ffmpeg converte l'audio in 16 kHz mono e Whisper (whisper.cpp tramite Whisper.net) lo trascrive in italiano.
/// ffmpeg e il modello li scarica deploy/aggiorna.ps1 in C:\Previsio\strumenti (Ruffini:Ffmpeg e Ruffini:ModelloAudio per cambiarli).
/// </summary>
public sealed class RuffiniAudio
{
    readonly IConfiguration cfg;
    public RuffiniAudio(IConfiguration cfg) => this.cfg = cfg;

    /// <summary>Una trascrizione per volta: whisper usa molta CPU e il server serve anche il resto di Previsio.</summary>
    static readonly SemaphoreSlim Coda = new(1, 1);
    static readonly object Blocco = new();
    static WhisperFactory? fabbrica;
    static string? fabbricaPercorso;

    const int Frequenza = 16000;
    /// <summary>Blocchi da 10 minuti: la memoria resta bassa e l'avanzamento si aggiorna spesso.</summary>
    const int SecondiBlocco = 600;

    string Ffmpeg => cfg["Ruffini:Ffmpeg"] is { Length: > 0 } f ? f
        : OperatingSystem.IsWindows() ? @"C:\Previsio\strumenti\ffmpeg\ffmpeg.exe" : "ffmpeg";
    string Modello => cfg["Ruffini:ModelloAudio"] is { Length: > 0 } m ? m
        : OperatingSystem.IsWindows() ? @"C:\Previsio\strumenti\whisper\ggml-small.bin" : "ggml-small.bin";
    int Thread => int.TryParse(cfg["Ruffini:ThreadAudio"], out var t) && t > 0 ? t : Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>Che cosa manca sul server per trascrivere, o null se è tutto pronto.</summary>
    public string? Mancante()
    {
        if (!File.Exists(Modello)) return $"Sul server manca il modello per trascrivere l'audio ({Modello}): ripubblica il sito, lo scarica la pubblicazione.";
        if (Path.IsPathRooted(Ffmpeg) && !File.Exists(Ffmpeg)) return $"Sul server manca ffmpeg ({Ffmpeg}): ripubblica il sito, lo scarica la pubblicazione.";
        return null;
    }

    /// <summary>Tipi di file audio ammessi (alcuni browser mandano un tipo vuoto: decide l'estensione).</summary>
    public static string? TipoAudio(string? tipo, string? nome)
    {
        tipo = (tipo ?? "").ToLowerInvariant();
        if (tipo is "audio/mp4" or "audio/x-m4a" or "audio/m4a" or "audio/aac" or "audio/mpeg" or "audio/mp3" or "audio/wav" or "audio/x-wav"
            or "audio/wave" or "audio/ogg" or "audio/webm" or "audio/flac" or "audio/x-caf" or "audio/3gpp" or "audio/amr") return tipo;
        return Path.GetExtension(nome ?? "").ToLowerInvariant() switch
        {
            ".m4a" or ".mp4" or ".aac" => "audio/mp4",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".ogg" or ".oga" or ".opus" => "audio/ogg",
            ".webm" => "audio/webm",
            ".flac" => "audio/flac",
            ".caf" => "audio/x-caf",
            ".3gp" or ".amr" => "audio/3gpp",
            _ => null,
        };
    }

    public sealed record Risultato(string testo, int secondi);

    /// <summary>
    /// Trascrive un file audio. avanza riceve un messaggio per l'utente («Trascrivo l'audio: 20 di 55 minuti…»).
    /// </summary>
    public async Task<Risultato> TrascriviAsync(byte[] audio, string nome, string? argomento, Func<string, Task> avanza, CancellationToken ct)
    {
        if (Mancante() is { } m) throw new InvalidOperationException(m);
        await avanza($"Audio «{nome}» in coda per la trascrizione…");
        await Coda.WaitAsync(ct);
        var tmp = Path.Combine(Path.GetTempPath(), "ruffini-" + Guid.NewGuid().ToString("N") + Path.GetExtension(nome));
        try
        {
            await File.WriteAllBytesAsync(tmp, audio, ct);
            var secondi = await DurataAsync(tmp, ct);
            var minuti = Math.Max(1, (int)Math.Ceiling(secondi / 60.0));
            var factory = Fabbrica();
            var testo = new StringBuilder();
            var prompt = string.IsNullOrWhiteSpace(argomento) ? "Lezione di scuola superiore in italiano." : $"Lezione di scuola superiore in italiano: {argomento}.";
            for (var inizio = 0; inizio == 0 || inizio < secondi; inizio += SecondiBlocco)
            {
                await avanza($"Trascrivo l'audio «{nome}»: {Math.Min(inizio / 60, minuti)} di {minuti} minuti…");
                var campioni = await CampioniAsync(tmp, inizio, SecondiBlocco, ct);
                if (campioni.Length < Frequenza / 2) break;
                await using var proc = factory.CreateBuilder().WithLanguage("it").WithThreads(Thread).WithPrompt(prompt).Build();
                await foreach (var s in proc.ProcessAsync(campioni, ct))
                {
                    var t = s.Text.Trim();
                    if (t.Length == 0 || t.StartsWith('[') || t.StartsWith('(')) continue; // [Musica], (applausi)…
                    var at = TimeSpan.FromSeconds(inizio) + s.Start;
                    testo.Append('[').Append(at.ToString(at.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss")).Append("] ").AppendLine(t);
                }
                if (secondi <= 0) break;
            }
            if (testo.Length == 0) throw new InvalidOperationException($"Nell'audio «{nome}» non ho trovato parlato da trascrivere.");
            return new(testo.ToString(), (int)Math.Round(secondi));
        }
        finally
        {
            Coda.Release();
            try { File.Delete(tmp); } catch { }
        }
    }

    WhisperFactory Fabbrica()
    {
        lock (Blocco)
        {
            if (fabbrica is null || fabbricaPercorso != Modello)
            {
                fabbrica?.Dispose();
                fabbrica = WhisperFactory.FromPath(Modello);
                fabbricaPercorso = Modello;
            }
            return fabbrica;
        }
    }

    /// <summary>Durata in secondi letta da ffmpeg (0 se non la trova: allora si legge tutto a blocchi finché c'è audio).</summary>
    async Task<double> DurataAsync(string file, CancellationToken ct)
    {
        var (_, err) = await EseguiAsync(["-hide_banner", "-i", file], ct, testo: true);
        var i = err.IndexOf("Duration: ", StringComparison.Ordinal);
        if (i >= 0 && TimeSpan.TryParse(err.AsSpan(i + 10, 11), System.Globalization.CultureInfo.InvariantCulture, out var d)) return d.TotalSeconds;
        return 0;
    }

    /// <summary>Un blocco di audio come campioni float 16 kHz mono.</summary>
    async Task<float[]> CampioniAsync(string file, int inizio, int durata, CancellationToken ct)
    {
        var (dati, err) = await EseguiAsync(["-hide_banner", "-loglevel", "error", "-ss", inizio.ToString(), "-t", durata.ToString(), "-i", file,
            "-vn", "-ac", "1", "-ar", Frequenza.ToString(), "-f", "f32le", "-"], ct, testo: false);
        if (dati.Length == 0 && err.Length > 0 && inizio == 0) throw new InvalidOperationException("Non riesco a leggere il file audio: " + err.Trim()[..Math.Min(300, err.Trim().Length)]);
        var campioni = new float[dati.Length / 4];
        Buffer.BlockCopy(dati, 0, campioni, 0, campioni.Length * 4);
        return campioni;
    }

    async Task<(byte[] stdout, string stderr)> EseguiAsync(string[] argomenti, CancellationToken ct, bool testo)
    {
        var psi = new ProcessStartInfo(Ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in argomenti) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Non riesco ad avviare ffmpeg.");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        using var ms = new MemoryStream();
        var outTask = p.StandardOutput.BaseStream.CopyToAsync(ms, ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(outTask, errTask);
        await p.WaitForExitAsync(ct);
        return (ms.ToArray(), errTask.Result);
    }
}
