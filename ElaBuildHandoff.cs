using System.Diagnostics;
using System.IO;

namespace Ela.Desktop;

internal static class ElaBuildHandoff
{
    internal const string BuildMarkerContents = "ELA_SELF_IMPROVEMENT_BUILD_V1";

    internal static string ManifestPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ELA", "SelfImprovement", "pending-build.txt");

    internal static bool TryGetPendingExecutable(string manifestPath, string currentExecutable, out string executable)
    {
        executable = string.Empty;
        try
        {
            if (!File.Exists(manifestPath)) return false;
            var candidate = File.ReadAllText(manifestPath).Trim();
            if (candidate.Length == 0) return false;

            candidate = Path.GetFullPath(candidate);
            var current = Path.GetFullPath(currentExecutable);
            if (string.Equals(candidate, current, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate)) return false;

            var directory = Path.GetDirectoryName(candidate);
            if (directory is null || !File.Exists(Path.Combine(directory, ".ela-self-improvement-build")) ||
                !string.Equals(File.ReadAllText(Path.Combine(directory, ".ela-self-improvement-build")).Trim(),
                    BuildMarkerContents, StringComparison.Ordinal))
                return false;

            if (!File.Exists(Path.Combine(directory, "index.html"))) return false;
            executable = candidate;
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    internal static bool TryGetPendingExecutableForTesting(string manifestPath, string currentExecutable, out string executable) =>
        TryGetPendingExecutable(manifestPath, currentExecutable, out executable);

    internal static void PruneUnusedBuilds(string stagingRoot, string keepExecutable)
    {
        try
        {
            var root = Path.GetFullPath(stagingRoot);
            if (!Directory.Exists(root)) return;

            var activeExecutables = new List<string>();
            foreach (var process in Process.GetProcessesByName("ELA"))
            {
                using (process)
                {
                    try
                    {
                        var path = process.MainModule?.FileName;
                        if (string.IsNullOrWhiteSpace(path)) return;
                        activeExecutables.Add(Path.GetFullPath(path));
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                    {
                        return;
                    }
                }
            }

            var keepDirectory = Path.GetDirectoryName(Path.GetFullPath(keepExecutable));
            foreach (var directory in Directory.EnumerateDirectories(root, "build-*", SearchOption.TopDirectoryOnly))
            {
                var fullDirectory = Path.GetFullPath(directory);
                if (string.Equals(fullDirectory, keepDirectory, StringComparison.OrdinalIgnoreCase) ||
                    (File.GetAttributes(fullDirectory) & FileAttributes.ReparsePoint) != 0)
                    continue;

                var prefix = fullDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (activeExecutables.Any(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) continue;
                try { Directory.Delete(fullDirectory, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Cleanup is best-effort; it must never prevent ELA from starting or applying a verified build.
        }
    }

    internal static bool TryLaunchPendingBuild()
    {
        var current = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(current) || !TryGetPendingExecutable(ManifestPath, current, out var pending)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(pending)
            {
                WorkingDirectory = Path.GetDirectoryName(pending)!,
                UseShellExecute = false
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
