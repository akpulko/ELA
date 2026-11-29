using System.Net.Http;
using System.Text.Json;

namespace Ela.Desktop;

internal static class WeatherForecast
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };

    internal static bool IsWeatherRequest(string? request)
    {
        if (string.IsNullOrWhiteSpace(request)) return false;
        if (System.Text.RegularExpressions.Regex.IsMatch(request,
                @"\bwie\s+viel(?:e)?\s+grad\b|\bwie\s+warm\s+ist\s+es\b|\baktuelle?\s+temperatur\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            return true;
        if (
            !System.Text.RegularExpressions.Regex.IsMatch(request,
                @"\b(wetter|temperatur|regnet|regen|schneit|schnee|wettervorhersage)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            return false;

        return System.Text.RegularExpressions.Regex.IsMatch(request,
            @"\b(?:wettervorhersage|wetterbericht|vorhersage|prognose|morgen|heute|übermorgen|aktuell|jetzt|wochenende|regnet\s+es|schneit\s+es|wie\s+(?:wird|ist)\s+(?:das\s+)?wetter|wie\s+sieht\s+(?:das\s+)?wetter\s+aus|wird\s+es\s+(?:heute|morgen|übermorgen))\b|\b(?:wetter|temperatur|regen|schnee)\b.{0,45}\b(?:in|für|bei)\s+(?!(?:der|die|das|dem|den|einem|einer|eines|mir|dir|uns|euch|hier|klima|physik)\b)(?:[\p{L}]{2,}|\d{5})",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    internal static bool IsCurrentRequest(string? request)
    {
        if (!IsWeatherRequest(request)) return false;
        return !System.Text.RegularExpressions.Regex.IsMatch(request ?? string.Empty,
            @"\b(?:morgen|übermorgen|am\s+wochenende|nächste\s+woche|in\s+\d+\s+tagen|heute\s+abend)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    public static async Task<string?> TryAnswerAsync(string request)
    {
        if (!IsWeatherRequest(request)) return null;
        var locationMatch = System.Text.RegularExpressions.Regex.Match(request,
            @"\b(?:in|für|bei)\s+([\p{L}0-9][\p{L}0-9 .'-]{1,55}?)(?=\s+(?:morgen|heute|am\s|für\s|bitte\b)|[,;.!?]|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!locationMatch.Success) return "Für welchen Ort soll ich die Wettervorhersage abrufen? Nenne bitte Stadt oder Postleitzahl.";
        var location = locationMatch.Groups[1].Value.Trim();

        var geoUrl = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=de&countryCode=DE&name=" + Uri.EscapeDataString(location);
        using var geoResponse = await Client.GetAsync(geoUrl);
        geoResponse.EnsureSuccessStatusCode();
        using var geoDoc = JsonDocument.Parse(await geoResponse.Content.ReadAsStringAsync());
        if ((!geoDoc.RootElement.TryGetProperty("results", out var locations) || locations.GetArrayLength() == 0) &&
            System.Text.RegularExpressions.Regex.IsMatch(location, @"\b\d{5}\b"))
        {
            var nameOnly = System.Text.RegularExpressions.Regex.Replace(location, @"\b\d{5}\b", "").Trim();
            var retryUrl = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=de&countryCode=DE&name=" + Uri.EscapeDataString(nameOnly);
            using var retryResponse = await Client.GetAsync(retryUrl);
            retryResponse.EnsureSuccessStatusCode();
            using var retryDoc = JsonDocument.Parse(await retryResponse.Content.ReadAsStringAsync());
            geoDoc.Dispose();
            if (!retryDoc.RootElement.TryGetProperty("results", out locations) || locations.GetArrayLength() == 0)
                return $"Ich konnte den Ort „{location}“ nicht eindeutig finden. Bitte nenne eine Stadt oder Postleitzahl in Deutschland.";
            var match = retryDoc.RootElement.GetProperty("results")[0];
            return await GetWeatherAsync(match, nameOnly, request);
        }
        if (!geoDoc.RootElement.TryGetProperty("results", out locations) || locations.GetArrayLength() == 0)
            return $"Ich konnte den Ort „{location}“ nicht eindeutig finden. Bitte nenne eine Stadt oder Postleitzahl in Deutschland.";

        return await GetWeatherAsync(locations[0], location, request);
    }

    private static Task<string> GetWeatherAsync(JsonElement place, string location, string request) =>
        IsCurrentRequest(request) ? GetCurrentAsync(place, location) : GetForecastAsync(place, location, request);

    private static async Task<string> GetCurrentAsync(JsonElement place, string location)
    {
        var name = place.GetProperty("name").GetString() ?? location;
        var latitude = place.GetProperty("latitude").GetDouble();
        var longitude = place.GetProperty("longitude").GetDouble();
        var timezone = place.TryGetProperty("timezone", out var tz) ? tz.GetString() ?? "Europe/Berlin" : "Europe/Berlin";
        var url = $"https://api.open-meteo.com/v1/forecast?latitude={latitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}&longitude={longitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code&timezone={Uri.EscapeDataString(timezone)}";
        using var response = await Client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var current = document.RootElement.GetProperty("current");
        var temperature = current.GetProperty("temperature_2m").GetDouble();
        var feelsLike = current.GetProperty("apparent_temperature").GetDouble();
        var humidity = current.GetProperty("relative_humidity_2m").GetInt32();
        var code = current.GetProperty("weather_code").GetInt32();
        var timeText = current.GetProperty("time").GetString();
        var time = DateTime.TryParse(timeText, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeLocal, out var parsedTime)
            ? parsedTime.ToString("HH:mm")
            : "unbekannter Uhrzeit";
        return $"In {name} sind es aktuell {temperature:0.#} °C. Es ist {DescribeCode(code)}; gefühlt {feelsLike:0.#} °C bei {humidity} % Luftfeuchtigkeit. Stand: {time} Uhr. Quelle: Open-Meteo.";
    }

    private static async Task<string> GetForecastAsync(JsonElement place, string location, string request)
    {
        var name = place.GetProperty("name").GetString() ?? location;
        var latitude = place.GetProperty("latitude").GetDouble();
        var longitude = place.GetProperty("longitude").GetDouble();
        var timezone = place.TryGetProperty("timezone", out var tz) ? tz.GetString() ?? "Europe/Berlin" : "Europe/Berlin";
        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(timezone)).Date);
        var offset = System.Text.RegularExpressions.Regex.IsMatch(request, @"\bübermorgen\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? 2
            : System.Text.RegularExpressions.Regex.IsMatch(request, @"\bheute\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? 0
            : 1;
        var targetDate = localToday.AddDays(offset);
        var forecastUrl = $"https://api.open-meteo.com/v1/forecast?latitude={latitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}&longitude={longitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&forecast_days=3&timezone={Uri.EscapeDataString(timezone)}";
        using var forecastResponse = await Client.GetAsync(forecastUrl);
        forecastResponse.EnsureSuccessStatusCode();
        using var forecastDoc = JsonDocument.Parse(await forecastResponse.Content.ReadAsStringAsync());
        var daily = forecastDoc.RootElement.GetProperty("daily");
        var dates = daily.GetProperty("time");
        var index = Enumerable.Range(0, dates.GetArrayLength()).FirstOrDefault(i => dates[i].GetString() == targetDate.ToString("yyyy-MM-dd"), -1);
        if (index < 0) return $"Für {name} ist die Vorhersage für morgen, {targetDate:dd.MM.yyyy}, derzeit nicht verfügbar.";
        var low = daily.GetProperty("temperature_2m_min")[index].GetDouble();
        var high = daily.GetProperty("temperature_2m_max")[index].GetDouble();
        var probability = daily.GetProperty("precipitation_probability_max")[index].GetInt32();
        var code = daily.GetProperty("weather_code")[index].GetInt32();
        var summary = DescribeCode(code);
        var dayLabel = offset switch { 0 => "Heute", 2 => "Übermorgen", _ => "Morgen" };
        return $"{dayLabel}, am {targetDate:dd.MM.yyyy}, wird es in {name} voraussichtlich {summary}. Die Temperatur liegt etwa zwischen {low:0} und {high:0} °C; die Niederschlagswahrscheinlichkeit beträgt bis zu {probability} %. Quelle: Open-Meteo.";
    }

    private static string DescribeCode(int code) => code switch
    {
        0 => "klar und sonnig", 1 => "überwiegend sonnig", 2 => "wechselnd bewölkt", 3 => "bewölkt",
        45 or 48 => "neblig", 51 or 53 or 55 => "Nieselregen", 56 or 57 => "gefrierender Nieselregen",
        61 or 63 or 65 => "Regen", 66 or 67 => "gefrierender Regen", 71 or 73 or 75 => "Schnee",
        77 => "Schneegriesel", 80 or 81 or 82 => "Regenschauer", 85 or 86 => "Schneeschauer",
        95 => "Gewitter", 96 or 99 => "Gewitter mit Hagel", _ => "wechselhaft"
    };
}
