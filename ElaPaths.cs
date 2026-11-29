using System.IO;

namespace Ela.Desktop;

/// <summary>Portable defaults for ELA data and optional local speech models.</summary>
internal static class ElaPaths
{
    private static string? GetOverride(string name)
    {
        var value = Environment.GetEnvironmentVariable(name)?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value);
    }

    public static string DataRoot => GetOverride("ELA_DATA_DIR") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ELA");

    public static string VaultPath => GetOverride("ELA_VAULT_PATH") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ELA-Gedächtnis");

    public static string ActivityLogPath => GetOverride("ELA_ACTIVITY_LOG_PATH") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ELA-Aktivitätsprotokoll.txt");

    public static string VoskModelPath => GetOverride("ELA_VOSK_MODEL_PATH") ?? Path.Combine(
        DataRoot, "Models", "vosk-model-small-de-0.15");

    public static string KokoroModelDirectory => GetOverride("ELA_KOKORO_MODEL_DIR") ?? Path.Combine(
        DataRoot, "Models", "kokoro-victoria");

    public static string KokoroPythonPath => GetOverride("ELA_KOKORO_PYTHON_PATH") ?? Path.Combine(
        KokoroModelDirectory, "venv", "Scripts", "python.exe");

    public static string KokoroPhonemeDataDirectory => GetOverride("ELA_KOKORO_PHONEME_DATA_DIR") ?? Path.Combine(
        KokoroModelDirectory, "espeak-ng-data");
}
