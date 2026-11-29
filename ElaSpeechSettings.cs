using System.IO;
using System.Text.Json;

namespace Ela.Desktop;

internal sealed class ElaSpeechSettings
{
    public const string DefaultVoiceName = "Microsoft Katja (Natural)";
    private static readonly string DefaultSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ELA", "speech.json");
    private readonly string _settingsPath;
    private readonly Action<string, string> _activityLogger;

    public bool SpeakReplies { get; private set; }
    public string VoiceName { get; private set; } = DefaultVoiceName;
    public bool HasVoiceName { get; private set; }

    internal ElaSpeechSettings(string? settingsPath = null, Action<string, string>? activityLogger = null)
    {
        _settingsPath = settingsPath ?? DefaultSettingsPath;
        _activityLogger = activityLogger ?? ElaActivityLog.Append;
        try
        {
            if (File.Exists(_settingsPath))
            {
                using var json = JsonDocument.Parse(File.ReadAllText(_settingsPath));
                SpeakReplies = json.RootElement.TryGetProperty("speakReplies", out var value) && value.ValueKind == JsonValueKind.True;
                if (json.RootElement.TryGetProperty("voiceName", out var voiceValue) && voiceValue.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(voiceValue.GetString()))
                {
                    VoiceName = voiceValue.GetString()!.Trim();
                    HasVoiceName = true;
                }
            }
        }
        catch (IOException) { }
        catch (JsonException) { }
    }

    public void SetSpeakReplies(bool enabled)
    {
        SpeakReplies = enabled;
        Save();
        _activityLogger("EINSTELLUNG · SPRACHE", $"Deutsche Sprachausgabe {(enabled ? "aktiviert" : "deaktiviert")}.");
    }

    public void SetVoiceName(string voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName)) throw new InvalidOperationException("Wähle eine deutsche Stimme aus.");
        VoiceName = voiceName.Trim();
        HasVoiceName = true;
        Save();
        _activityLogger("EINSTELLUNG · SPRACHE", $"ELA-Sprachausgabe auf {VoiceName} gestellt.");
    }

    private void Save()
    {
        HasVoiceName = true;
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        File.WriteAllText(_settingsPath, JsonSerializer.Serialize(new { speakReplies = SpeakReplies, voiceName = VoiceName }));
    }
}
