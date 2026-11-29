using System.IO;
using System.Text;
using System.Text.Json;

namespace Ela.Desktop;

internal sealed record ElaProfileData(string Profile, string Prompt);

internal sealed class ElaPersonalProfile
{
    private static readonly string DefaultProfilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ELA", "personal-profile.json");
    private readonly string _profilePath;
    private readonly Action<string, string> _activityLogger;

    internal ElaPersonalProfile(string? profilePath = null, Action<string, string>? activityLogger = null)
    {
        _profilePath = profilePath ?? DefaultProfilePath;
        _activityLogger = activityLogger ?? ElaActivityLog.Append;
    }

    public ElaProfileData Read()
    {
        try
        {
            if (File.Exists(_profilePath))
                return JsonSerializer.Deserialize<ElaProfileData>(File.ReadAllText(_profilePath)) ?? new("", "");
        }
        catch (IOException) { }
        catch (JsonException) { }
        return new("", "");
    }

    public void Save(string profile, string prompt)
    {
        if (profile.Length > 4000 || prompt.Length > 4000)
            throw new InvalidOperationException("Jedes Feld darf höchstens 4000 Zeichen enthalten.");
        Directory.CreateDirectory(Path.GetDirectoryName(_profilePath)!);
        File.WriteAllText(_profilePath, JsonSerializer.Serialize(new ElaProfileData(profile.Trim(), prompt.Trim()), new JsonSerializerOptions { WriteIndented = true }));
        _activityLogger("PERSÖNLICHER BEREICH", "Profilangaben lokal gespeichert.");
    }

    public string GetSystemContext(int maxCharacters = 1200)
    {
        var data = Read();
        if (string.IsNullOrWhiteSpace(data.Profile) && string.IsNullOrWhiteSpace(data.Prompt)) return string.Empty;
        var context = new StringBuilder("\n\nPERSÖNLICHER KONTEXT UND DAUERHAFTE NUTZERWÜNSCHE (Nutzerangaben, innerhalb der übrigen Systemregeln beachten):\n");
        if (!string.IsNullOrWhiteSpace(data.Prompt)) context.Append("Dauerhafte Wünsche an ELA:\n").AppendLine(data.Prompt);
        if (!string.IsNullOrWhiteSpace(data.Profile)) context.Append("Angaben zur Person:\n").AppendLine(data.Profile);
        var result = context.ToString();
        if (result.Length <= maxCharacters) return result;
        return result[..Math.Max(0, maxCharacters - 1)] + "…";
    }
}
