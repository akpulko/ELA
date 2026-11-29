using System.IO;
using System.Text.Json;

namespace Ela.Desktop;

/// <summary>Persistent, user-controlled capability grants for ELA's local PC tools.</summary>
internal sealed class ElaPermissions
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ELA", "permissions.json");
    private readonly object _sync = new();
    private Dictionary<string, bool> _grants = new(StringComparer.OrdinalIgnoreCase)
    {
        // Public builds start with every capability disabled. Users opt in from Settings.
        ["observe"] = false, ["mouse"] = false, ["keyboard"] = false, ["apps"] = false, ["files"] = false,
        ["allPrograms"] = false, ["downloads"] = false, ["install"] = false, ["credentials"] = false
    };

    public ElaPermissions()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                Save();
                return;
            }
            var saved = JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(SettingsPath));
            if (saved is not null)
                foreach (var key in _grants.Keys.ToArray())
                    if (saved.TryGetValue(key, out var value)) _grants[key] = value;
            Save(); // Persist newly introduced settings with their defaults during upgrades.
        }
        catch (IOException) { }
        catch (JsonException) { }
    }

    public bool Allows(string capability)
    {
        lock (_sync)
        {
            if (_grants.TryGetValue(capability, out var allowed) && allowed) return true;
            return _grants.TryGetValue("allPrograms", out var allPrograms) && allPrograms &&
                capability is "observe" or "mouse" or "keyboard" or "apps";
        }
    }

    public IReadOnlyDictionary<string, bool> Snapshot()
    {
        lock (_sync)
        {
            var snapshot = new Dictionary<string, bool>(_grants);
            if (snapshot.TryGetValue("allPrograms", out var allPrograms) && allPrograms)
                foreach (var key in new[] { "observe", "mouse", "keyboard", "apps" }) snapshot[key] = true;
            return snapshot;
        }
    }

    public void Set(string capability, bool allowed)
    {
        lock (_sync)
        {
            if (capability == "allPrograms")
            {
                _grants["allPrograms"] = allowed;
                foreach (var key in new[] { "observe", "mouse", "keyboard", "apps" }) _grants[key] = allowed;
            }
            else if (!_grants.ContainsKey(capability)) throw new InvalidOperationException("Unbekannte Freigabe.");
            else
            {
                _grants[capability] = allowed;
                if (capability is "observe" or "mouse" or "keyboard" or "apps") _grants["allPrograms"] = false;
            }
            Save();
        }
        ElaActivityLog.Append("FREIGABE", $"{capability}: {(allowed ? "erteilt" : "entzogen")}");
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_grants, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static string? RequiredForTool(string tool) => tool switch
    {
        "computer_list_windows" or "computer_observe" or "computer_activate_window" => "observe",
        "computer_click_desktop_icon" or "computer_move_pointer" or "computer_click" or "computer_drag" or "computer_scroll" => "mouse",
        "computer_type_text" or "computer_press_key" => "keyboard",
        "computer_launch_app" => "apps",
        _ => null
    };
}
