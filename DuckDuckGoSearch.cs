using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Ela.Desktop;

internal sealed record WebSearchResult(string Title, string Snippet, string Url, string PageExcerpt = "");
internal sealed record WebSearchAvailability(bool DuckDuckGo, bool Bing)
{
    public bool Available => DuckDuckGo || Bing;
    public string ActiveProvider => DuckDuckGo ? "DDG BEREIT" : Bing ? "BING ERSATZ" : "FEHLER";
}

internal static class DuckDuckGoSearch
{
    private static readonly TimeSpan AvailabilityProbeTimeout = TimeSpan.FromSeconds(5);
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly HttpClient BingClient = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly HttpClient WikipediaClient = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly HttpClient PageClient = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All
    }) { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly Regex ResultLink = new(
        "<a[^>]*class=\"result__a\"[^>]*href=\"([^\"]+)\"[^>]*>(.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex ResultSnippet = new(
        "<a[^>]*class=\"result__snippet[^\"]*\"[^>]*>(.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex HtmlTags = new("<[^>]+>", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex NonContentBlocks = new("<(script|style|noscript|svg|iframe)\\b[^>]*>.*?</\\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    public static async Task<WebSearchAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        var duckDuckGoTask = ProbeSearchEngineAsync(
            Client,
            "https://html.duckduckgo.com/html/?kl=de-de&kp=1&q=ELA+Verbindungstest",
            "text/html",
            cancellationToken);
        var bingTask = ProbeSearchEngineAsync(
            BingClient,
            "https://www.bing.com/search?format=rss&setlang=de&q=ELA+Verbindungstest",
            "application/rss+xml,application/xml;q=0.9,*/*;q=0.5",
            cancellationToken);

        var reachable = await Task.WhenAll(duckDuckGoTask, bingTask);
        return new WebSearchAvailability(reachable[0], reachable[1]);
    }

    private static async Task<bool> ProbeSearchEngineAsync(
        HttpClient client,
        string url,
        string accept,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AvailabilityProbeTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ELA-Desktop/0.2 (local web search availability check)");
        request.Headers.Accept.ParseAdd(accept);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    public static async Task<IReadOnlyList<WebSearchResult>> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 500)
        {
            throw new InvalidOperationException("Die Suchanfrage ist leer oder zu lang.");
        }

        try
        {
            var results = await SearchDuckDuckGoAsync(query, cancellationToken);
            if (results.Count > 0) return results;
            ElaActivityLog.Append("WEB-SUCHE", "DuckDuckGo lieferte keine Treffer; ELA versucht die normale Bing-Websuche.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ElaActivityLog.Append("WEB-SUCHE", "DuckDuckGo überschritt das Zeitlimit; ELA versucht die normale Bing-Websuche.");
        }
        catch (HttpRequestException ex)
        {
            ElaActivityLog.Append("WEB-SUCHE", $"DuckDuckGo war nicht erreichbar ({(int?)ex.StatusCode ?? 0}); ELA versucht die normale Bing-Websuche.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var fallbackResults = await SearchBingRssAsync(query, cancellationToken);
        if (fallbackResults.Count > 0)
        {
            ElaActivityLog.Append("WEB-SUCHE", $"Bing lieferte {fallbackResults.Count} passende normale Webtreffer.");
            return fallbackResults;
        }
        ElaActivityLog.Append("WEB-SUCHE", "Bing lieferte keine passenden Treffer; ELA versucht die freie Wikipedia-Suche als letzte Recherchequelle.");
        var encyclopediaResults = await SearchWikipediaAsync(query, cancellationToken);
        if (encyclopediaResults.Count > 0)
        {
            ElaActivityLog.Append("WEB-SUCHE", $"Wikipedia lieferte {encyclopediaResults.Count} passende Enzyklopädie-Treffer als Ersatzquelle.");
            return encyclopediaResults;
        }
        throw new HttpRequestException("DuckDuckGo und Bing lieferten keine passenden Treffer; auch die Wikipedia-Suche fand nichts Verwertbares.");
    }

    private static async Task<IReadOnlyList<WebSearchResult>> SearchWikipediaAsync(string query, CancellationToken cancellationToken)
    {
        // Keep this as a last-resort source: it is fast and free, but intentionally
        // narrower than a general web search. A few concise variants handle long
        // model-generated queries without accepting unrelated encyclopedia pages.
        var terms = Regex.Matches(query.ToLowerInvariant(), @"\p{L}{3,}")
            .Select(match => match.Value)
            .Where(term => !FallbackStopWords.Contains(term))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var queries = new List<string> { query };
        if (terms.Length > 2)
        {
            queries.Add(string.Join(' ', terms.Take(3)));
            queries.Add(string.Join(' ', terms.Skip(Math.Max(0, terms.Length - 2))));
        }
        else if (terms.Length > 0)
        {
            queries.Add(string.Join(' ', terms));
        }

        var results = new List<WebSearchResult>(5);
        foreach (var candidate in queries.Distinct(StringComparer.OrdinalIgnoreCase).Take(3))
        {
            var found = await SearchWikipediaEndpointAsync("de", candidate, cancellationToken);
            AddRelevantWikipediaResults(results, found, candidate);
            if (results.Count >= 3) break;
        }

        // English articles are useful for technical subjects where German Wikipedia
        // has no matching page. Only use this after German variants found nothing.
        if (results.Count == 0 && cancellationToken.IsCancellationRequested is false)
        {
            var englishQuery = terms.Length > 0 ? string.Join(' ', terms.Take(4)) : query;
            AddRelevantWikipediaResults(results, await SearchWikipediaEndpointAsync("en", englishQuery, cancellationToken), englishQuery);
        }
        return results.Take(5).ToArray();
    }

    internal static Task<IReadOnlyList<WebSearchResult>> SearchWikipediaForTestingAsync(string query, CancellationToken cancellationToken = default) =>
        SearchWikipediaAsync(query, cancellationToken);

    private static readonly HashSet<string> FallbackStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "aber", "auch", "auf", "aus", "bei", "das", "dem", "den", "der", "des", "die", "durch", "ein", "eine", "einer", "eines", "für", "gegen", "im", "in", "mit", "nach", "oder", "sich", "über", "um", "und", "von", "vor", "was", "wie", "zur", "zum", "the", "and", "for", "from", "how", "into", "using", "with"
    };

    private static async Task<IReadOnlyList<WebSearchResult>> SearchWikipediaEndpointAsync(string language, string query, CancellationToken cancellationToken)
    {
        var host = language == "en" ? "en.wikipedia.org" : "de.wikipedia.org";
        var url = $"https://{host}/w/api.php?action=query&list=search&format=json&utf8=1&srlimit=5&srprop=snippet&srsearch={Uri.EscapeDataString(query)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ELA-Desktop/0.2 (Windows; local-first assistant web research)");
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await WikipediaClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (json.Length > 1_000_000) throw new InvalidOperationException("Die Wikipedia-Antwort war unerwartet groß.");
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("query", out var queryNode) ||
            !queryNode.TryGetProperty("search", out var searchNode) || searchNode.ValueKind != JsonValueKind.Array)
            return Array.Empty<WebSearchResult>();

        var results = new List<WebSearchResult>();
        foreach (var item in searchNode.EnumerateArray())
        {
            var title = Clean(item.TryGetProperty("title", out var titleNode) ? titleNode.GetString() ?? string.Empty : string.Empty);
            var snippet = Clean(item.TryGetProperty("snippet", out var snippetNode) ? snippetNode.GetString() ?? string.Empty : string.Empty);
            if (title.Length == 0) continue;
            var page = Uri.EscapeDataString(title.Replace(' ', '_'));
            results.Add(new WebSearchResult(title, snippet, $"https://{host}/wiki/{page}"));
        }
        return results;
    }

    private static void AddRelevantWikipediaResults(List<WebSearchResult> destination, IReadOnlyList<WebSearchResult> candidates, string query)
    {
        foreach (var result in candidates)
        {
            if (!IsRelevantFallbackResult(query, result.Title, result.Snippet) ||
                destination.Any(existing => string.Equals(existing.Url, result.Url, StringComparison.OrdinalIgnoreCase))) continue;
            destination.Add(result);
            if (destination.Count == 5) return;
        }
    }

    private static async Task<IReadOnlyList<WebSearchResult>> SearchDuckDuckGoAsync(string query, CancellationToken cancellationToken)
    {
        var url = "https://html.duckduckgo.com/html/?kl=de-de&kp=1&q=" + Uri.EscapeDataString(query);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ELA-Desktop/0.2 (Windows; user-requested web search)");
        request.Headers.AcceptLanguage.ParseAdd("de-DE,de;q=0.9,en;q=0.7");

        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync(cancellationToken);
        var links = ResultLink.Matches(html);
        var snippets = ResultSnippet.Matches(html);
        var results = new List<WebSearchResult>();

        for (var i = 0; i < links.Count && results.Count < 5; i++)
        {
            var title = Clean(links[i].Groups[2].Value);
            var target = DecodeTarget(links[i].Groups[1].Value);
            var snippet = i < snippets.Count ? Clean(snippets[i].Groups[1].Value) : string.Empty;
            if (title.Length == 0 || !Uri.TryCreate(target, UriKind.Absolute, out var parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
                continue;
            results.Add(new WebSearchResult(title, snippet, parsed.AbsoluteUri));
        }

        return results;
    }

    private static async Task<IReadOnlyList<WebSearchResult>> SearchBingRssAsync(string query, CancellationToken cancellationToken)
    {
        var url = "https://www.bing.com/search?format=rss&setlang=de&q=" + Uri.EscapeDataString(query);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ELA-Desktop/0.2 (Windows; user-requested web search)");
        request.Headers.Accept.ParseAdd("application/rss+xml,application/xml;q=0.9,*/*;q=0.5");
        using var response = await BingClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var xml = await response.Content.ReadAsStringAsync(cancellationToken);
        return ParseBingRss(xml, query);
    }

    private static IReadOnlyList<WebSearchResult> ParseBingRss(string xml, string query)
    {
        if (xml.Length > 2_000_000) throw new InvalidOperationException("Die Bing-Antwort war unerwartet groß.");
        using var stringReader = new StringReader(xml);
        using var reader = XmlReader.Create(stringReader, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 2_000_000
        });
        var document = XDocument.Load(reader);
        var results = new List<WebSearchResult>(5);
        foreach (var item in document.Descendants().Where(element => element.Name.LocalName == "item"))
        {
            var title = Clean(item.Elements().FirstOrDefault(element => element.Name.LocalName == "title")?.Value ?? string.Empty);
            var url = item.Elements().FirstOrDefault(element => element.Name.LocalName == "link")?.Value.Trim() ?? string.Empty;
            var snippet = Clean(item.Elements().FirstOrDefault(element => element.Name.LocalName == "description")?.Value ?? string.Empty);
            if (title.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) ||
                !IsRelevantFallbackResult(query, title, snippet) ||
                results.Any(existing => string.Equals(existing.Url, parsed.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                continue;
            results.Add(new WebSearchResult(title, snippet, parsed.AbsoluteUri));
            if (results.Count == 5) break;
        }
        return results;
    }

    private static bool IsRelevantFallbackResult(string query, string title, string snippet)
    {
        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "aber", "auch", "auf", "aus", "bei", "das", "dem", "den", "der", "des", "die", "durch", "ein", "eine", "einer", "eines", "für", "gegen", "im", "in", "mit", "nach", "oder", "sich", "über", "um", "und", "von", "vor", "was", "wie", "zur", "zum", "the", "and", "for", "from", "how", "into", "using", "with"
        };
        var terms = Regex.Matches(query.ToLowerInvariant(), @"\p{L}{3,}")
            .Select(match => match.Value)
            .Where(term => !stopWords.Contains(term))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (terms.Length == 0) return true;
        var resultTerms = Regex.Matches((title + " " + snippet).ToLowerInvariant(), @"\p{L}{3,}")
            .Select(match => match.Value)
            .ToArray();
        var matched = terms.Count(term => resultTerms.Any(result =>
            result.StartsWith(term, StringComparison.Ordinal) || term.StartsWith(result, StringComparison.Ordinal)));
        var requiredMatches = terms.Length == 1 ? 1 : Math.Max(2, (terms.Length + 1) / 2);
        return matched >= requiredMatches;
    }

    internal static IReadOnlyList<WebSearchResult> ParseBingRssForTesting(string xml, string query) => ParseBingRss(xml, query);

    public static async Task<IReadOnlyList<WebSearchResult>> EnrichTopResultsAsync(IReadOnlyList<WebSearchResult> results, int maxResults = 3, CancellationToken cancellationToken = default)
    {
        var selected = results.Take(Math.Clamp(maxResults, 1, 5)).ToArray();
        var enriched = await Task.WhenAll(selected.Select(async result =>
        {
            try
            {
                var excerpt = await FetchPublicPageExcerptAsync(result.Url, cancellationToken);
                return result with { PageExcerpt = excerpt };
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
            {
                return result;
            }
        }));
        return enriched.Concat(results.Skip(selected.Length)).ToArray();
    }

    private static async Task<string> FetchPublicPageExcerptAsync(string url, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var current) || !IsPublicWebUri(current)) return string.Empty;

        for (var redirect = 0; redirect <= 2; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("ELA-Desktop/0.2 (Windows; user-requested web research)");
            request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9");
            request.Headers.AcceptLanguage.ParseAdd("de-DE,de;q=0.9,en;q=0.7");
            using var response = await PageClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                if (redirect == 2) return string.Empty;
                var redirected = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (!IsPublicWebUri(redirected)) return string.Empty;
                current = redirected;
                continue;
            }

            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml")) return string.Empty;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            while (buffer.Length < 1_000_000)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, 1_000_000 - buffer.Length)), cancellationToken);
                if (read == 0) break;
                buffer.Write(chunk, 0, read);
            }

            var html = Encoding.UTF8.GetString(buffer.ToArray());
            var main = Regex.Match(html, "<(?:main|article)\\b[^>]*>(.*?)</(?:main|article)>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (main.Success) html = main.Groups[1].Value;
            html = NonContentBlocks.Replace(html, " ");
            var text = WebUtility.HtmlDecode(HtmlTags.Replace(html, " "));
            text = Regex.Replace(text, "[\\t\\r\\n ]+", " ").Trim();
            if (text.Length > 0 && text.Count(character => !char.IsControl(character) || char.IsWhiteSpace(character)) < text.Length * 0.95)
                return string.Empty;
            var ingredientsIndex = text.IndexOf("Zutaten", StringComparison.OrdinalIgnoreCase);
            if (ingredientsIndex > 300)
                text = text[Math.Max(0, ingredientsIndex - 220)..];
            return text.Length > 1800 ? text[..1800] : text;
        }
        return string.Empty;
    }

    private static bool IsPublicWebUri(Uri uri)
    {
        if (uri.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(uri.Host) ||
            uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith(".test", StringComparison.OrdinalIgnoreCase)) return false;
        return !IPAddress.TryParse(uri.Host, out _);
    }

    private static string DecodeTarget(string value)
    {
        var decoded = WebUtility.HtmlDecode(value);
        var targetMatch = Regex.Match(decoded, "(?:[?&])uddg=([^&]+)", RegexOptions.IgnoreCase);
        if (targetMatch.Success)
        {
            decoded = Uri.UnescapeDataString(targetMatch.Groups[1].Value);
        }
        else if (decoded.StartsWith("//", StringComparison.Ordinal))
        {
            decoded = "https:" + decoded;
        }

        return WebUtility.HtmlDecode(decoded);
    }

    private static string Clean(string html)
    {
        var text = WebUtility.HtmlDecode(HtmlTags.Replace(html, " "));
        return Regex.Replace(text, "\\s+", " ").Trim();
    }
}
