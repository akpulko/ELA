using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Speech.Synthesis;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using NAudio.Wave;
using Vosk;

namespace Ela.Desktop;

internal sealed class ElaSpeechService : IDisposable
{
    public static string ModelPath => ElaPaths.VoskModelPath;
    public const string KokoroVoiceName = "Victoria (Kokoro, lokal)";
    private static string KokoroModelDirectory => ElaPaths.KokoroModelDirectory;
    private static string KokoroPythonPath => ElaPaths.KokoroPythonPath;
    private static string KokoroPhonemeDataDirectory => ElaPaths.KokoroPhonemeDataDirectory;
    private readonly object _sync = new();
    private Model? _model;
    private VoskRecognizer? _recognizer;
    private WaveInEvent? _microphone;
    private readonly SpeechSynthesizer? _synthesizer;
    private bool _stopping;
    private readonly StringBuilder _recognizedSegments = new();
    private string _lastPartial = string.Empty;
    private string _currentVoiceName = ElaSpeechSettings.DefaultVoiceName;
    private bool _useKokoroVoice;
    private CancellationTokenSource? _kokoroSpeechCancellation;
    private WaveOutEvent? _kokoroOutput;
    private AudioFileReader? _kokoroReader;

    public string CurrentVoiceName => _currentVoiceName;
    public string[] GermanVoiceNames => GetGermanFemaleVoices()
        .Where(voice => !HasNaturalVoiceWithSameName(voice))
        .Select(GetDisplayName)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(name => name.Equals(ElaSpeechSettings.DefaultVoiceName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .ThenBy(name => name, StringComparer.CurrentCultureIgnoreCase)
        .Append(KokoroVoiceName)
        .ToArray();

    public event Action<string>? TranscriptCompleted;
    public event Action<string>? StatusChanged;
    public event Action<string>? Error;

    public ElaSpeechService(string? preferredVoiceName = null)
    {
        Vosk.Vosk.SetLogLevel(-1);
        if (string.Equals(preferredVoiceName?.Trim(), KokoroVoiceName, StringComparison.OrdinalIgnoreCase) && KokoroVoiceAvailable())
        {
            _useKokoroVoice = true;
            _currentVoiceName = KokoroVoiceName;
        }
        try
        {
            _synthesizer = new SpeechSynthesizer();
        }
        catch (PlatformNotSupportedException ex)
        {
            ElaActivityLog.Append("SPRACHAUSGABE", $"Windows-Sprachausgabe ist in dieser Laufzeit nicht verfügbar: {ex.Message}");
            if (_useKokoroVoice) return;
            _currentVoiceName = preferredVoiceName ?? ElaSpeechSettings.DefaultVoiceName;
            return;
        }
        var germanVoices = _synthesizer.GetInstalledVoices()
            .Where(voice => voice.Enabled && voice.VoiceInfo.Culture.Name.Equals("de-DE", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var germanFemaleVoices = germanVoices.Where(voice => voice.VoiceInfo.Gender == VoiceGender.Female).ToArray();
        var germanVoice = FindGermanFemaleVoice(preferredVoiceName, germanFemaleVoices)
            ?? FindGermanFemaleVoice(ElaSpeechSettings.DefaultVoiceName, germanFemaleVoices)
            ?? FindGermanFemaleVoice("Microsoft Katja", germanFemaleVoices)
            ?? germanFemaleVoices.OrderBy(voice => IsNaturalVoice(voice) ? 0 : 1).FirstOrDefault()
            ?? germanVoices.FirstOrDefault();
        if (_useKokoroVoice)
        {
            germanVoice ??= FindGermanFemaleVoice(ElaSpeechSettings.DefaultVoiceName, germanFemaleVoices)
                ?? FindGermanFemaleVoice("Microsoft Katja", germanFemaleVoices)
                ?? germanFemaleVoices.FirstOrDefault();
        }
        if (germanVoice is not null)
        {
            _synthesizer.SelectVoice(germanVoice.VoiceInfo.Name);
            if (!_useKokoroVoice) _currentVoiceName = GetDisplayName(germanVoice);
        }
        else
        {
            _synthesizer.SelectVoiceByHints(VoiceGender.Female, VoiceAge.Adult, 0, CultureInfo.GetCultureInfo("de-DE"));
            _currentVoiceName = _synthesizer.Voice.Name;
        }
        _synthesizer.Rate = 0;
        _synthesizer.Volume = 100;
    }

    public void SelectVoice(string voiceName)
    {
        var voices = GetGermanFemaleVoices();
        var requestedName = voiceName?.Trim() ?? string.Empty;
        if (requestedName.Equals(KokoroVoiceName, StringComparison.OrdinalIgnoreCase))
        {
            if (!KokoroVoiceAvailable())
                throw new InvalidOperationException("Die lokale Kokoro-Stimme oder ihre Laufzeitdateien fehlen auf Laufwerk E:.");
            lock (_sync)
            {
                CancelKokoroSpeechLocked();
                _synthesizer?.SpeakAsyncCancelAll();
                _useKokoroVoice = true;
                _currentVoiceName = KokoroVoiceName;
            }
            return;
        }
        var voice = FindGermanFemaleVoice(requestedName, voices);
        if (voice is null) throw new InvalidOperationException("Diese deutsche Stimme ist auf Windows nicht verfügbar.");
        lock (_sync)
        {
            CancelKokoroSpeechLocked();
            if (_synthesizer is null)
                throw new InvalidOperationException("Die Windows-Sprachausgabe ist auf diesem System nicht verfügbar.");
            _synthesizer.SpeakAsyncCancelAll();
            _synthesizer.SelectVoice(voice.VoiceInfo.Name);
            _useKokoroVoice = false;
            _currentVoiceName = GetDisplayName(voice);
        }
    }

    private static bool KokoroVoiceAvailable() =>
        File.Exists(KokoroPythonPath) &&
        File.Exists(Path.Combine(KokoroModelDirectory, "model.int8.onnx")) &&
        File.Exists(Path.Combine(KokoroModelDirectory, "voices.bin")) &&
        File.Exists(Path.Combine(KokoroModelDirectory, "tokens.txt")) &&
        Directory.Exists(KokoroPhonemeDataDirectory) &&
        File.Exists(Path.Combine(AppContext.BaseDirectory, "KokoroTtsWorker.py"));

    private InstalledVoice[] GetGermanFemaleVoices() => _synthesizer?.GetInstalledVoices()
        .Where(voice => voice.Enabled && voice.VoiceInfo.Gender == VoiceGender.Female &&
            voice.VoiceInfo.Culture.Name.Equals("de-DE", StringComparison.OrdinalIgnoreCase))
        .OrderBy(voice => IsNaturalVoice(voice) ? 0 : 1)
        .ThenBy(voice => voice.VoiceInfo.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray() ?? Array.Empty<InstalledVoice>();

    private static InstalledVoice? FindGermanFemaleVoice(string? requestedName, IEnumerable<InstalledVoice> voices)
    {
        if (string.IsNullOrWhiteSpace(requestedName)) return null;
        var available = voices.ToArray();
        return available.FirstOrDefault(voice => IsNaturalVoice(voice) &&
                voice.VoiceInfo.Name.Equals(requestedName, StringComparison.OrdinalIgnoreCase))
            ?? available.FirstOrDefault(voice => GetDisplayName(voice).Equals(requestedName, StringComparison.OrdinalIgnoreCase))
            ?? available.Where(voice => voice.VoiceInfo.Name.Equals(requestedName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(voice => IsNaturalVoice(voice) ? 0 : 1)
                .FirstOrDefault();
    }

    private bool HasNaturalVoiceWithSameName(InstalledVoice voice) =>
        !IsNaturalVoice(voice) && GetGermanFemaleVoices().Any(candidate => IsNaturalVoice(candidate) &&
            candidate.VoiceInfo.Name.Equals(voice.VoiceInfo.Name, StringComparison.OrdinalIgnoreCase));

    private static bool IsNaturalVoice(InstalledVoice voice) =>
        voice.VoiceInfo.Description.Contains("(Natural)", StringComparison.OrdinalIgnoreCase);

    private static string GetDisplayName(InstalledVoice voice)
    {
        var description = voice.VoiceInfo.Description;
        if (IsNaturalVoice(voice))
        {
            var suffix = description.IndexOf(" - ", StringComparison.Ordinal);
            return suffix > 0 ? description[..suffix].Trim() : description.Trim();
        }
        return voice.VoiceInfo.Name;
    }

    public async Task StartListeningAsync()
    {
        StatusChanged?.Invoke("DEUTSCHES SPRACHMODELL WIRD GELADEN …");
        await Task.Run(() =>
        {
            if (!Directory.Exists(ModelPath))
                throw new DirectoryNotFoundException($"Das lokale Deutsch-Sprachmodell fehlt: {ModelPath}");

            lock (_sync)
            {
                _model ??= new Model(ModelPath);
                if (_microphone is not null) return;

                _recognizer = new VoskRecognizer(_model, 16000f);
                _recognizedSegments.Clear();
                _lastPartial = string.Empty;
                _microphone = new WaveInEvent
                {
                    WaveFormat = new WaveFormat(16000, 16, 1),
                    BufferMilliseconds = 100
                };
                _microphone.DataAvailable += OnAudioData;
                _microphone.RecordingStopped += OnRecordingStopped;
                _microphone.StartRecording();
            }
        });
        StatusChanged?.Invoke("MIKROFON AKTIV · SPRICH JETZT");
    }

    public void StopListening()
    {
        lock (_sync)
        {
            if (_microphone is null) return;
            _stopping = true;
            _microphone.StopRecording();
        }
    }

    public void Speak(string text)
    {
        text = PrepareSpeechText(text);
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!_useKokoroVoice && _synthesizer is null)
        {
            Error?.Invoke("Die Windows-Sprachausgabe ist derzeit nicht verfügbar.");
            return;
        }
        if (_useKokoroVoice)
        {
            text = Regex.Replace(text, @"\bE\.\s*L\.\s*A\b", "Ela", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            CancellationTokenSource cancellation;
            lock (_sync)
            {
                CancelKokoroSpeechLocked();
                _synthesizer?.SpeakAsyncCancelAll();
                cancellation = new CancellationTokenSource();
                _kokoroSpeechCancellation = cancellation;
            }
            _ = SpeakWithKokoroAsync(text, cancellation);
            return;
        }
        lock (_sync)
        {
            _synthesizer!.SpeakAsyncCancelAll();
            try
            {
                _synthesizer.SpeakSsmlAsync(CreateNaturalSpeechSsml(text, _synthesizer.Voice.Name));
            }
            catch (ArgumentException)
            {
                _synthesizer.SpeakAsync(text);
            }
        }
    }

    private async Task SpeakWithKokoroAsync(string text, CancellationTokenSource cancellation)
    {
        var outputPath = Path.Combine(Path.GetTempPath(), $"ela-kokoro-{Guid.NewGuid():N}.wav");
        try
        {
            var workerPath = Path.Combine(AppContext.BaseDirectory, "KokoroTtsWorker.py");
            var startInfo = new ProcessStartInfo(KokoroPythonPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add(workerPath);
            startInfo.ArgumentList.Add("--model-dir");
            startInfo.ArgumentList.Add(KokoroModelDirectory);
            startInfo.ArgumentList.Add("--data-dir");
            startInfo.ArgumentList.Add(KokoroPhonemeDataDirectory);
            startInfo.ArgumentList.Add("--output");
            startInfo.ArgumentList.Add(outputPath);

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Kokoro-TTS konnte nicht gestartet werden.");
            await process.StandardInput.WriteAsync(text);
            process.StandardInput.Close();
            var standardError = process.StandardError.ReadToEndAsync();
            var standardOutput = process.StandardOutput.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return;
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException((await standardError).Trim() is { Length: > 0 } error
                    ? error
                    : $"Kokoro-TTS wurde mit Code {process.ExitCode} beendet. {(await standardOutput).Trim()}");

            cancellation.Token.ThrowIfCancellationRequested();
            var reader = new AudioFileReader(outputPath);
            var output = new WaveOutEvent();
            var playbackCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlaybackStopped += (_, args) =>
            {
                if (args.Exception is null) playbackCompleted.TrySetResult();
                else playbackCompleted.TrySetException(args.Exception);
            };
            lock (_sync)
            {
                if (cancellation.IsCancellationRequested)
                {
                    reader.Dispose();
                    output.Dispose();
                    return;
                }
                _kokoroReader = reader;
                _kokoroOutput = output;
            }
            output.Init(reader);
            output.Play();
            try { await playbackCompleted.Task.WaitAsync(cancellation.Token); }
            catch (OperationCanceledException) { output.Stop(); }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_kokoroOutput, output)) _kokoroOutput = null;
                    if (ReferenceEquals(_kokoroReader, reader)) _kokoroReader = null;
                }
                output.Dispose();
                reader.Dispose();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                Error?.Invoke($"Die lokale Kokoro-Stimme ist fehlgeschlagen; ELA nutzt vorübergehend Katja: {ex.Message}");
                lock (_sync)
                {
                    if (ReferenceEquals(_kokoroSpeechCancellation, cancellation))
                    {
                        _useKokoroVoice = false;
                        var activeSynthesizer = _synthesizer;
                        if (activeSynthesizer is null)
                            throw new InvalidOperationException("Die Windows-Sprachausgabe ist auf diesem System nicht verfügbar.");
                        var activeVoice = activeSynthesizer.GetInstalledVoices()
                            .FirstOrDefault(voice => voice.VoiceInfo.Name.Equals(activeSynthesizer.Voice.Name, StringComparison.OrdinalIgnoreCase));
                        _currentVoiceName = activeVoice is null ? activeSynthesizer.Voice.Name : GetDisplayName(activeVoice);
                        activeSynthesizer.SpeakAsync(text);
                    }
                }
            }
        }
        finally
        {
            try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch (IOException) { }
            lock (_sync)
            {
                if (ReferenceEquals(_kokoroSpeechCancellation, cancellation)) _kokoroSpeechCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private void CancelKokoroSpeechLocked()
    {
        _kokoroSpeechCancellation?.Cancel();
        try { _kokoroOutput?.Stop(); } catch (InvalidOperationException) { }
    }

    internal static string CreateNaturalSpeechSsml(string text, string voiceName)
    {
        var safeText = Regex.Replace(text ?? string.Empty, "[\\u0000-\\u0008\\u000B\\u000C\\u000E-\\u001F]", " ");
        var escapedText = SecurityElement.Escape(safeText) ?? string.Empty;
        var escapedVoiceName = SecurityElement.Escape(voiceName ?? string.Empty) ?? string.Empty;
        return $"<speak version=\"1.0\" xml:lang=\"de-DE\"><voice name=\"{escapedVoiceName}\"><prosody rate=\"-3%\" pitch=\"-1st\">{escapedText}</prosody></voice></speak>";
    }

    internal static string PrepareSpeechText(string text) =>
        Regex.Replace(text ?? string.Empty, @"\bELA\b", "E. L. A", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string NormalizeVoiceCommandText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;

        var isVoiceAction = Regex.IsMatch(text,
                @"\b(?:öffne|oeffne|öffnen|besuche|rufe|suche|recherchiere|wetter|temperatur|regnet|regen)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
            Regex.IsMatch(text, @"^\s*falscher\s+schiere\b.*\b(?:chrome|edge)\b.*\bnach\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!isVoiceAction) return text;

        var normalized = Regex.Replace(text, @"\btick[\s-]?tack\b", "TikTok", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        normalized = Regex.Replace(normalized, @"\bfalscher\s+schiere\b", "Recherchiere", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        normalized = Regex.Replace(normalized, @"\bredet(?=\s+(?:mit|in)\s+(?:google\s*)?chrome\b)", "Reddit", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        normalized = Regex.Replace(normalized, @"\bregister\s+karte\b", "Registerkarte", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        normalized = Regex.Replace(normalized,
            @"\bh\s+t\s+t\s+p\s+s\s+doppelpunkt\s+doppel\s+slash(?:\s+doppel\s+slash)?\b",
            "https://",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        normalized = Regex.Replace(normalized, @"\bwww\s+punkt\s+([a-z0-9-]+)\s+punkt\s+([a-z]{2,})\b", "www.$1.$2",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        normalized = Regex.Replace(normalized, @"\b([a-z0-9-]+)\s+punkt\s+([a-z]{2,})\b", "$1.$2",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return normalized;
    }

    public void StopSpeaking()
    {
        lock (_sync)
        {
            CancelKokoroSpeechLocked();
            _synthesizer?.SpeakAsyncCancelAll();
        }
    }

    private void OnAudioData(object? sender, WaveInEventArgs e)
    {
        lock (_sync)
        {
            if (_recognizer is null || _stopping) return;
            try
            {
                if (_recognizer.AcceptWaveform(e.Buffer, e.BytesRecorded))
                    AppendRecognized(ParseText(_recognizer.Result()));
                else
                {
                    var partial = ParseText(_recognizer.PartialResult());
                    if (!partial.Equals(_lastPartial, StringComparison.Ordinal))
                    {
                        _lastPartial = partial;
                        StatusChanged?.Invoke(partial.Length > 0 ? $"HÖRT ZU · {partial}" : "MIKROFON AKTIV · SPRICH JETZT");
                    }
                }
            }
            catch (Exception ex) { Error?.Invoke("Die lokale Spracherkennung ist fehlgeschlagen: " + ex.Message); }
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        lock (_sync)
        {
            try
            {
                if (e.Exception is not null) Error?.Invoke("Mikrofonfehler: " + e.Exception.Message);
                if (_stopping && _recognizer is not null)
                {
                    AppendRecognized(ParseText(_recognizer.FinalResult()));
                    var finalText = _recognizedSegments.ToString().Trim();
                    _recognizedSegments.Clear();
                    if (finalText.Length > 0) TranscriptCompleted?.Invoke(finalText);
                }
            }
            finally
            {
                if (_microphone is not null)
                {
                    _microphone.DataAvailable -= OnAudioData;
                    _microphone.RecordingStopped -= OnRecordingStopped;
                    _microphone.Dispose();
                }
                _microphone = null;
                _recognizer?.Dispose();
                _recognizer = null;
                _stopping = false;
                StatusChanged?.Invoke("SPRACHEINGABE BEREIT · LOKAL");
            }
        }
    }

    private void AppendRecognized(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (_recognizedSegments.Length > 0) _recognizedSegments.Append(' ');
        _recognizedSegments.Append(text.Trim());
    }

    private static string ParseText(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("text", out var text) ? text.GetString()?.Trim() ?? string.Empty : string.Empty;
        }
        catch (JsonException) { return string.Empty; }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_microphone is not null)
            {
                _microphone.DataAvailable -= OnAudioData;
                _microphone.RecordingStopped -= OnRecordingStopped;
                try { _microphone.StopRecording(); } catch (InvalidOperationException) { }
                _microphone.Dispose();
                _microphone = null;
            }
            _recognizer?.Dispose();
            _recognizer = null;
            _microphone?.Dispose();
            _microphone = null;
            _model?.Dispose();
            _model = null;
            CancelKokoroSpeechLocked();
            _synthesizer?.Dispose();
        }
    }
}
