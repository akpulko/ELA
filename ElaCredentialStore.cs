using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ela.Desktop;

/// <summary>Stores user-requested credentials in a DPAPI-encrypted file scoped to this Windows account.</summary>
internal sealed class ElaCredentialStore
{
    private readonly string _storePath;
    private readonly object _sync = new();
    private static readonly Regex SavePattern = new(
        @"^\s*(?:ela[, ]*)?(?:merke\s+dir|speichere)\s+zugangsdaten\s+(?:für|von)\s+(?<service>[^:\r\n]{1,100})\s*:\s*(?:benutzername|nutzername|username)\s*[:=]\s*(?<username>[^;,\r\n]{1,300})\s*[;,]\s*(?:passwort|kennwort|password)\s*[:=]\s*(?<password>.{1,1000}?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex LookupPattern = new(
        @"^\s*(?:(?:wie\s+lauten|zeige|nenne|gib\s+mir|hole|ruf\s+ab)\s+)?(?:meine\s+)?zugangsdaten\s+(?:für|von)\s+(?<service>[^,?.!\r\n]{1,100}?)[?.!]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PasswordDisclosurePattern = new(
        @"(?i)\b(?:passwort|kennwort|password|passphrase)\b\s*(?:ist\b\s+|lautet\b\s*[:=]?\s*|[:=]\s*)\S+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    public ElaCredentialStore(string? storageDirectory = null)
    {
        var directory = Path.GetFullPath(storageDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ELA"));
        _storePath = Path.Combine(directory, "credentials.dpapi");
    }

    private sealed record Credential(string Username, string Password);

    public static bool TryParseSave(string text, out string service, out string username, out string password)
    {
        var match = SavePattern.Match(text);
        service = match.Success ? match.Groups["service"].Value.Trim() : string.Empty;
        username = match.Success ? match.Groups["username"].Value.Trim() : string.Empty;
        password = match.Success ? match.Groups["password"].Value.Trim() : string.Empty;
        return match.Success && service.Length > 0 && username.Length > 0 && password.Length > 0;
    }

    public static bool TryParseLookup(string text, out string service)
    {
        var match = LookupPattern.Match(text);
        service = match.Success ? match.Groups["service"].Value.Trim() : string.Empty;
        return match.Success && service.Length > 0;
    }

    public void Save(string service, string username, string password)
    {
        lock (_sync)
        {
            var entries = LoadAll();
            entries[service] = new Credential(username, password);
            var json = JsonSerializer.Serialize(entries);
            var encrypted = Protect(Encoding.UTF8.GetBytes(json));
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath)!);
            File.WriteAllBytes(_storePath, encrypted);
        }
    }

    public bool TryGet(string service, out string username, out string password)
    {
        lock (_sync)
        {
            var entries = LoadAll();
            var match = entries.FirstOrDefault(item => item.Key.Equals(service, StringComparison.OrdinalIgnoreCase));
            username = match.Value?.Username ?? string.Empty;
            password = match.Value?.Password ?? string.Empty;
            return match.Value is not null;
        }
    }

    public static bool ContainsPasswordDisclosure(string text) => PasswordDisclosurePattern.IsMatch(text);

    public static bool IsSensitiveCommand(string text) => SavePattern.IsMatch(text) || LookupPattern.IsMatch(text) ||
        ContainsPasswordDisclosure(text);

    private Dictionary<string, Credential> LoadAll()
    {
        try
        {
            if (!File.Exists(_storePath)) return new Dictionary<string, Credential>(StringComparer.OrdinalIgnoreCase);
            var json = Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(_storePath)));
            return JsonSerializer.Deserialize<Dictionary<string, Credential>>(json) ?? new(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException) { throw new InvalidOperationException("Der geschützte Zugangsdaten-Speicher ist beschädigt und konnte nicht gelesen werden."); }
    }

    private static byte[] Protect(byte[] bytes)
    {
        var input = ToBlob(bytes);
        try
        {
            if (!CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var output))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows konnte die Zugangsdaten nicht verschlüsseln.");
            try { return FromBlob(output); }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    private static byte[] Unprotect(byte[] bytes)
    {
        var input = ToBlob(bytes);
        try
        {
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var output))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows konnte die Zugangsdaten für dieses Konto nicht entschlüsseln.");
            try { return FromBlob(output); }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    private static DataBlob ToBlob(byte[] bytes)
    {
        var pointer = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        return new DataBlob { Length = bytes.Length, Data = pointer };
    }

    private static byte[] FromBlob(DataBlob blob)
    {
        var bytes = new byte[blob.Length];
        Marshal.Copy(blob.Data, bytes, 0, blob.Length);
        return bytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Length; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
