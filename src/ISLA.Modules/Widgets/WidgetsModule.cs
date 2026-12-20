using System.Globalization;
using ISLA.Core.Modules;
using ISLA.Windows;
using Microsoft.Extensions.Logging;

namespace ISLA.Modules.Widgets;

/// <summary>
/// ISLA Widgets module integrating local &amp; world clocks (DST-aware), countdown timer &amp; stopwatch,
/// Windows/local calendar &amp; reminders, to-do list, weather provider with cache fallback, and battery/device indicators.
/// </summary>
public sealed partial class WidgetsModule : IIslaModule, IDisposable
{
    public const string ModuleId = "isla.widgets";

    public const string RefreshActionId = "refresh";
    public const string Toggle24HourActionId = "toggle-24h";
    public const string ToggleSecondsActionId = "toggle-seconds";
    public const string TimerToggleActionId = "timer-toggle";
    public const string TimerResetActionId = "timer-reset";
    public const string StopwatchToggleActionId = "stopwatch-toggle";
    public const string StopwatchLapActionId = "stopwatch-lap";
    public const string StopwatchResetActionId = "stopwatch-reset";
    public const string TodoClearDoneActionId = "todo-clear-done";
    public const string WeatherRefreshActionId = "weather-refresh";
    public const string WeatherToggleUnitActionId = "weather-toggle-unit";

    public const string TabActionPrefix = "tab:";
    public const string ClockAddPrefix = "clock-add:";
    public const string ClockRemovePrefix = "clock-remove:";
    public const string TimerStartPrefix = "timer-start:";
    public const string TimerAdjustPrefix = "timer-adjust:";
    public const string TodoAddPrefix = "todo-add:";
    public const string TodoTogglePrefix = "todo-toggle:";
    public const string TodoPinPrefix = "todo-pin:";
    public const string TodoDeletePrefix = "todo-delete:";
    public const string ReminderAddPrefix = "reminder-add:";
    public const string ReminderCompletePrefix = "reminder-complete:";
    public const string ReminderSnoozePrefix = "reminder-snooze:";
    public const string ReminderDeletePrefix = "reminder-delete:";
    public const string ToggleWidgetPrefix = "toggle-widget:";
    public const string WeatherCityPrefix = "weather-city:";

    private static readonly TimeSpan WeatherRefreshThrottle = TimeSpan.FromMinutes(15);

    private readonly IWidgetsStore _store;
    private readonly ICalendarBackend _calendarBackend;
    private readonly IWeatherProvider _weatherProvider;
    private readonly ISystemPowerBatteryService _powerService;
    private readonly TimeProvider _timeProvider;
    private readonly TimeZoneInfo _localTimeZone;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IModuleContext? _context;
    private WidgetSettingsModel _settings = new WidgetSettingsModel().Normalize();
    private List<WorldClockStoredItem> _worldClocks = [];
    private List<TodoStoredItem> _todos = [];
    private List<ReminderStoredItem> _reminders = [];
    private CalendarReadResult _calendarState = new(false, false, "Not loaded yet.", []);
    private DevicePowerSummary _powerSummary = new(false, true, null, "Checking power status...", null, false, []);

    // Timer state tracked deterministically against _timeProvider UTC timestamps.
    private TimeSpan _timerInitialDuration = TimeSpan.FromMinutes(5);
    private TimeSpan _timerRemainingBase = TimeSpan.FromMinutes(5);
    private DateTimeOffset? _timerStartedUtc;
    private bool _timerIsRunning;
    private bool _timerIsCompleted;
    private string? _timerLabel;

    // Stopwatch state tracked deterministically against _timeProvider UTC timestamps.
    private TimeSpan _stopwatchElapsedBase = TimeSpan.Zero;
    private DateTimeOffset? _stopwatchStartedUtc;
    private bool _stopwatchIsRunning;
    private readonly List<TimeSpan> _stopwatchLaps = [];

    // Weather cache state.
    private WeatherFetchResult? _cachedWeather;
    private bool _weatherLoading;
    private string? _weatherError;
    private DateTimeOffset _lastWeatherAttemptUtc = DateTimeOffset.MinValue;

    private CancellationTokenSource? _tickCts;
    private bool _isActivated;
    private ModulePresentationSnapshot _snapshot;
    private bool _disposed;

    public WidgetsModule(
        IWidgetsStore store,
        ICalendarBackend calendarBackend,
        IWeatherProvider weatherProvider,
        ISystemPowerBatteryService powerService,
        TimeProvider? timeProvider = null,
        TimeZoneInfo? localTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(calendarBackend);
        ArgumentNullException.ThrowIfNull(weatherProvider);
        ArgumentNullException.ThrowIfNull(powerService);

        _store = store;
        _calendarBackend = calendarBackend;
        _weatherProvider = weatherProvider;
        _powerService = powerService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;

        Descriptor = new ModuleDescriptor(
            Id: ModuleId,
            DisplayName: "Widgets",
            Description: "Clock, world clocks, timer/stopwatch, calendar, reminders, to-do, weather, and device power.",
            Glyph: "Widgets",
            DefaultOrder: 40,
            EnabledByDefault: true);

        _snapshot = BuildSnapshot();
    }

    public ModuleDescriptor Descriptor { get; }

    public async Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _context = context;
            ModuleSettingsRecord settingsRecord = await context.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
            _settings = WidgetSettingsModel.Parse(settingsRecord.SettingsJson);

            await ReloadStoreLockedAsync(cancellationToken).ConfigureAwait(false);
            await CheckDueRemindersLockedAsync(cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }

        await RefreshExternalFeedsAsync(forceWeather: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _isActivated = true;
            await CheckDueRemindersLockedAsync(cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
            EnsureTickLoopLocked();
        }
        finally
        {
            _gate.Release();
        }

        await RefreshExternalFeedsAsync(forceWeather: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeactivateAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _isActivated = false;
            EnsureTickLoopLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task HandleActionAsync(string actionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        if (string.Equals(actionId, RefreshActionId, StringComparison.OrdinalIgnoreCase))
        {
            await RefreshAllAsync(forceWeather: true, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(actionId, WeatherRefreshActionId, StringComparison.OrdinalIgnoreCase))
        {
            await RefreshWeatherOnlyAsync(force: true, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        bool triggerWeatherRefresh = false;
        try
        {
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();

            if (actionId.StartsWith(TabActionPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string nextTab = actionId[TabActionPrefix.Length..].Trim();
                _settings = (_settings with { ActiveTab = nextTab }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, Toggle24HourActionId, StringComparison.OrdinalIgnoreCase))
            {
                _settings = (_settings with { Use24HourClock = !_settings.Use24HourClock }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, ToggleSecondsActionId, StringComparison.OrdinalIgnoreCase))
            {
                _settings = (_settings with { ShowSeconds = !_settings.ShowSeconds }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(ClockAddPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await AddWorldClockLockedAsync(actionId[ClockAddPrefix.Length..], nowUtc, cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(ClockRemovePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[ClockRemovePrefix.Length..].Trim();
                if (!string.IsNullOrEmpty(id))
                {
                    await _store.DeleteWorldClockAsync(id, cancellationToken).ConfigureAwait(false);
                    _worldClocks = [.. await _store.LoadWorldClocksAsync(cancellationToken).ConfigureAwait(false)];
                }
            }
            else if (actionId.StartsWith(TimerStartPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string rawTimerSpec = actionId[TimerStartPrefix.Length..].Trim();
                int pipeIdx = rawTimerSpec.IndexOf('|', StringComparison.Ordinal);
                string rawSec = pipeIdx > 0 ? rawTimerSpec[..pipeIdx].Trim() : rawTimerSpec;
                string? label = pipeIdx > 0 && pipeIdx < rawTimerSpec.Length - 1 ? rawTimerSpec[(pipeIdx + 1)..].Trim() : null;
                if (int.TryParse(rawSec, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds) && seconds > 0)
                {
                    TimeSpan duration = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 86_400));
                    _timerInitialDuration = duration;
                    _timerRemainingBase = duration;
                    _timerStartedUtc = nowUtc;
                    _timerIsRunning = true;
                    _timerIsCompleted = false;
                    _timerLabel = string.IsNullOrWhiteSpace(label) ? null : label;
                    _settings = (_settings with { ActiveTab = "timer" }).Normalize();
                    await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(TimerAdjustPrefix, StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(actionId[TimerAdjustPrefix.Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int deltaSec))
            {
                TimeSpan currentRemaining = ComputeEffectiveTimerRemaining(nowUtc);
                TimeSpan adjusted = TimeSpan.FromSeconds(Math.Clamp(currentRemaining.TotalSeconds + deltaSec, 1, 86_400));
                _timerRemainingBase = adjusted;
                _timerInitialDuration = adjusted > _timerInitialDuration ? adjusted : _timerInitialDuration;
                _timerStartedUtc = _timerIsRunning ? nowUtc : null;
                _timerIsCompleted = false;
            }
            else if (string.Equals(actionId, TimerToggleActionId, StringComparison.OrdinalIgnoreCase))
            {
                ToggleTimerLocked(nowUtc);
            }
            else if (string.Equals(actionId, TimerResetActionId, StringComparison.OrdinalIgnoreCase))
            {
                _timerIsRunning = false;
                _timerStartedUtc = null;
                _timerIsCompleted = false;
                _timerRemainingBase = _timerInitialDuration;
            }
            else if (string.Equals(actionId, StopwatchToggleActionId, StringComparison.OrdinalIgnoreCase))
            {
                ToggleStopwatchLocked(nowUtc);
            }
            else if (string.Equals(actionId, StopwatchLapActionId, StringComparison.OrdinalIgnoreCase))
            {
                TimeSpan elapsed = ComputeEffectiveStopwatchElapsed(nowUtc);
                if (elapsed > TimeSpan.Zero || _stopwatchIsRunning)
                {
                    _stopwatchLaps.Insert(0, elapsed);
                    if (_stopwatchLaps.Count > 20)
                    {
                        _stopwatchLaps.RemoveAt(_stopwatchLaps.Count - 1);
                    }
                }
            }
            else if (string.Equals(actionId, StopwatchResetActionId, StringComparison.OrdinalIgnoreCase))
            {
                _stopwatchIsRunning = false;
                _stopwatchStartedUtc = null;
                _stopwatchElapsedBase = TimeSpan.Zero;
                _stopwatchLaps.Clear();
            }
            else if (actionId.StartsWith(TodoAddPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string title = actionId[TodoAddPrefix.Length..].Trim();
                if (!string.IsNullOrEmpty(title))
                {
                    TodoStoredItem item = new(
                        Id: Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
                        Title: title.Length > 200 ? title[..200] : title,
                        IsCompleted: false,
                        IsPinned: false,
                        DueUtc: null,
                        CreatedUtc: nowUtc);
                    await _store.UpsertTodoAsync(item, cancellationToken).ConfigureAwait(false);
                    _todos = [.. await _store.LoadTodosAsync(cancellationToken).ConfigureAwait(false)];
                }
            }
            else if (actionId.StartsWith(TodoTogglePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[TodoTogglePrefix.Length..].Trim();
                TodoStoredItem? existing = _todos.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));
                if (existing is not null)
                {
                    await _store.UpsertTodoAsync(existing with { IsCompleted = !existing.IsCompleted }, cancellationToken).ConfigureAwait(false);
                    _todos = [.. await _store.LoadTodosAsync(cancellationToken).ConfigureAwait(false)];
                }
            }
            else if (actionId.StartsWith(TodoPinPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[TodoPinPrefix.Length..].Trim();
                TodoStoredItem? existing = _todos.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));
                if (existing is not null)
                {
                    await _store.UpsertTodoAsync(existing with { IsPinned = !existing.IsPinned }, cancellationToken).ConfigureAwait(false);
                    _todos = [.. await _store.LoadTodosAsync(cancellationToken).ConfigureAwait(false)];
                }
            }
            else if (actionId.StartsWith(TodoDeletePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[TodoDeletePrefix.Length..].Trim();
                if (!string.IsNullOrEmpty(id))
                {
                    await _store.DeleteTodoAsync(id, cancellationToken).ConfigureAwait(false);
                    _todos = [.. await _store.LoadTodosAsync(cancellationToken).ConfigureAwait(false)];
                }
            }
            else if (string.Equals(actionId, TodoClearDoneActionId, StringComparison.OrdinalIgnoreCase))
            {
                await _store.ClearCompletedTodosAsync(cancellationToken).ConfigureAwait(false);
                _todos = [.. await _store.LoadTodosAsync(cancellationToken).ConfigureAwait(false)];
            }
            else if (actionId.StartsWith(ReminderAddPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await AddReminderLockedAsync(actionId[ReminderAddPrefix.Length..], nowUtc, cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(ReminderCompletePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[ReminderCompletePrefix.Length..].Trim();
                ReminderStoredItem? existing = _reminders.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));
                if (existing is not null)
                {
                    await _store.UpsertReminderAsync(existing with { IsCompleted = true }, cancellationToken).ConfigureAwait(false);
                    _reminders = [.. await _store.LoadRemindersAsync(cancellationToken).ConfigureAwait(false)];
                }
            }
            else if (actionId.StartsWith(ReminderSnoozePrefix, StringComparison.OrdinalIgnoreCase))
            {
                await SnoozeReminderLockedAsync(actionId[ReminderSnoozePrefix.Length..], nowUtc, cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(ReminderDeletePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[ReminderDeletePrefix.Length..].Trim();
                if (!string.IsNullOrEmpty(id))
                {
                    await _store.DeleteReminderAsync(id, cancellationToken).ConfigureAwait(false);
                    _reminders = [.. await _store.LoadRemindersAsync(cancellationToken).ConfigureAwait(false)];
                }
            }
            else if (actionId.StartsWith(ToggleWidgetPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string key = actionId[ToggleWidgetPrefix.Length..].Trim().ToLowerInvariant();
                _settings = ToggleWidgetVisibility(_settings, key).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(WeatherCityPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string city = actionId[WeatherCityPrefix.Length..].Trim();
                _settings = (_settings with { WeatherCity = city }).Normalize();
                if (string.IsNullOrEmpty(city))
                {
                    _cachedWeather = null;
                    _weatherError = null;
                }
                else
                {
                    triggerWeatherRefresh = true;
                }

                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, WeatherToggleUnitActionId, StringComparison.OrdinalIgnoreCase))
            {
                _settings = (_settings with { WeatherUseFahrenheit = !_settings.WeatherUseFahrenheit }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
            }

            await EvaluateTimersAndRemindersLockedAsync(cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
            EnsureTickLoopLocked();
        }
        finally
        {
            _gate.Release();
        }

        if (triggerWeatherRefresh)
        {
            await RefreshWeatherOnlyAsync(force: true, cancellationToken).ConfigureAwait(false);
        }
    }

    public ModulePresentationSnapshot GetSnapshot() => _snapshot;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopTickLoop();
        _gate.Dispose();
    }

    private async Task AddWorldClockLockedAsync(string spec, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        int sep = spec.IndexOf('|', StringComparison.Ordinal);
        string rawTz = sep >= 0 ? spec[(sep + 1)..].Trim() : spec.Trim();
        string rawLabel = sep > 0 ? spec[..sep].Trim() : rawTz;

        if (!ClockWorldClockHelper.TryResolveTimeZone(rawTz, out TimeZoneInfo tz))
        {
            return;
        }

        int nextOrder = _worldClocks.Count == 0 ? 0 : _worldClocks.Max(c => c.SortOrder) + 1;
        WorldClockStoredItem item = new(
            Id: Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            Label: string.IsNullOrWhiteSpace(rawLabel) ? tz.DisplayName : rawLabel,
            TimeZoneId: tz.Id,
            SortOrder: nextOrder,
            CreatedUtc: nowUtc);

        await _store.UpsertWorldClockAsync(item, cancellationToken).ConfigureAwait(false);
        _worldClocks = [.. await _store.LoadWorldClocksAsync(cancellationToken).ConfigureAwait(false)];
    }

    private async Task AddReminderLockedAsync(string spec, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        int sep = spec.IndexOf('|', StringComparison.Ordinal);
        string title = (sep > 0 ? spec[..sep] : spec).Trim();
        if (string.IsNullOrEmpty(title))
        {
            return;
        }

        DateTimeOffset dueUtc = nowUtc.AddMinutes(15);
        if (sep > 0 && sep < spec.Length - 1)
        {
            string dueSpec = spec[(sep + 1)..].Trim();
            if (dueSpec.StartsWith('+') &&
                int.TryParse(dueSpec[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int plusMinutes))
            {
                dueUtc = nowUtc.AddMinutes(Math.Clamp(plusMinutes, 1, 525_600));
            }
            else if (DateTimeOffset.TryParse(dueSpec, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsedDue))
            {
                dueUtc = parsedDue.ToUniversalTime();
            }
        }

        ReminderStoredItem item = new(
            Id: Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            Title: title.Length > 200 ? title[..200] : title,
            DueUtc: dueUtc,
            IsCompleted: false,
            SnoozedUntilUtc: null,
            Notified: false,
            CreatedUtc: nowUtc);

        await _store.UpsertReminderAsync(item, cancellationToken).ConfigureAwait(false);
        _reminders = [.. await _store.LoadRemindersAsync(cancellationToken).ConfigureAwait(false)];
    }

    private async Task SnoozeReminderLockedAsync(string spec, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        int sep = spec.IndexOf('|', StringComparison.Ordinal);
        string id = (sep > 0 ? spec[..sep] : spec).Trim();
        int minutes = 10;
        if (sep > 0 &&
            sep < spec.Length - 1 &&
            int.TryParse(spec[(sep + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMinutes))
        {
            minutes = Math.Clamp(parsedMinutes, 1, 1440);
        }

        ReminderStoredItem? existing = _reminders.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));
        if (existing is null)
        {
            return;
        }

        await _store.UpsertReminderAsync(
            existing with
            {
                SnoozedUntilUtc = nowUtc.AddMinutes(minutes),
                Notified = false,
            },
            cancellationToken).ConfigureAwait(false);
        _reminders = [.. await _store.LoadRemindersAsync(cancellationToken).ConfigureAwait(false)];
    }

    private void ToggleTimerLocked(DateTimeOffset nowUtc)
    {
        if (_timerIsRunning)
        {
            _timerRemainingBase = ComputeEffectiveTimerRemaining(nowUtc);
            _timerIsRunning = false;
            _timerStartedUtc = null;
            return;
        }

        if (_timerIsCompleted || _timerRemainingBase <= TimeSpan.Zero)
        {
            _timerRemainingBase = _timerInitialDuration;
            _timerIsCompleted = false;
        }

        _timerStartedUtc = nowUtc;
        _timerIsRunning = true;
    }

    private void ToggleStopwatchLocked(DateTimeOffset nowUtc)
    {
        if (_stopwatchIsRunning)
        {
            _stopwatchElapsedBase = ComputeEffectiveStopwatchElapsed(nowUtc);
            _stopwatchIsRunning = false;
            _stopwatchStartedUtc = null;
            return;
        }

        _stopwatchStartedUtc = nowUtc;
        _stopwatchIsRunning = true;
    }

    private TimeSpan ComputeEffectiveTimerRemaining(DateTimeOffset nowUtc)
    {
        if (!_timerIsRunning || _timerStartedUtc is not { } startedUtc)
        {
            return _timerRemainingBase;
        }

        TimeSpan elapsed = nowUtc - startedUtc;
        if (elapsed <= TimeSpan.Zero)
        {
            return _timerRemainingBase;
        }

        TimeSpan remaining = _timerRemainingBase - elapsed;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private TimeSpan ComputeEffectiveStopwatchElapsed(DateTimeOffset nowUtc)
    {
        if (!_stopwatchIsRunning || _stopwatchStartedUtc is not { } startedUtc)
        {
            return _stopwatchElapsedBase;
        }

        TimeSpan delta = nowUtc - startedUtc;
        return delta > TimeSpan.Zero ? _stopwatchElapsedBase + delta : _stopwatchElapsedBase;
    }

    private async Task EvaluateTimersAndRemindersLockedAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        if (_timerIsRunning && ComputeEffectiveTimerRemaining(nowUtc) <= TimeSpan.Zero)
        {
            _timerIsRunning = false;
            _timerStartedUtc = null;
            _timerRemainingBase = TimeSpan.Zero;
            _timerIsCompleted = true;

            if (_context is not null)
            {
                await _context.EventBus.PublishAsync(
                    new AppNotificationEvent(
                        SourceAppId: "isla.widgets.timer",
                        SourceDisplayName: "ISLA Timer",
                        Title: "Timer Finished",
                        Body: string.IsNullOrWhiteSpace(_timerLabel)
                            ? string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Max(1, _timerInitialDuration.TotalMinutes)}m timer completed.")
                            : _timerLabel!,
                        Category: "Timer",
                        ExternalId: string.Create(CultureInfo.InvariantCulture, $"timer:{nowUtc.ToUnixTimeSeconds()}")),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        await CheckDueRemindersLockedAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task CheckDueRemindersLockedAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        bool changed = false;

        for (int i = 0; i < _reminders.Count; i++)
        {
            ReminderStoredItem item = _reminders[i];
            if (item.IsCompleted || item.Notified)
            {
                continue;
            }

            DateTimeOffset effectiveDue = item.SnoozedUntilUtc ?? item.DueUtc;
            if (effectiveDue <= nowUtc)
            {
                ReminderStoredItem notifiedItem = item with { Notified = true };
                _reminders[i] = notifiedItem;
                changed = true;
                await _store.UpsertReminderAsync(notifiedItem, cancellationToken).ConfigureAwait(false);

                if (_context is not null)
                {
                    await _context.EventBus.PublishAsync(
                        new AppNotificationEvent(
                            SourceAppId: "isla.widgets.reminders",
                            SourceDisplayName: "ISLA Reminders",
                            Title: "Reminder Due",
                            Body: item.Title,
                            Category: "Reminder",
                            ExternalId: $"reminder:{item.Id}"),
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        if (changed)
        {
            _reminders = [.. await _store.LoadRemindersAsync(cancellationToken).ConfigureAwait(false)];
        }
    }

    private async Task RefreshAllAsync(bool forceWeather, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReloadStoreLockedAsync(cancellationToken).ConfigureAwait(false);
            await EvaluateTimersAndRemindersLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await RefreshExternalFeedsAsync(forceWeather, cancellationToken).ConfigureAwait(false);
    }

    private async Task RefreshExternalFeedsAsync(bool forceWeather, CancellationToken cancellationToken)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        Task<CalendarReadResult>? calendarTask = _settings.ShowCalendar
            ? _calendarBackend.ReadUpcomingEventsAsync(nowUtc, TimeSpan.FromDays(7), cancellationToken)
            : null;
        Task<DevicePowerSummary>? powerTask = _settings.ShowPower
            ? _powerService.ReadPowerStatusAsync(cancellationToken)
            : null;
        Task weatherTask = RefreshWeatherOnlyAsync(force: forceWeather, cancellationToken);

        if (calendarTask is not null)
        {
            _calendarState = await calendarTask.ConfigureAwait(false);
        }

        if (powerTask is not null)
        {
            _powerSummary = await powerTask.ConfigureAwait(false);
        }

        await weatherTask.ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RefreshWeatherOnlyAsync(bool force, CancellationToken cancellationToken)
    {
        string city;
        bool showWeather;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            city = _settings.WeatherCity;
            showWeather = _settings.ShowWeather;
            if (!showWeather || string.IsNullOrWhiteSpace(city))
            {
                _weatherLoading = false;
                PublishSnapshotLocked();
                return;
            }

            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            bool hasFreshSameCityCache =
                _cachedWeather is not null &&
                string.Equals(_cachedWeather.LocationName, city, StringComparison.OrdinalIgnoreCase) &&
                nowUtc - _lastWeatherAttemptUtc < WeatherRefreshThrottle;

            if (!force && hasFreshSameCityCache)
            {
                return;
            }

            _weatherLoading = true;
            _lastWeatherAttemptUtc = nowUtc;
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }

        WeatherFetchResult result;
        try
        {
            result = await _weatherProvider.FetchCurrentWeatherAsync(city, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = new WeatherFetchResult(
                Succeeded: false,
                LocationName: city,
                TemperatureCelsius: 0,
                ConditionText: "Unavailable",
                DetailsText: string.Empty,
                FetchedUtc: _timeProvider.GetUtcNow(),
                ErrorMessage: ex.Message);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _weatherLoading = false;
            if (result.Succeeded)
            {
                _cachedWeather = result;
                _weatherError = null;
            }
            else
            {
                _weatherError = result.ErrorMessage ?? "Failed to update weather.";
                if (_context is not null)
                {
                    LogWeatherRefreshFailed(_context.Logger, city, _weatherError);
                }
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReloadStoreLockedAsync(CancellationToken cancellationToken)
    {
        _worldClocks = [.. await _store.LoadWorldClocksAsync(cancellationToken).ConfigureAwait(false)];
        _todos = [.. await _store.LoadTodosAsync(cancellationToken).ConfigureAwait(false)];
        _reminders = [.. await _store.LoadRemindersAsync(cancellationToken).ConfigureAwait(false)];
    }

    private async Task SaveSettingsLockedAsync(CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            await _context.SaveSettingsJsonAsync(_settings.ToJson(), cancellationToken).ConfigureAwait(false);
        }
    }

    private void EnsureTickLoopLocked()
    {
        bool needsLiveTick =
            _timerIsRunning ||
            _stopwatchIsRunning ||
            _isActivated ||
            _reminders.Any(r => !r.IsCompleted && !r.Notified);

        if (!needsLiveTick)
        {
            StopTickLoop();
            return;
        }

        if (_tickCts is not null || _disposed)
        {
            return;
        }

        _tickCts = new CancellationTokenSource();
        CancellationToken token = _tickCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    TimeSpan delay = _timerIsRunning || _stopwatchIsRunning || (_isActivated && _settings.ShowSeconds)
                        ? TimeSpan.FromSeconds(1)
                        : TimeSpan.FromSeconds(15);

                    await Task.Delay(delay, _timeProvider, token).ConfigureAwait(false);

                    await _gate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        await EvaluateTimersAndRemindersLockedAsync(token).ConfigureAwait(false);
                        PublishSnapshotLocked();
                    }
                    finally
                    {
                        _gate.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (_context is not null)
                    {
                        LogWidgetTickFailed(_context.Logger, ex);
                    }
                }
            }
        }, token);
    }

    private void StopTickLoop()
    {
        if (_tickCts is null)
        {
            return;
        }

        try
        {
            _tickCts.Cancel();
            _tickCts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        _tickCts = null;
    }

    private void PublishSnapshotLocked()
    {
        _snapshot = BuildSnapshot();
        _context?.PublishState(_snapshot);
    }

    private ModulePresentationSnapshot BuildSnapshot()
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        DateTimeOffset localNow = TimeZoneInfo.ConvertTime(nowUtc, _localTimeZone);

        TimeSpan timerRemaining = ComputeEffectiveTimerRemaining(nowUtc);
        TimeSpan stopwatchElapsed = ComputeEffectiveStopwatchElapsed(nowUtc);

        List<WorldClockSummary> worldClockSummaries = [.. _worldClocks.Select(
            wc => ClockWorldClockHelper.BuildWorldClockSummary(wc, nowUtc, _settings.Use24HourClock, _settings.ShowSeconds))];

        List<ReminderSummary> reminderSummaries = [.. _reminders.Select(r =>
        {
            DateTimeOffset effectiveDue = r.SnoozedUntilUtc ?? r.DueUtc;
            return new ReminderSummary(
                Id: r.Id,
                Title: r.Title,
                DueUtc: r.DueUtc,
                SnoozedUntilUtc: r.SnoozedUntilUtc,
                IsCompleted: r.IsCompleted,
                IsOverdue: !r.IsCompleted && effectiveDue <= nowUtc);
        })];

        List<TodoSummary> todoSummaries = [.. _todos.Select(t => new TodoSummary(
            Id: t.Id,
            Title: t.Title,
            IsCompleted: t.IsCompleted,
            IsPinned: t.IsPinned,
            DueUtc: t.DueUtc,
            CreatedUtc: t.CreatedUtc))];

        WeatherSummary weather = BuildWeatherSummary();

        WidgetsViewPayload payload = new(
            ActiveTab: _settings.ActiveTab,
            LocalTimeText: ClockWorldClockHelper.FormatTime(localNow, _settings.Use24HourClock, _settings.ShowSeconds),
            LocalDateText: localNow.ToString("ddd, MMM d", CultureInfo.InvariantCulture),
            LocalTimeZoneName: _localTimeZone.IsDaylightSavingTime(localNow)
                ? _localTimeZone.DaylightName
                : _localTimeZone.StandardName,
            Use24HourClock: _settings.Use24HourClock,
            ShowSeconds: _settings.ShowSeconds,
            Visibility: _settings.ToVisibilitySummary(),
            WorldClocks: worldClockSummaries,
            Timer: new TimerStateSummary(_timerIsRunning, timerRemaining, _timerInitialDuration, _timerIsCompleted, _timerLabel),
            Stopwatch: new StopwatchStateSummary(_stopwatchIsRunning, stopwatchElapsed, [.. _stopwatchLaps]),
            CalendarEvents: _calendarState.Events,
            CalendarStatusMessage: _calendarState.StatusMessage,
            Reminders: reminderSummaries,
            Todos: todoSummaries,
            Weather: weather,
            Power: _powerSummary);

        string compactLabel;
        if (_timerIsRunning)
        {
            compactLabel = string.Create(CultureInfo.InvariantCulture, $"Timer {(int)timerRemaining.TotalMinutes:D2}:{timerRemaining.Seconds:D2}");
        }
        else if (_stopwatchIsRunning)
        {
            compactLabel = string.Create(CultureInfo.InvariantCulture, $"SW {(int)stopwatchElapsed.TotalMinutes:D2}:{stopwatchElapsed.Seconds:D2}");
        }
        else
        {
            int overdueCount = reminderSummaries.Count(r => r.IsOverdue);
            compactLabel = overdueCount > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Widgets · {overdueCount} due")
                : ClockWorldClockHelper.FormatTime(localNow, _settings.Use24HourClock, showSeconds: false);
        }

        return ModulePresentationSnapshot.CreateReady(
            ModuleId,
            Descriptor.DisplayName,
            compactLabel,
            payload.LocalTimeText,
            payload.LocalDateText,
            primaryActionId: RefreshActionId,
            primaryActionLabel: "Refresh") with
        {
            DetailModel = payload,
        };
    }

    private WeatherSummary BuildWeatherSummary()
    {
        if (string.IsNullOrWhiteSpace(_settings.WeatherCity))
        {
            return new WeatherSummary(
                IsConfigured: false,
                IsLoading: _weatherLoading,
                LocationName: string.Empty,
                TemperatureText: "--",
                ConditionText: "Set a city to enable weather",
                DetailsText: "External Open-Meteo lookups stay paused until configured.",
                UpdatedUtc: null,
                IsStaleCache: false,
                ErrorMessage: _weatherError,
                UseFahrenheit: _settings.WeatherUseFahrenheit);
        }

        if (_cachedWeather is not null)
        {
            double temp = _settings.WeatherUseFahrenheit
                ? (_cachedWeather.TemperatureCelsius * 9.0 / 5.0) + 32.0
                : _cachedWeather.TemperatureCelsius;
            string unit = _settings.WeatherUseFahrenheit ? "°F" : "°C";

            return new WeatherSummary(
                IsConfigured: true,
                IsLoading: _weatherLoading,
                LocationName: _cachedWeather.LocationName,
                TemperatureText: string.Create(CultureInfo.InvariantCulture, $"{Math.Round(temp)}{unit}"),
                ConditionText: _cachedWeather.ConditionText,
                DetailsText: _cachedWeather.DetailsText,
                UpdatedUtc: _cachedWeather.FetchedUtc,
                IsStaleCache: _weatherError is not null,
                ErrorMessage: _weatherError,
                UseFahrenheit: _settings.WeatherUseFahrenheit);
        }

        return new WeatherSummary(
            IsConfigured: true,
            IsLoading: _weatherLoading,
            LocationName: _settings.WeatherCity,
            TemperatureText: "--",
            ConditionText: _weatherLoading ? "Loading..." : "Weather unavailable",
            DetailsText: "Check network access or retry.",
            UpdatedUtc: null,
            IsStaleCache: false,
            ErrorMessage: _weatherError,
            UseFahrenheit: _settings.WeatherUseFahrenheit);
    }

    private static WidgetSettingsModel ToggleWidgetVisibility(WidgetSettingsModel model, string key) =>
        key switch
        {
            "clock" => model with { ShowClock = !model.ShowClock },
            "timer" => model with { ShowTimer = !model.ShowTimer },
            "calendar" => model with { ShowCalendar = !model.ShowCalendar },
            "reminders" => model with { ShowReminders = !model.ShowReminders },
            "todo" => model with { ShowTodo = !model.ShowTodo },
            "weather" => model with { ShowWeather = !model.ShowWeather },
            "power" => model with { ShowPower = !model.ShowPower },
            _ => model,
        };

    [LoggerMessage(EventId = 5501, Level = LogLevel.Warning, Message = "Weather refresh failed for '{City}': {Reason}")]
    private static partial void LogWeatherRefreshFailed(ILogger logger, string city, string reason);

    [LoggerMessage(EventId = 5502, Level = LogLevel.Warning, Message = "Widgets background tick loop encountered an unexpected error.")]
    private static partial void LogWidgetTickFailed(ILogger logger, Exception exception);
}
