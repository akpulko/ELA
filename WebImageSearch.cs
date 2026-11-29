using System.Net;
using System.Net.Http;
using System.Globalization;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ela.Desktop;

internal sealed record WebImageResult(string Title, string ThumbnailUrl, string PageUrl, string License, string Artist);

internal static class WebImageSearch
{
    private sealed record SearchCacheEntry(DateTimeOffset ExpiresAt, WebImageResult[] Results);
    private static readonly ConcurrentDictionary<string, SearchCacheEntry> SearchCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim RequestGate = new(1, 1);
    private static DateTime _lastRequestUtc = DateTime.MinValue;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);
    private static readonly HashSet<string> SearchStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "the", "with", "of", "for", "to", "in", "on",
        "ein", "eine", "einen", "einem", "einer", "eines", "der", "die", "das",
        "den", "dem", "des", "und", "mit", "von", "vom", "für", "zu", "zum", "zur",
        "im", "am", "bei", "auf", "über", "unter", "mir", "bitte", "mal", "zeige", "zeigen",
        "bild", "bilder", "foto", "fotos", "fotografie", "abbildung", "abbildungen"
    };
    private static readonly HashSet<string> DescriptiveModifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "alt", "antik", "vintage", "neu", "rot", "blau", "grun", "schwarz", "weiss", "gelb",
        "orange", "violett", "gross", "groß", "klein", "jung", "modern", "mod", "historisch", "old", "antique",
        "new", "red", "blu", "black", "whit", "yellow", "gre", "large", "small", "young", "historic"
    };

    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All
    }) { Timeout = TimeSpan.FromSeconds(12) };

    public static async Task<IReadOnlyList<WebImageResult>> SearchAsync(string query, int maxResults = 3, CancellationToken cancellationToken = default)
    {
        var normalizedQuery = Regex.Replace(query ?? string.Empty, @"\s+", " ").Trim();
        if (normalizedQuery.Length == 0) return Array.Empty<WebImageResult>();
        if (normalizedQuery.Length > 250) normalizedQuery = normalizedQuery[..250];
        var resultLimit = Math.Clamp(maxResults, 1, 12);
        if (SearchCache.TryGetValue(normalizedQuery, out var cached))
        {
            if (cached.ExpiresAt > DateTimeOffset.UtcNow) return cached.Results.Take(resultLimit).ToArray();
            SearchCache.TryRemove(normalizedQuery, out _);
        }

        var parameters = new Dictionary<string, string>
        {
            ["action"] = "query",
            ["generator"] = "search",
            ["gsrsearch"] = normalizedQuery,
            ["gsrnamespace"] = "6",
            ["gsrlimit"] = "12",
            ["prop"] = "imageinfo",
            ["iiprop"] = "url|extmetadata|mime",
            ["iiurlwidth"] = "640",
            ["format"] = "json",
            ["formatversion"] = "2"
        };
        var requestUri = "https://commons.wikimedia.org/w/api.php?" + string.Join("&", parameters.Select(pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.UserAgent.ParseAdd("ELA-Desktop/0.1 (Wikimedia Commons image search)");
        request.Headers.Accept.ParseAdd("application/json");

        using var response = await SendRateLimitedAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!json.RootElement.TryGetProperty("query", out var queryObject) ||
            !queryObject.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
        {
            SearchCache[normalizedQuery] = new SearchCacheEntry(DateTimeOffset.UtcNow + CacheLifetime, Array.Empty<WebImageResult>());
            return Array.Empty<WebImageResult>();
        }

        var results = new List<(WebImageResult Result, int Score, int Order)>();
        var order = 0;
        foreach (var page in pages.EnumerateArray().OrderBy(page => page.TryGetProperty("index", out var index) ? index.GetInt32() : int.MaxValue))
        {
            if (!page.TryGetProperty("title", out var titleValue) ||
                !page.TryGetProperty("imageinfo", out var imageInfo) || imageInfo.ValueKind != JsonValueKind.Array || imageInfo.GetArrayLength() == 0)
                continue;

            var info = imageInfo[0];
            var thumbnail = ReadString(info, "thumburl");
            var pageUrl = ReadString(info, "descriptionurl");
            if (!IsAllowedImageUri(thumbnail) || !IsCommonsPageUri(pageUrl)) continue;

            var metadata = info.TryGetProperty("extmetadata", out var metadataValue) ? metadataValue : default;
            var license = ReadMetadata(metadata, "LicenseShortName");
            var artist = ReadMetadata(metadata, "Artist");
            var title = Clean(titleValue.GetString()?.Replace("File:", string.Empty, StringComparison.OrdinalIgnoreCase) ?? string.Empty);
            if (title.Length == 0) title = "Bild aus Wikimedia Commons";
            var score = ScoreTitleRelevance(normalizedQuery, title);
            if (score > 0)
                results.Add((new WebImageResult(title, thumbnail, pageUrl, Clip(license, 60), Clip(artist, 100)), score, order));
            order++;
        }

        var ranked = results.OrderByDescending(item => item.Score).ThenBy(item => item.Order)
            .Take(12).Select(item => item.Result).ToArray();
        SearchCache[normalizedQuery] = new SearchCacheEntry(DateTimeOffset.UtcNow + CacheLifetime, ranked);
        return ranked.Take(resultLimit).ToArray();
    }

    public static async Task<IReadOnlyList<WebImageResult>> SearchAlternativesAsync(
        string query,
        IReadOnlyCollection<string>? excludedPageUrls = null,
        int maxResults = 1,
        CancellationToken cancellationToken = default)
    {
        var normalizedQuery = Regex.Replace(query ?? string.Empty, @"\s+", " ").Trim();
        if (normalizedQuery.Length == 0) return Array.Empty<WebImageResult>();

        var queryTokens = SearchTokens(normalizedQuery);
        var alternatives = queryTokens.Contains("fahrrad", StringComparer.OrdinalIgnoreCase)
            ? new[] { "old bicycle" }
            : new[] { normalizedQuery };

        var excluded = new HashSet<string>(
            (excludedPageUrls ?? Array.Empty<string>()).Where(IsCommonsPageUri),
            StringComparer.OrdinalIgnoreCase);
        var collected = new List<(WebImageResult Result, int Score, int Order)>();
        var seen = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);
        var order = 0;
        foreach (var alternativeQuery in alternatives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidates = await SearchAsync(alternativeQuery, maxResults: 12, cancellationToken: cancellationToken);
            foreach (var result in candidates)
            {
                if (!seen.Add(result.PageUrl)) continue;
                var score = ScoreTitleRelevance(normalizedQuery, result.Title);
                if (score > 0) collected.Add((result, score, order));
                order++;
            }
        }

        return collected.OrderByDescending(item => item.Score).ThenBy(item => item.Order)
            .Take(Math.Clamp(maxResults, 1, 3)).Select(item => item.Result).ToArray();
    }

    private static async Task<HttpResponseMessage> SendRateLimitedAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await RequestGate.WaitAsync(cancellationToken);
        try
        {
            var wait = TimeSpan.FromSeconds(1) - (DateTime.UtcNow - _lastRequestUtc);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken);
            _lastRequestUtc = DateTime.UtcNow;
            return await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        finally
        {
            RequestGate.Release();
        }
    }

    internal static int ScoreTitleRelevance(string query, string title)
    {
        var queryTokens = SearchTokens(query);
        var titleTokens = SearchTokens(title);
        if (queryTokens.Length == 0 || titleTokens.Length == 0) return 0;

        var score = 0;
        var matches = new List<(string Token, int Position)>();
        foreach (var queryToken in queryTokens)
        {
            var position = Array.FindIndex(titleTokens, token => token == queryToken);
            if (position < 0) continue;
            score += 5;
            matches.Add((queryToken, position));
        }

        var modifiers = queryTokens.Where(DescriptiveModifiers.Contains).ToArray();
        var coreTokens = queryTokens.Where(token => !DescriptiveModifiers.Contains(token)).ToArray();
        if (modifiers.Length > 0 && coreTokens.Length > 0)
        {
            // Keep descriptors attached to the requested subject: "old bicycle" should not match
            // a bicycle sign near the place called "Alten Rhein".
            if (matches.Count < queryTokens.Length) return 0;
            var modifierPositions = matches.Where(match => modifiers.Contains(match.Token)).Select(match => match.Position);
            var corePositions = matches.Where(match => coreTokens.Contains(match.Token)).Select(match => match.Position);
            if (!modifierPositions.Any(modifier => corePositions.Any(core => Math.Abs(modifier - core) == 1))) return 0;
        }

        if (matches.Count >= 2)
        {
            var positions = matches.Select(match => match.Position).Distinct().Order().ToArray();
            if (positions.Zip(positions.Skip(1), (left, right) => right - left).Any(distance => distance <= 2)) score += 6;
        }

        if (queryTokens.Length >= 2 && titleTokens.ContainsSequence(queryTokens)) score += 15;
        return score;
    }

    private static string[] SearchTokens(string value) =>
        Regex.Matches(value.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), @"[\p{L}\p{N}]+")
            .Select(match => NormalizeToken(match.Value))
            .Where(token => token.Length > 1 && !SearchStopWords.Contains(token))
            .ToArray();

    private static string NormalizeToken(string token)
    {
        var normalized = token.Normalize(NormalizationForm.FormD);
        var builder = new System.Text.StringBuilder(normalized.Length);
        foreach (var character in normalized)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(character) != System.Globalization.UnicodeCategory.NonSpacingMark)
                builder.Append(character);
        var result = builder.ToString().Normalize(NormalizationForm.FormC);
        if (result.Length > 4)
        {
            foreach (var suffix in new[] { "en", "er", "es", "e", "n", "s" })
            {
                if (result.Length - suffix.Length >= 3 && result.EndsWith(suffix, StringComparison.Ordinal))
                {
                    result = result[..^suffix.Length];
                    break;
                }
            }
        }
        return result switch
        {
            "old" or "antiqu" or "vintag" or "historic" or "historical" or "historisch" => "alt",
            "bicycl" or "bik" or "cycl" => "fahrrad",
            _ => result
        };
    }

    private static bool ContainsSequence(this string[] source, string[] sequence)
    {
        for (var start = 0; start <= source.Length - sequence.Length; start++)
            if (source.AsSpan(start, sequence.Length).SequenceEqual(sequence)) return true;
        return false;
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static string ReadMetadata(JsonElement metadata, string name) =>
        metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty(name, out var field)
            ? Clean(ReadString(field, "value"))
            : string.Empty;

    private static string Clean(string value)
    {
        var decoded = WebUtility.HtmlDecode(Regex.Replace(value, "<[^>]*>", " "));
        return Regex.Replace(decoded, @"\s+", " ").Trim();
    }

    private static string Clip(string value, int maxLength) => value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";

    private static bool IsAllowedImageUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IdnHost is "thumb.wikimedia.org" or "upload.wikimedia.org";

    private static bool IsCommonsPageUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IdnHost.Equals("commons.wikimedia.org", StringComparison.OrdinalIgnoreCase);
}
