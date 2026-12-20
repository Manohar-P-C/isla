using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ISLA.Modules.Widgets;

/// <summary>
/// Open-Meteo geocoding and current-weather provider using keyless HTTPS endpoints and explicit failure classification.
/// </summary>
public sealed class OpenMeteoWeatherProvider : IWeatherProvider, IDisposable
{
    private const int MaxResponseBytes = 128 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, CachedGeoPoint> _geocodeCache = new(StringComparer.OrdinalIgnoreCase);

    public OpenMeteoWeatherProvider(TimeProvider? timeProvider = null)
        : this(CreateDefaultHttpClient(), ownsHttpClient: true, timeProvider)
    {
    }

    internal OpenMeteoWeatherProvider(HttpMessageHandler handler, TimeProvider? timeProvider = null)
        : this(new HttpClient(handler, disposeHandler: false) { Timeout = RequestTimeout }, ownsHttpClient: true, timeProvider)
    {
    }

    private OpenMeteoWeatherProvider(HttpClient httpClient, bool ownsHttpClient, TimeProvider? timeProvider)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _ownsHttpClient = ownsHttpClient;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<WeatherFetchResult> FetchCurrentWeatherAsync(string locationQuery, CancellationToken cancellationToken = default)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        if (string.IsNullOrWhiteSpace(locationQuery))
        {
            return Fail(string.Empty, nowUtc, "Enter a city name to fetch weather.");
        }

        string trimmedQuery = locationQuery.Trim();
        if (trimmedQuery.Length > 120)
        {
            trimmedQuery = trimmedQuery[..120];
        }

        try
        {
            CachedGeoPoint? geo = await ResolveLocationAsync(trimmedQuery, cancellationToken).ConfigureAwait(false);
            if (geo is null)
            {
                return Fail(trimmedQuery, nowUtc, string.Create(CultureInfo.InvariantCulture, $"Location '{trimmedQuery}' was not found."));
            }

            Uri forecastUri = new(string.Create(
                CultureInfo.InvariantCulture,
                $"https://api.open-meteo.com/v1/forecast?latitude={geo.Latitude:F4}&longitude={geo.Longitude:F4}&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,wind_speed_10m&wind_speed_unit=kmh"));

            string forecastJson = await GetBoundedStringAsync(forecastUri, cancellationToken).ConfigureAwait(false);
            OpenMeteoForecastResponse? parsed = JsonSerializer.Deserialize(
                forecastJson,
                OpenMeteoJsonContext.Default.OpenMeteoForecastResponse);

            if (parsed?.Current is null)
            {
                return Fail(geo.DisplayName, nowUtc, "Weather service returned an unexpected payload.");
            }

            OpenMeteoCurrentWeather current = parsed.Current;
            string condition = DescribeWmoCode(current.WeatherCode);
            string details = string.Create(
                CultureInfo.InvariantCulture,
                $"Feels {Math.Round(current.ApparentTemperature)}° · Humidity {Math.Clamp((int)Math.Round(current.RelativeHumidity2m), 0, 100)}% · Wind {Math.Round(current.WindSpeed10m)} km/h");

            return new WeatherFetchResult(
                Succeeded: true,
                LocationName: geo.DisplayName,
                TemperatureCelsius: current.Temperature2m,
                ConditionText: condition,
                DetailsText: details,
                FetchedUtc: nowUtc);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Fail(trimmedQuery, nowUtc, "Weather request timed out.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return Fail(trimmedQuery, nowUtc, "Weather provider rate limit reached; try again shortly.");
        }
        catch (HttpRequestException ex)
        {
            return Fail(trimmedQuery, nowUtc, ex.StatusCode is { } code
                ? string.Create(CultureInfo.InvariantCulture, $"Weather service returned HTTP {(int)code}.")
                : "Unable to reach weather service.");
        }
        catch (JsonException)
        {
            return Fail(trimmedQuery, nowUtc, "Weather response could not be parsed.");
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<CachedGeoPoint?> ResolveLocationAsync(string query, CancellationToken cancellationToken)
    {
        if (_geocodeCache.TryGetValue(query, out CachedGeoPoint? cached))
        {
            return cached;
        }

        Uri geoUri = new(string.Create(
            CultureInfo.InvariantCulture,
            $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query)}&count=1&language=en&format=json"));

        string json = await GetBoundedStringAsync(geoUri, cancellationToken).ConfigureAwait(false);
        OpenMeteoGeocodeResponse? response = JsonSerializer.Deserialize(json, OpenMeteoJsonContext.Default.OpenMeteoGeocodeResponse);
        OpenMeteoGeocodeResult? hit = response?.Results is { Count: > 0 } ? response.Results[0] : null;
        if (hit is null || string.IsNullOrWhiteSpace(hit.Name))
        {
            return null;
        }

        string displayName = string.IsNullOrWhiteSpace(hit.CountryCode)
            ? hit.Name.Trim()
            : string.Create(CultureInfo.InvariantCulture, $"{hit.Name.Trim()}, {hit.CountryCode.Trim().ToUpperInvariant()}");

        CachedGeoPoint resolved = new(hit.Latitude, hit.Longitude, displayName);
        _geocodeCache[query] = resolved;
        return resolved;
    }

    private async Task<string> GetBoundedStringAsync(Uri uri, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("ISLA-Desktop/1.0");
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > MaxResponseBytes)
        {
            throw new JsonException("Weather response exceeded safety limit.");
        }

        using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[4096];
        int total = 0;
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxResponseBytes)
            {
                throw new JsonException("Weather response exceeded safety limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static WeatherFetchResult Fail(string location, DateTimeOffset utc, string message) =>
        new(
            Succeeded: false,
            LocationName: location,
            TemperatureCelsius: 0,
            ConditionText: "Unavailable",
            DetailsText: string.Empty,
            FetchedUtc: utc,
            ErrorMessage: message);

    internal static string DescribeWmoCode(int code) =>
        code switch
        {
            0 => "Clear sky",
            1 => "Mostly clear",
            2 => "Partly cloudy",
            3 => "Overcast",
            45 or 48 => "Foggy",
            51 or 53 or 55 or 56 or 57 => "Drizzle",
            61 or 63 or 65 or 66 or 67 => "Rain",
            71 or 73 or 75 or 77 => "Snow",
            80 or 81 or 82 => "Rain showers",
            85 or 86 => "Snow showers",
            95 or 96 or 99 => "Thunderstorm",
            _ => "Weather update",
        };

    private static HttpClient CreateDefaultHttpClient()
    {
        SocketsHttpHandler handler = new()
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = RequestTimeout,
        };
    }

    private sealed record CachedGeoPoint(double Latitude, double Longitude, string DisplayName);
}

internal sealed record OpenMeteoGeocodeResponse(
    [property: JsonPropertyName("results")] IReadOnlyList<OpenMeteoGeocodeResult>? Results);

internal sealed record OpenMeteoGeocodeResult(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("country_code")] string? CountryCode,
    [property: JsonPropertyName("latitude")] double Latitude,
    [property: JsonPropertyName("longitude")] double Longitude);

internal sealed record OpenMeteoForecastResponse(
    [property: JsonPropertyName("current")] OpenMeteoCurrentWeather? Current);

internal sealed record OpenMeteoCurrentWeather(
    [property: JsonPropertyName("temperature_2m")] double Temperature2m,
    [property: JsonPropertyName("relative_humidity_2m")] double RelativeHumidity2m,
    [property: JsonPropertyName("apparent_temperature")] double ApparentTemperature,
    [property: JsonPropertyName("weather_code")] int WeatherCode,
    [property: JsonPropertyName("wind_speed_10m")] double WindSpeed10m);

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(OpenMeteoGeocodeResponse))]
[JsonSerializable(typeof(OpenMeteoForecastResponse))]
internal sealed partial class OpenMeteoJsonContext : JsonSerializerContext;
