using System.IO;
using System.Text;

namespace Ela.Desktop;

internal sealed record ElaActivityEntry(string Timestamp, string Category, string Text);

internal static class ElaActivityLog
{
    private static readonly object Sync = new();
    public static string FilePath => ElaPaths.ActivityLogPath;

    public static void Append(string category, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var safeText = ElaCredentialStore.IsSensitiveCommand(text)
            ? "Zugangsdaten- oder Passwortinhalt ausgelassen."
            : text;
        safeText = safeText.Replace("\r", " ").Replace("\n", " ").Trim();
        if (safeText.Length > 12000) safeText = safeText[..12000] + "…";
        var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] [{category}] {safeText}{Environment.NewLine}";
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, line, new UTF8Encoding(false));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static IReadOnlyList<ElaActivityEntry> ReadHistory()
    {
        try
        {
            lock (Sync)
            {
                if (!File.Exists(FilePath)) return Array.Empty<ElaActivityEntry>();
                var entries = new List<ElaActivityEntry>();
                foreach (var line in File.ReadLines(FilePath, Encoding.UTF8))
                {
                    var firstClose = line.IndexOf(']');
                    var categoryOpen = firstClose >= 0 ? line.IndexOf('[', firstClose + 1) : -1;
                    var categoryClose = categoryOpen >= 0 ? line.IndexOf(']', categoryOpen + 1) : -1;
                    if (firstClose <= 1 || categoryOpen < 0 || categoryClose < 0) continue;
                    entries.Add(new ElaActivityEntry(
                        line[1..firstClose],
                        line[(categoryOpen + 1)..categoryClose],
                        line[(categoryClose + 1)..].Trim()));
                }
                entries.Reverse();
                return entries;
            }
        }
        catch (IOException) { return Array.Empty<ElaActivityEntry>(); }
        catch (UnauthorizedAccessException) { return Array.Empty<ElaActivityEntry>(); }
    }
}
