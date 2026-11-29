using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace Ela.Desktop;

/// <summary>
/// Confirmation gate for writes to Windows and installed-application locations.
/// Ordinary user-folder and non-mutating terminal commands do not need an extra prompt.
/// </summary>
internal static class WindowsFileChangeGuard
{
    private static readonly Regex AbsolutePathPattern = new(
        """(?i)(?<![\w])(?:[a-z]:\\[^\s"'<>|?*;,]+)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ProtectedEnvironmentRootPattern = new(
        """(?i)(?:%windir%|%systemroot%|%programfiles(?:\(x86\))?%|%programdata%|\$env:(?:windir|systemroot|programfiles|programfiles\(x86\)|programdata))(?:\\[^\s"'<>|?*;,]*)?""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ProtectedAbsoluteRootPattern = new(
        """(?i)(?<![\w])(?<path>[a-z]:\\(?:windows|program files(?: \(x86\))?|programdata)(?:\\[^\s"'<>|?*;,]+)?)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ProtectedWslRootPattern = new(
        """(?i)(?<![\w])(?<path>/(?:mnt/[a-z]|[a-z])/(?:windows|program files(?: \(x86\))?|programdata)(?:/[^\s"'<>|?*;,]+)?)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex MutatingFileCommandPattern = new(
        @"(?im)(?:^|[\r\n;&|]\s*)(?:sudo\s+)?(?:copy|cp|xcopy|robocopy|move|mv|ren|rename|del|erase|rm|rd|rmdir|mkdir|md|touch|attrib|takeown|icacls|chmod|chown|set-content|add-content|out-file|clear-content|remove-item|rename-item|move-item|copy-item|new-item|set-itemproperty|remove-itemproperty|new-itemproperty|invoke-webrequest\s+.+?-outfile|start-bitstransfer\s+.+?-(?:destination|dest))\b|(?:^|\s)(?:>>?|2>>?)(?=\s*[^=])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ScriptFileMutationPattern = new(
        """(?ix)\bopen\s*\([^,\r\n]+,\s*(?:mode\s*=\s*)?['"](?:[wax]\+?|\+[wax]|r\+)['"]|\b(?:write_text|write_bytes|writefile|writefilesync|appendfile|appendfilesync|unlink|unlinksync|rmtree|copyfile|copytree|rename|replace|mkdir|rmdir|touch|chmod|chown)\s*\(""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex InlineScriptWrapperPattern = new(
        """(?is)\b(?:cmd(?:\.exe)?\b[^\r\n]*?/(?:c|k)\b|powershell(?:\.exe)?\b[^\r\n]*?-(?:command|c)\b|pwsh(?:\.exe)?\b[^\r\n]*?-(?:command|c)\b|wsl(?:\.exe)?\b[^\r\n]*?(?:--exec|-e)\s+(?:bash|sh|zsh)\b[^\r\n]*?\s-(?:c|lc|command)\b|(?:bash|sh|zsh)\b[^\r\n]*?\s-(?:c|lc|command)\b)\s+(?<script>.*)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EncodedPowerShellCommandPattern = new(
        """(?i)\b(?:powershell|pwsh)(?:\.exe)?\b[^\r\n]*?-(?:encodedcommand|enc)(?:\s+|:)(?:"(?<payload>[^"]+)"|'(?<payload>[^']+)'|(?<payload>[^\s]+))""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly UnicodeEncoding StrictPowerShellEncoding = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly (Regex Pattern, string Description)[] WindowsMutationPatterns =
    [
        (new Regex(@"(?i)\breg(?:\.exe)?\s+(?:add|delete|import|restore|load|unload|copy)\b", RegexOptions.Compiled), "Windows-Registrierung"),
        (new Regex(@"(?i)\bbcdedit(?:\.exe)?\s+/(?:set|deletevalue|create|delete|import)\b", RegexOptions.Compiled), "Windows-Startkonfiguration"),
        (new Regex(@"(?i)\b(?:sfc(?:\.exe)?\s+/scannow|dism(?:\.exe)?\s+.+/online\b)", RegexOptions.Compiled), "Windows-Systemabbild"),
        (new Regex(@"(?i)\bsc(?:\.exe)?\s+(?:create|config|delete|failure|start|stop)\b", RegexOptions.Compiled), "Windows-Dienst"),
        (new Regex(@"(?i)\bnetsh(?:\.exe)?\s+(?:advfirewall\s+(?:set|add|delete|reset)|winsock\s+reset|interface\s+(?:set|ipv4\s+set)|int\s+ip\s+reset)\b", RegexOptions.Compiled), "Windows-Netzwerkkonfiguration"),
        (new Regex(@"(?i)\bpowercfg(?:\.exe)?\s+(?:-setactive|-change|-hibernate|-h\s+(?:on|off)|-import|-delete)\b", RegexOptions.Compiled), "Windows-Energieeinstellungen"),
        (new Regex(@"(?i)\b(?:set-executionpolicy|set-service|start-service|stop-service|restart-service|enable-service|disable-service|restart-computer|stop-computer)\b", RegexOptions.Compiled), "Windows-Systemeinstellung oder -Dienst"),
        (new Regex(@"(?i)\bnet(?:\.exe)?\s+user\s+\S+\s+\S+", RegexOptions.Compiled), "Windows-Benutzerkonto"),
        (new Regex(@"(?i)\bschtasks(?:\.exe)?\s+/(?:create|delete|change|run|end)\b", RegexOptions.Compiled), "Windows-Aufgabenplanung"),
        (new Regex(@"(?i)\bwevtutil(?:\.exe)?\s+(?:cl|sl|im|um)\b", RegexOptions.Compiled), "Windows-Ereignisprotokoll")
    ];

    public static bool ConfirmIfProtected(Window owner, string operation, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return Confirm(owner, operation, "Der Zielpfad ist unbekannt.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(targetPath);
        }
        catch
        {
            return Confirm(owner, operation, $"Der Zielpfad konnte nicht sicher geprüft werden:\n{targetPath}");
        }

        if (!IsProtectedLocation(fullPath))
        {
            return true;
        }

        return Confirm(owner, operation, fullPath);
    }

    internal static bool IsProtectedLocation(string fullPath)
    {
        var protectedRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };

        fullPath = ResolveExistingLinks(fullPath);
        if (string.IsNullOrWhiteSpace(fullPath)) return true; // Unauflösbare Pfade werden vorsichtshalber geschützt.

        foreach (var root in protectedRoots.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (fullPath.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                fullPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                fullPath.StartsWith(normalizedRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool RequiresTerminalConfirmation(string? input) =>
        TryGetWindowsInternalChange(input, out _);

    public static bool ConfirmTerminalChangeIfNeeded(Window owner, string? input)
    {
        if (!TryGetWindowsInternalChange(input, out var target)) return true;
        return Confirm(owner, "Windows-interne Änderung im Terminal", target);
    }

    private static bool TryGetWindowsInternalChange(string? input, out string target, int inspectionDepth = 0)
    {
        target = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) return false;

        foreach (Match encodedCommand in EncodedPowerShellCommandPattern.Matches(input))
        {
            if (inspectionDepth >= 4)
            {
                target = "Mehrfach verschachtelter PowerShell-Befehl (Prüftiefe überschritten)";
                return true;
            }
            try
            {
                var bytes = Convert.FromBase64String(encodedCommand.Groups["payload"].Value);
                var decodedScript = StrictPowerShellEncoding.GetString(bytes);
                if (TryGetWindowsInternalChange(decodedScript, out target, inspectionDepth + 1)) return true;
            }
            catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
            {
                target = "Nicht prüfbarer PowerShell-EncodedCommand";
                return true;
            }
        }

        foreach (var (pattern, description) in WindowsMutationPatterns)
        {
            if (!pattern.IsMatch(input)) continue;
            target = description;
            return true;
        }

        var hasFileMutation = MutatingFileCommandPattern.IsMatch(input) || ScriptFileMutationPattern.IsMatch(input) ||
            HasWrappedFileMutation(input) ||
            Regex.IsMatch(input, @"(?i)\b(?:write|append|overwrite|truncate|unlink|remove|delete|copy|move|rename|install|patch)\b");
        if (!hasFileMutation) return false;

        var environmentRoot = ProtectedEnvironmentRootPattern.Match(input);
        if (environmentRoot.Success)
        {
            target = environmentRoot.Value;
            return true;
        }

        var wslRoot = ProtectedWslRootPattern.Match(input);
        if (wslRoot.Success)
        {
            target = wslRoot.Groups["path"].Value;
            return true;
        }

        foreach (Match match in ProtectedAbsoluteRootPattern.Matches(input))
        {
            var candidate = match.Groups["path"].Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}');
            try
            {
                var fullPath = Path.GetFullPath(candidate);
                if (!IsProtectedLocation(fullPath)) continue;
                target = fullPath;
                return true;
            }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (PathTooLongException) { }
        }

        foreach (Match match in AbsolutePathPattern.Matches(input))
        {
            var candidate = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}');
            try
            {
                var fullPath = Path.GetFullPath(candidate);
                if (!IsProtectedLocation(fullPath)) continue;
                target = fullPath;
                return true;
            }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (PathTooLongException) { }
        }

        return false;
    }

    private static bool HasWrappedFileMutation(string input)
    {
        foreach (Match wrapper in InlineScriptWrapperPattern.Matches(input))
        {
            var script = wrapper.Groups["script"].Value.Trim().Trim('"', '\'');
            if (MutatingFileCommandPattern.IsMatch(script) || ScriptFileMutationPattern.IsMatch(script) ||
                Regex.IsMatch(script, @"(?i)\b(?:write|append|overwrite|truncate|unlink|remove|delete|copy|move|rename|install|patch)\b"))
                return true;
        }
        return false;
    }

    private static string ResolveExistingLinks(string fullPath)
    {
        try
        {
            fullPath = Path.GetFullPath(fullPath);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root)) return string.Empty;
            var segments = fullPath[root.Length..].Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            for (var index = 0; index < segments.Length; index++)
            {
                var candidate = Path.Combine(current, segments[index]);
                FileSystemInfo info = new DirectoryInfo(candidate);
                if (!info.Exists) info = new FileInfo(candidate);
                if (!info.Exists && info.LinkTarget is null)
                {
                    for (var rest = index; rest < segments.Length; rest++)
                        current = Path.Combine(current, segments[rest]);
                    return Path.GetFullPath(current);
                }
                current = Path.GetFullPath(info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? candidate);
            }
            return Path.GetFullPath(current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }
    }

    private static bool Confirm(Window owner, string operation, string target)
    {
        var result = System.Windows.MessageBox.Show(
            owner,
            $"ELA möchte eine geschützte Windows-Änderung ausführen.\n\nAktion: {operation}\nZiel: {target}\n\nNur fortfahren, wenn du diese Änderung erwartest.",
            "ELA · Bestätigung für geschützte Änderung",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        return result == MessageBoxResult.Yes;
    }
}
