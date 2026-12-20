using ISLA.Core.Modules;
using ISLA.Modules.Widgets;
using ISLA.Storage;
using ISLA.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class WidgetsTimeAndProductivityTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteWidgetsStore _store;

    public WidgetsTimeAndProductivityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"isla-widgets-test-{Guid.NewGuid():N}");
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
    public async Task WorldClocksHandleDstSpringForwardAndFallBackTransitionsAccurately()
    {
        // Just before US East spring-forward (2026-03-08 06:59 UTC = 01:59 EST UTC-05:00)
        DateTimeOffset beforeSpring = new(2026, 3, 8, 6, 59, 0, TimeSpan.Zero);
        StubTimeProvider time = new(beforeSpring);
        TimeZoneInfo nyZone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        using WidgetsModule module = new(
            _store,
            new FakeCalendarBackend(),
            new FakeWeatherProvider(),
            new FakePowerService(),
            time,
            nyZone);

        await module.InitializeAsync(new StubModuleContext());
        await module.HandleActionAsync("clock-add:NYC|America/New_York");
        await module.HandleActionAsync("clock-add:India|Asia/Kolkata");
        await module.HandleActionAsync("clock-add:Bad|Not/ARealZone");

        WidgetsViewPayload beforePayload = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Equal("01:59", beforePayload.LocalTimeText);
        Assert.Equal("01:59", beforePayload.WorldClocks[0].FormattedTime);
        Assert.Equal("UTC-05:00", beforePayload.WorldClocks[0].OffsetText);
        Assert.False(beforePayload.WorldClocks[0].IsDaylightSaving);
        Assert.Equal("UTC+05:30", beforePayload.WorldClocks[1].OffsetText);
        Assert.Equal(2, beforePayload.WorldClocks.Count); // Invalid timezone cleanly rejected

        // Advance 2 minutes across DST spring-forward -> jumps straight to 03:01 EDT (UTC-04:00)
        time.Advance(TimeSpan.FromMinutes(2));
        await module.HandleActionAsync(WidgetsModule.RefreshActionId);
        WidgetsViewPayload afterSpring = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Equal("03:01", afterSpring.LocalTimeText);
        Assert.Equal("UTC-04:00", afterSpring.WorldClocks[0].OffsetText);
        Assert.True(afterSpring.WorldClocks[0].IsDaylightSaving);

        // Toggle 12-hour clock + seconds and check Fall Back (2026-11-01 06:15 UTC = 01:15 EST UTC-05:00)
        time.SetUtcNow(new DateTimeOffset(2026, 11, 1, 6, 15, 30, TimeSpan.Zero));
        await module.HandleActionAsync(WidgetsModule.Toggle24HourActionId);
        await module.HandleActionAsync(WidgetsModule.ToggleSecondsActionId);
        WidgetsViewPayload fallBack = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Equal("1:15:30 AM", fallBack.WorldClocks[0].FormattedTime);
        Assert.Equal("UTC-05:00", fallBack.WorldClocks[0].OffsetText);
        Assert.False(fallBack.WorldClocks[0].IsDaylightSaving);
    }

    [Fact]
    public async Task TimerAndStopwatchTrackMonotonicElapsedAndEmitCompletionAlert()
    {
        StubTimeProvider time = new(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
        StubModuleContext context = new();
        List<AppNotificationEvent> emitted = [];
        using IDisposable sub = context.EventBus.Subscribe<AppNotificationEvent>((evt, _) =>
        {
            emitted.Add(evt);
            return Task.CompletedTask;
        });

        using WidgetsModule module = new(
            _store,
            new FakeCalendarBackend(),
            new FakeWeatherProvider(),
            new FakePowerService(),
            time);
        await module.InitializeAsync(context);

        await module.HandleActionAsync("timer-start:120");
        time.Advance(TimeSpan.FromSeconds(45));
        await module.HandleActionAsync("timer-adjust:+60");
        WidgetsViewPayload mid = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel);
        Assert.True(mid.Timer.IsRunning);
        Assert.Equal(TimeSpan.FromSeconds(135), mid.Timer.Remaining);
        Assert.Contains("Timer", module.GetSnapshot().CompactText, StringComparison.Ordinal);

        // Pause for 5 minutes -> remaining does NOT drain while paused
        await module.HandleActionAsync(WidgetsModule.TimerToggleActionId);
        time.Advance(TimeSpan.FromMinutes(5));
        await module.HandleActionAsync(WidgetsModule.TimerToggleActionId);
        Assert.Equal(TimeSpan.FromSeconds(135), Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Timer.Remaining);

        // Advance past end -> completes and publishes EventBus notification once
        time.Advance(TimeSpan.FromSeconds(140));
        await module.HandleActionAsync("tab:timer");
        WidgetsViewPayload done = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel);
        Assert.False(done.Timer.IsRunning);
        Assert.True(done.Timer.IsCompleted);
        Assert.Equal(TimeSpan.Zero, done.Timer.Remaining);
        AppNotificationEvent timerNote = Assert.Single(emitted);
        Assert.Equal("Timer", timerNote.Category);

        // Stopwatch laps + pause + reset
        await module.HandleActionAsync(WidgetsModule.StopwatchToggleActionId);
        time.Advance(TimeSpan.FromSeconds(12));
        await module.HandleActionAsync(WidgetsModule.StopwatchLapActionId);
        time.Advance(TimeSpan.FromSeconds(8));
        await module.HandleActionAsync(WidgetsModule.StopwatchLapActionId);
        await module.HandleActionAsync(WidgetsModule.StopwatchToggleActionId);

        StopwatchStateSummary sw = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Stopwatch;
        Assert.False(sw.IsRunning);
        Assert.Equal(TimeSpan.FromSeconds(20), sw.Elapsed);
        Assert.Equal(2, sw.Laps.Count);
        Assert.Equal(TimeSpan.FromSeconds(20), sw.Laps[0]);
        Assert.Equal(TimeSpan.FromSeconds(12), sw.Laps[1]);
    }

    [Fact]
    public async Task RemindersTodosAndCalendarIntegratePersistAndNotifySafely()
    {
        StubTimeProvider time = new(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
        StubModuleContext context = new();
        List<AppNotificationEvent> emitted = [];
        using IDisposable sub = context.EventBus.Subscribe<AppNotificationEvent>((evt, _) =>
        {
            emitted.Add(evt);
            return Task.CompletedTask;
        });

        FakeCalendarBackend calendar = new()
        {
            Result = new CalendarReadResult(
                true,
                false,
                null,
                [new CalendarEventSummary("c1", "Design Sync", time.GetUtcNow().AddHours(1), time.GetUtcNow().AddHours(2), false, "Windows Calendar", "Teams")]),
        };

        using (WidgetsModule module = new(_store, calendar, new FakeWeatherProvider(), new FakePowerService(), time))
        {
            await module.InitializeAsync(context);
            await module.HandleActionAsync("todo-add:Ship Milestone 6");
            await module.HandleActionAsync("todo-add:Update screenshots");
            string firstTodoId = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Todos[0].Id;
            await module.HandleActionAsync($"todo-toggle:{firstTodoId}");
            await module.HandleActionAsync(WidgetsModule.TodoClearDoneActionId);
            Assert.Single(Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Todos);

            await module.HandleActionAsync("reminder-add:Standup Check|+10");
            Assert.Empty(emitted);

            time.Advance(TimeSpan.FromMinutes(10));
            await module.HandleActionAsync("tab:tasks");

            AppNotificationEvent remEvt = Assert.Single(emitted);
            Assert.Equal("Standup Check", remEvt.Body);

            // Snooze clears Notified flag so re-trigger fires 5m later cleanly
            string remId = Assert.IsType<WidgetsViewPayload>(module.GetSnapshot().DetailModel).Reminders[0].Id;
            await module.HandleActionAsync($"reminder-snooze:{remId}|5");
            time.Advance(TimeSpan.FromMinutes(5));
            await module.HandleActionAsync(WidgetsModule.RefreshActionId);
            Assert.Equal(2, emitted.Count);
        }

        // Verify SQLite survival across module restart
        using WidgetsModule restarted = new(_store, calendar, new FakeWeatherProvider(), new FakePowerService(), time);
        await restarted.InitializeAsync(context);
        WidgetsViewPayload reloaded = Assert.IsType<WidgetsViewPayload>(restarted.GetSnapshot().DetailModel);
        Assert.Single(reloaded.Todos);
        Assert.Single(reloaded.Reminders);
        Assert.Single(reloaded.CalendarEvents);
    }

    private sealed class StubTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public StubTimeProvider(DateTimeOffset initialUtc) => _utcNow = initialUtc;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void SetUtcNow(DateTimeOffset value) => _utcNow = value;

        public void Advance(TimeSpan delta) => _utcNow += delta;
    }

    private sealed class FakeCalendarBackend : ICalendarBackend
    {
        public CalendarReadResult Result { get; set; } = new(false, true, "Permission required", []);

        public Task<CalendarReadResult> ReadUpcomingEventsAsync(DateTimeOffset fromUtc, TimeSpan range, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }

    private sealed class FakeWeatherProvider : IWeatherProvider
    {
        public Task<WeatherFetchResult> FetchCurrentWeatherAsync(string locationQuery, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WeatherFetchResult(true, locationQuery, 20.0, "Clear", "Humidity 50%", DateTimeOffset.UtcNow));
    }

    private sealed class FakePowerService : ISystemPowerBatteryService
    {
        public Task<DevicePowerSummary> ReadPowerStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DevicePowerSummary(false, true, null, "AC Power", null, false, []));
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
