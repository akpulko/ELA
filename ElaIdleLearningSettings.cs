using System.IO;
using System.Text;
using System.Text.Json;

namespace Ela.Desktop;

internal sealed class ElaIdleLearningSettings
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ELA", "idle-learning.json");

    public bool Enabled { get; private set; } = true;

    public ElaIdleLearningSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var saved = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(SettingsPath));
            if (saved is not null) Enabled = saved.Enabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public void SetEnabled(bool enabled)
    {
        Enabled = enabled;
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new SettingsData { Enabled = enabled }), new UTF8Encoding(false));
        ElaActivityLog.Append("EINSTELLUNG · LERNEN", $"Wissenssuche im Leerlauf {(enabled ? "aktiviert" : "deaktiviert")}.");
    }

    private sealed class SettingsData { public bool Enabled { get; set; } = true; }
}
