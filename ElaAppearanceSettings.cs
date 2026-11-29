using System.IO;
using System.Text.Json;

namespace Ela.Desktop;

internal sealed class ElaAppearanceSettings
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ELA", "appearance.json");
    private static readonly HashSet<string> SupportedThemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "orange", "blue", "copper", "red"
    };
    private readonly object _sync = new();

    public string Theme { get; private set; } = "orange";

    public ElaAppearanceSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                using var json = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                if (json.RootElement.TryGetProperty("theme", out var theme) && theme.GetString() is { } value && SupportedThemes.Contains(value))
                    Theme = value.ToLowerInvariant();
            }
            else Save();
        }
        catch (IOException) { }
        catch (JsonException) { }
    }

    public void SetTheme(string theme)
    {
        if (!SupportedThemes.Contains(theme)) throw new InvalidOperationException("Dieser Farbstil wird nicht unterstützt.");
        lock (_sync)
        {
            Theme = theme.ToLowerInvariant();
            Save();
        }
        ElaActivityLog.Append("EINSTELLUNG", $"Farbstil gespeichert: {Theme}");
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new { theme = Theme }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
