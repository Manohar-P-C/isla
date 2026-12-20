using System.Net;
using System.Text;
using ISLA.Core.Modules;
using ISLA.Modules.Widgets;
using ISLA.Storage;
using ISLA.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class WidgetsWeatherAndPowerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteWidgetsStore _store;

    public WidgetsWeatherAndPowerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"isla-weather-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        StorageOptions options = new(Path.Combine(_tempDir, "isla.db"));
        new SqliteStorageInitializer(options).InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
        _store = new SqliteWidgetsStore(options);
    }

    public void Dispose()
    {
        _store.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task OpenMeteoProviderFetchesForecastCachesGeocodeAndConvertsUnits()
    {
        FakeWeatherHandler handler = new();
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        using OpenMeteoWeatherProvider provider = new(handler, time);
        StubModuleContext context = new();

        using WidgetsModule module = new(_store, new FakeCalendarBackend(), provider, new FakePowerService(), time);
        await module.InitializeAsync(context);

        // Unconfigured city makes zero external requests
        Assert.Equal(0, handler.TotalRequests);
        WeatherSummary unconfigured = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Weather;
        Assert.False(unconfigured.IsConfigured);

        await module.HandleActionAsync("weather-city:Seattle");
        WidgetsViewPayload loaded = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel);
        Assert.True(loaded.Weather.IsConfigured);
        Assert.Equal("Seattle, US", loaded.Weather.LocationName);
        Assert.Equal("20°C", loaded.Weather.TemperatureText);
        Assert.Equal("Rain showers", loaded.Weather.ConditionText);
        Assert.False(loaded.Weather.IsStaleCache);
        Assert.Null(loaded.Weather.ErrorMessage);
        Assert.Equal(1, handler.GeocodeRequests);
        Assert.Equal(1, handler.ForecastRequests);

        // Toggle Fahrenheit cleanly without extra network call (20.4°C -> 68.72°F -> 69°F)
        await module.HandleActionAsync(WidgetsModule.WeatherToggleUnitActionId);
        WeatherSummary fahrenheit = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Weather;
        Assert.Equal("69°F", fahrenheit.TemperatureText);
        Assert.True(fahrenheit.UseFahrenheit);
        Assert.Equal(1, handler.ForecastRequests);

        // Second forced refresh reuses cached geocode coordinates
        await module.HandleActionAsync(WidgetsModule.WeatherRefreshActionId);
        Assert.Equal(1, handler.GeocodeRequests);
        Assert.Equal(2, handler.ForecastRequests);
    }

    [Fact]
    public async Task WeatherFailureModesPreserveCachedReadingAndSurfaceActionableErrors()
    {
        FakeWeatherHandler handler = new();
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        using OpenMeteoWeatherProvider provider = new(handler, time);
        using WidgetsModule module = new(_store, new FakeCalendarBackend(), provider, new FakePowerService(), time);

        await module.InitializeAsync(new StubModuleContext());
        await module.HandleActionAsync("weather-city:Tokyo");
        Assert.Equal("20°C", Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Weather.TemperatureText);

        // Simulate 429 rate limit -> preserves stale temperature and marks IsStaleCache
        handler.ForecastFailureMode = ForecastFailureMode.RateLimit;
        await module.HandleActionAsync(WidgetsModule.WeatherRefreshActionId);
        WeatherSummary stale = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Weather;
        Assert.True(stale.IsStaleCache);
        Assert.Equal("20°C", stale.TemperatureText);
        Assert.Contains("rate limit", stale.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // Simulate corrupt JSON -> keeps cached temperature cleanly
        handler.ForecastFailureMode = ForecastFailureMode.MalformedJson;
        await module.HandleActionAsync(WidgetsModule.WeatherRefreshActionId);
        WeatherSummary corrupt = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Weather;
        Assert.True(corrupt.IsStaleCache);
        Assert.Contains("parsed", corrupt.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // Simulate timeout -> keeps cached temperature cleanly
        handler.ForecastFailureMode = ForecastFailureMode.Timeout;
        await module.HandleActionAsync(WidgetsModule.WeatherRefreshActionId);
        WeatherSummary timedOut = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Weather;
        Assert.Contains("timed out", timedOut.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // Recover smoothly
        handler.ForecastFailureMode = ForecastFailureMode.None;
        await module.HandleActionAsync(WidgetsModule.WeatherRefreshActionId);
        WeatherSummary recovered = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Weather;
        Assert.False(recovered.IsStaleCache);
        Assert.Null(recovered.ErrorMessage);
    }

    [Fact]
    public async Task PowerIndicatorsAndPerWidgetVisibilityPersistAcrossRestarts()
    {
        FakePowerService power = new()
        {
            Summary = new DevicePowerSummary(
                HasBattery: true,
                IsOnAcPower: false,
                ChargePercent: 64,
                StatusText: "On battery · 64%",
                TimeRemainingText: "3h 10m left",
                IsBatterySaverOn: false,
                Peripherals: [new PeripheralPowerSummary("Keychron K8", "Bluetooth / AEP", 90, "90%")]),
        };

        StubModuleContext context = new();
        using (WidgetsModule module = new(_store, new FakeCalendarBackend(), new FakeWeatherProvider(), power))
        {
            await module.InitializeAsync(context);
            await module.HandleActionAsync("toggle-widget:weather");
            await module.HandleActionAsync("toggle-widget:power");

            WidgetsViewPayload payload = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel);
            Assert.False(payload.Visibility.Weather);
            Assert.False(payload.Visibility.Power);
            Assert.Equal(64, payload.Power.ChargePercent);
            Assert.Single(payload.Power.Peripherals);
        }

        using WidgetsModule restarted = new(_store, new FakeCalendarBackend(), new FakeWeatherProvider(), power);
        await restarted.InitializeAsync(context);
        WidgetsViewPayload reloaded = Assert.IsType<WidgetsViewPayload>(restarted.GetSnapshot().DetailModel);
        Assert.False(reloaded.Visibility.Weather);
        Assert.False(reloaded.Visibility.Power);
        Assert.True(reloaded.Visibility.Clock);
    }

    private enum ForecastFailureMode
    {
        None,
        RateLimit,
        MalformedJson,
        Timeout,
    }

    private sealed class FakeWeatherHandler : HttpMessageHandler
    {
        public int GeocodeRequests { get; private set; }

        public int ForecastRequests { get; private set; }

        public int TotalRequests => GeocodeRequests + ForecastRequests;

        public ForecastFailureMode ForecastFailureMode { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.ToString() ?? string.Empty;
            if (url.Contains("geocoding-api.open-meteo.com", StringComparison.OrdinalIgnoreCase))
            {
                GeocodeRequests++;
                string json = """{"results":[{"name":"Seattle","country_code":"US","latitude":47.6062,"longitude":-122.3321}]}""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                });
            }

            ForecastRequests++;
            return ForecastFailureMode switch
            {
                ForecastFailureMode.RateLimit => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)),
                ForecastFailureMode.MalformedJson => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{not-json", Encoding.UTF8, "application/json"),
                }),
                ForecastFailureMode.Timeout => Task.FromException<HttpResponseMessage>(new TaskCanceledException("Simulated timeout")),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"current":{"temperature_2m":20.4,"relative_humidity_2m":62,"apparent_temperature":19.8,"weather_code":80,"wind_speed_10m":14.2}}""",
                        Encoding.UTF8,
                        "application/json"),
                }),
            };
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class FakeCalendarBackend : ICalendarBackend
    {
        public Task<CalendarReadResult> ReadUpcomingEventsAsync(DateTimeOffset fromUtc, TimeSpan range, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CalendarReadResult(true, false, null, []));
    }

    private sealed class FakeWeatherProvider : IWeatherProvider
    {
        public Task<WeatherFetchResult> FetchCurrentWeatherAsync(string locationQuery, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WeatherFetchResult(true, locationQuery, 20.0, "Clear", "Details", DateTimeOffset.UtcNow));
    }

    private sealed class FakePowerService : ISystemPowerBatteryService
    {
        public DevicePowerSummary Summary { get; set; } = new(false, true, null, "AC Power · Desktop", null, false, []);

        public Task<DevicePowerSummary> ReadPowerStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(Summary);
    }

    private sealed class StubModuleContext : IModuleContext
    {
        private string _settingsJson = "{}";

        public string ModuleId => WidgetsModule.ModuleId;

        public IIslaEventBus EventBus { get; } = new InMemoryIslaEventBus(NullLogger<InMemoryIslaEventBus>.Instance);

        public IModuleSettingsStore SettingsStore { get; } = new InMemoryModuleSettingsStore();

        public ILogger Logger => NullLogger.Instance;

        public Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModuleSettingsRecord(ModuleId, true, 40, _settingsJson));

        public Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default)
        {
            _settingsJson = settingsJson;
            return Task.CompletedTask;
        }

        public void PublishState(ModulePresentationSnapshot snapshot)
        {
        }
    }
}
