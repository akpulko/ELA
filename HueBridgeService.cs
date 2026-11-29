using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.IO;
using System.Linq;
using Haukcode.Mdns;

namespace Ela.Desktop;

internal sealed class HueBridgeService
{
    private const string PairingDeviceType = "ela#desktop";
    private static readonly HttpClient DiscoveryClient = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly string _settingsPath;
    private readonly object _saveLock = new();
    private HueSavedSettings _settings;

    internal HueBridgeService(string? settingsPath = null)
    {
        _settingsPath = string.IsNullOrWhiteSpace(settingsPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ELA", "hue-connection.json")
            : Path.GetFullPath(settingsPath);
        _settings = Load();
    }

    public string BridgeAddress => _settings.BridgeAddress;
    public bool IsPaired => !string.IsNullOrWhiteSpace(_settings.ProtectedApplicationKey);

    public async Task<IReadOnlyList<string>> DiscoverBridgeAddressesLocallyAsync()
    {
        var addresses = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        using var browser = new MdnsBrowser("_hue._tcp");
        void RecordBridge(ServiceProfile service)
        {
            foreach (var address in service.Addresses)
            {
                if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    addresses.TryAdd(address.ToString(), 0);
            }
        }

        browser.ServiceFound += RecordBridge;
        browser.Start();
        await Task.Delay(TimeSpan.FromSeconds(3));
        foreach (var service in browser.CurrentServices()) RecordBridge(service);
        return addresses.Keys.OrderBy(address => address, StringComparer.Ordinal).ToArray();
    }

    public async Task<IReadOnlyList<string>> DiscoverBridgeAddressesAsync()
    {
        using var response = await DiscoveryClient.GetAsync("https://discovery.meethue.com/");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (document.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<string>();

        return document.RootElement.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("internalipaddress", out _))
            .Select(item => item.GetProperty("internalipaddress").GetString())
            .Where(address => IPAddress.TryParse(address, out var parsed) && parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Select(address => IPAddress.Parse(address!).ToString())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(address => address, StringComparer.Ordinal)
            .ToArray();
    }

    public void SetBridgeAddress(string address)
    {
        var host = NormalizeHost(address);
        if (!string.Equals(_settings.BridgeAddress, host, StringComparison.OrdinalIgnoreCase))
        {
            _settings.CertificateSha256 = "";
            _settings.ProtectedApplicationKey = "";
        }
        _settings.BridgeAddress = host;
        Save();
    }

    public async Task PairAsync(string address)
    {
        SetBridgeAddress(address);
        var response = await SendAsync(HttpMethod.Post, "/api", null,
            CreatePairingPayload(), allowFirstCertificate: true);
        using var document = JsonDocument.Parse(response);
        var first = document.RootElement.ValueKind == JsonValueKind.Array && document.RootElement.GetArrayLength() > 0
            ? document.RootElement[0]
            : default;
        if (first.ValueKind == JsonValueKind.Object && first.TryGetProperty("error", out var error))
        {
            var type = error.TryGetProperty("type", out var typeValue) ? typeValue.GetInt32() : 0;
            if (type == 101) throw new InvalidOperationException("Drücke jetzt die runde Taste auf der Hue Bridge und wähle innerhalb von 30 Sekunden erneut „Koppeln“. ");
            throw new InvalidOperationException(error.TryGetProperty("description", out var description)
                ? description.GetString() ?? "Die Hue Bridge hat die Kopplung abgelehnt."
                : "Die Hue Bridge hat die Kopplung abgelehnt.");
        }
        if (first.ValueKind != JsonValueKind.Object || !first.TryGetProperty("success", out var success) ||
            !success.TryGetProperty("username", out var username) || string.IsNullOrWhiteSpace(username.GetString()))
            throw new InvalidOperationException("Die Bridge hat keinen Anwendungsschlüssel zurückgegeben.");

        _settings.ProtectedApplicationKey = Convert.ToBase64String(ProtectedData.Protect(
            Encoding.UTF8.GetBytes(username.GetString()!), optionalEntropy: null, DataProtectionScope.CurrentUser));
        Save();
        await GetTargetsAsync();
    }

    public async Task<IReadOnlyList<HueTarget>> GetTargetsAsync()
    {
        EnsurePaired();
        using var client = CreateClient();
        client.DefaultRequestHeaders.Add("hue-application-key", GetApplicationKey());
        var lightsTask = GetResourceDataAsync(client, "light");
        var roomsTask = GetResourceDataAsync(client, "room");
        var zonesTask = GetResourceDataAsync(client, "zone");
        var groupedTask = GetResourceDataAsync(client, "grouped_light");
        await Task.WhenAll(lightsTask, roomsTask, zonesTask, groupedTask);

        var targets = new List<HueTarget>();
        AddLights(lightsTask.Result, targets);
        var groupStates = ReadGroupStates(groupedTask.Result);
        AddGroups(roomsTask.Result, targets, groupStates);
        AddGroups(zonesTask.Result, targets, groupStates);
        return targets.OrderBy(item => item.Kind == "light" ? 1 : 0).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task SetTargetAsync(string resourceType, string id, string action, double brightness = 55, string? color = null)
    {
        EnsurePaired();
        if (resourceType is not ("light" or "grouped_light")) throw new InvalidOperationException("Unbekannter Hue-Zieltyp.");
        if (action is not ("on" or "off" or "brightness" or "color")) throw new InvalidOperationException("Unbekannte Hue-Aktion.");
        object body = action switch
        {
            "on" => new { on = new { on = true } },
            "off" => new { on = new { on = false } },
            "brightness" => new { dimming = new { brightness = Math.Clamp(brightness, 1, 100) } },
            "color" => new { color = new { xy = ColorToXy(color ?? "warmweiß") }, on = new { on = true } },
            _ => throw new InvalidOperationException("Unbekannte Hue-Aktion.")
        };
        await SendAsync(HttpMethod.Put, $"/clip/v2/resource/{resourceType}/{Uri.EscapeDataString(id)}",
            GetApplicationKey(), body, allowFirstCertificate: false);
    }

    private async Task<string> GetResourceDataAsync(HttpClient client, string type)
    {
        using var response = await client.GetAsync($"/clip/v2/resource/{type}");
        var content = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            var detail = ReadErrorDescription(content);
            if (string.IsNullOrWhiteSpace(detail))
            {
                detail = string.Join(" ", content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (detail.Length > 240) detail = detail[..240];
            }
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail)
                ? $"Hue Bridge meldet HTTP {(int)response.StatusCode}."
                : $"Hue Bridge meldet HTTP {(int)response.StatusCode}: {detail}");
        }
        return content;
    }

    private static string ReadErrorDescription(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            if (!document.RootElement.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array)
                return string.Empty;
            var descriptions = errors.EnumerateArray()
                .Where(error => error.ValueKind == JsonValueKind.Object && error.TryGetProperty("description", out _))
                .Select(error => error.GetProperty("description").GetString())
                .Where(description => !string.IsNullOrWhiteSpace(description));
            return string.Join("; ", descriptions);
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private void AddLights(string json, List<HueTarget> targets)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data)) return;
        foreach (var item in data.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idValue) || !item.TryGetProperty("metadata", out var metadata) ||
                !metadata.TryGetProperty("name", out var nameValue)) continue;
            var isOn = item.TryGetProperty("on", out var onValue) && onValue.TryGetProperty("on", out var state) && state.GetBoolean();
            var brightness = item.TryGetProperty("dimming", out var dimming) && dimming.TryGetProperty("brightness", out var level) ? level.GetDouble() : 55;
            targets.Add(new HueTarget(idValue.GetString() ?? "", nameValue.GetString() ?? "Leuchte", "light", "light", isOn, brightness));
        }
    }

    private static Dictionary<string, (bool IsOn, double Brightness)> ReadGroupStates(string json)
    {
        var states = new Dictionary<string, (bool IsOn, double Brightness)>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data)) return states;
        foreach (var item in data.EnumerateArray())
        {
            if (item.TryGetProperty("id", out var id) && item.TryGetProperty("on", out var on) &&
                on.TryGetProperty("on", out var state))
            {
                var brightness = item.TryGetProperty("dimming", out var dimming) && dimming.TryGetProperty("brightness", out var level) ? level.GetDouble() : 55;
                states[id.GetString() ?? ""] = (state.GetBoolean(), brightness);
            }
        }
        return states;
    }

    private void AddGroups(string json, List<HueTarget> targets, Dictionary<string, (bool IsOn, double Brightness)> groupStates)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data)) return;
        foreach (var item in data.EnumerateArray())
        {
            if (!item.TryGetProperty("metadata", out var metadata) || !metadata.TryGetProperty("name", out var nameValue) ||
                !item.TryGetProperty("services", out var services)) continue;
            var groupId = services.EnumerateArray()
                .Where(service => service.TryGetProperty("rtype", out var rtype) && rtype.GetString() == "grouped_light")
                .Select(service => service.TryGetProperty("rid", out var rid) ? rid.GetString() : null)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            if (groupId is null) continue;
            (bool IsOn, double Brightness) state = groupStates.TryGetValue(groupId, out var current) ? current : (false, 55d);
            targets.Add(new HueTarget(groupId, nameValue.GetString() ?? "Gruppe", "grouped_light", "group", state.IsOn, state.Brightness));
        }
    }

    private async Task<string> SendAsync(HttpMethod method, string path, string? applicationKey, object? body, bool allowFirstCertificate)
    {
        using var client = CreateClient(allowFirstCertificate);
        using var request = new HttpRequestMessage(method, path);
        if (!string.IsNullOrWhiteSpace(applicationKey)) request.Headers.Add("hue-application-key", applicationKey);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Hue Bridge meldet HTTP {(int)response.StatusCode}: {content}");
        return content;
    }

    private static object CreatePairingPayload() => new { devicetype = PairingDeviceType };

    internal static JsonElement CreatePairingPayloadForTesting() => JsonSerializer.SerializeToElement(CreatePairingPayload());

    private HttpClient CreateClient(bool allowFirstCertificate = false)
    {
        var handler = new HttpClientHandler();
        handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
        {
            if (certificate is null) return false;
            var fingerprint = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
            if (!string.IsNullOrEmpty(_settings.CertificateSha256))
                return string.Equals(fingerprint, _settings.CertificateSha256, StringComparison.OrdinalIgnoreCase);
            if (!allowFirstCertificate) return false;
            // Trust on first use only during explicit pairing, then pin this exact bridge certificate.
            _settings.CertificateSha256 = fingerprint;
            Save();
            return true;
        };
        return new HttpClient(handler) { BaseAddress = new Uri($"https://{_settings.BridgeAddress}/"), Timeout = TimeSpan.FromSeconds(8) };
    }

    private string GetApplicationKey()
    {
        EnsurePaired();
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(_settings.ProtectedApplicationKey!),
                optionalEntropy: null, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException("Der gespeicherte Hue-Schlüssel kann auf diesem Windows-Konto nicht entschlüsselt werden. Kopple die Bridge erneut.");
        }
    }

    private void EnsurePaired()
    {
        if (string.IsNullOrWhiteSpace(_settings.BridgeAddress) || !IsPaired)
            throw new InvalidOperationException("Hue ist noch nicht gekoppelt. Öffne Einstellungen und verbinde zuerst deine Bridge.");
    }

    private static string NormalizeHost(string value)
    {
        if (!Uri.TryCreate(value.Contains("://", StringComparison.Ordinal) ? value : $"https://{value}", UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && uri.Scheme != "http") || string.IsNullOrWhiteSpace(uri.Host) || uri.AbsolutePath != "/")
            throw new InvalidOperationException("Gib die IP-Adresse deiner Hue Bridge ein, zum Beispiel 192.168.1.20.");
        return uri.Host;
    }

    private static (double x, double y) ColorToXy(string color) => color.Trim().ToLowerInvariant() switch
    {
        "rot" => (.675, .322), "grün" or "gruen" => (.409, .518), "blau" => (.167, .04),
        "violett" or "lila" => (.272, .109), "rosa" or "pink" => (.38, .18),
        "orange" => (.556, .408), "warmweiß" or "warmweiss" => (.457, .41),
        "kaltweiß" or "kaltweiss" or "weiß" or "weiss" => (.313, .329),
        _ => throw new InvalidOperationException("Farbe nicht erkannt. Unterstützt: Rot, Grün, Blau, Violett, Rosa, Orange, Warmweiß und Kaltweiß.")
    };

    private HueSavedSettings Load()
    {
        if (TryLoad(_settingsPath, out var settings)) return settings;

        var backupPath = _settingsPath + ".bak";
        if (TryLoad(backupPath, out settings))
        {
            try { WriteSettingsAtomically(settings, backupCurrentFile: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ElaActivityLog.Append("HUE-SPEICHER", $"Sicherung geladen; Wiederherstellung der Hauptdatei fehlgeschlagen ({ex.GetType().Name}).");
            }
            ElaActivityLog.Append("HUE-SPEICHER", "Hue-Verbindung aus der Sicherung wiederhergestellt.");
            return settings;
        }

        if (File.Exists(_settingsPath))
            ElaActivityLog.Append("HUE-SPEICHER", "Hue-Verbindungsdatei und Sicherung konnten nicht gelesen werden. Dateien bleiben zur Wiederherstellung erhalten.");
        return new();
    }

    private static bool TryLoad(string path, out HueSavedSettings settings)
    {
        try
        {
            if (!File.Exists(path)) { settings = new(); return false; }
            settings = JsonSerializer.Deserialize<HueSavedSettings>(File.ReadAllText(path)) ?? new();
            if (!string.IsNullOrWhiteSpace(settings.ProtectedApplicationKey))
            {
                var protectedKey = Convert.FromBase64String(settings.ProtectedApplicationKey);
                var key = ProtectedData.Unprotect(protectedKey, optionalEntropy: null, DataProtectionScope.CurrentUser);
                if (key.Length == 0) { settings = new(); return false; }
            }
            return !string.IsNullOrWhiteSpace(settings.BridgeAddress);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or FormatException or CryptographicException)
        {
            settings = new();
            return false;
        }
    }

    private void Save()
    {
        lock (_saveLock)
        {
            WriteSettingsAtomically(_settings, backupCurrentFile: true);
        }
    }

    private void WriteSettingsAtomically(HueSavedSettings settings, bool backupCurrentFile)
    {
        var directory = Path.GetDirectoryName(_settingsPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = _settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var backupPath = _settingsPath + ".bak";
        var temporaryBackupPath = backupPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var contents = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(contents);
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _settingsPath, overwrite: true);

            if (backupCurrentFile)
            {
                try
                {
                    File.Copy(_settingsPath, temporaryBackupPath, overwrite: false);
                    File.Move(temporaryBackupPath, backupPath, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ElaActivityLog.Append("HUE-SPEICHER", $"Kopplung gespeichert; Sicherung konnte nicht aktualisiert werden ({ex.GetType().Name}).");
                }
            }
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            if (File.Exists(temporaryBackupPath)) File.Delete(temporaryBackupPath);
        }
    }

    private sealed class HueSavedSettings
    {
        public string BridgeAddress { get; set; } = "";
        public string ProtectedApplicationKey { get; set; } = "";
        public string CertificateSha256 { get; set; } = "";
    }

    internal sealed record HueTarget(string Id, string Name, string ResourceType, string Kind, bool IsOn, double Brightness);
}
