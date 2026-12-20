namespace ISLA.Core.Modules;

/// <summary>
/// Presentation entry for a local or remote time-zone clock in the Widgets module.
/// </summary>
public sealed record WorldClockSummary(
    string Id,
    string Label,
    string TimeZoneId,
    string FormattedTime,
    string FormattedDate,
    string OffsetText,
    bool IsDaylightSaving);

/// <summary>
/// Live snapshot of the countdown timer widget.
/// </summary>
public sealed record TimerStateSummary(
    bool IsRunning,
    TimeSpan Remaining,
    TimeSpan InitialDuration,
    bool IsCompleted,
    string? Label);

/// <summary>
/// Live snapshot of the stopwatch and split laps widget.
/// </summary>
public sealed record StopwatchStateSummary(
    bool IsRunning,
    TimeSpan Elapsed,
    IReadOnlyList<TimeSpan> Laps);

/// <summary>
/// Upcoming calendar appointment surfaced from Windows Calendar or ISLA schedule.
/// </summary>
public sealed record CalendarEventSummary(
    string Id,
    string Title,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    bool IsAllDay,
    string Source,
    string? Location);

/// <summary>
/// Scheduled reminder entry with overdue and snooze state.
/// </summary>
public sealed record ReminderSummary(
    string Id,
    string Title,
    DateTimeOffset DueUtc,
    DateTimeOffset? SnoozedUntilUtc,
    bool IsCompleted,
    bool IsOverdue);

/// <summary>
/// Task list entry rendered inside the Widgets module.
/// </summary>
public sealed record TodoSummary(
    string Id,
    string Title,
    bool IsCompleted,
    bool IsPinned,
    DateTimeOffset? DueUtc,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Weather reading with explicit freshness, stale-cache indicator, and error state.
/// </summary>
public sealed record WeatherSummary(
    bool IsConfigured,
    bool IsLoading,
    string LocationName,
    string TemperatureText,
    string ConditionText,
    string DetailsText,
    DateTimeOffset? UpdatedUtc,
    bool IsStaleCache,
    string? ErrorMessage,
    bool UseFahrenheit);

/// <summary>
/// Peripheral device power or battery indicator where exposed by Windows.
/// </summary>
public sealed record PeripheralPowerSummary(
    string Name,
    string Kind,
    int? BatteryPercent,
    string StatusText);

/// <summary>
/// System battery/AC power status plus supported peripheral indicators.
/// </summary>
public sealed record DevicePowerSummary(
    bool HasBattery,
    bool IsOnAcPower,
    int? ChargePercent,
    string StatusText,
    string? TimeRemainingText,
    bool IsBatterySaverOn,
    IReadOnlyList<PeripheralPowerSummary> Peripherals);

/// <summary>
/// Per-widget visibility toggles persisted across restarts.
/// </summary>
public sealed record WidgetVisibilitySummary(
    bool Clock,
    bool Timer,
    bool Calendar,
    bool Reminders,
    bool Todo,
    bool Weather,
    bool Power);

/// <summary>
/// Composite presentation payload rendered by the Widgets UI view.
/// </summary>
public sealed record WidgetsViewPayload(
    string ActiveTab,
    string LocalTimeText,
    string LocalDateText,
    string LocalTimeZoneName,
    bool Use24HourClock,
    bool ShowSeconds,
    WidgetVisibilitySummary Visibility,
    IReadOnlyList<WorldClockSummary> WorldClocks,
    TimerStateSummary Timer,
    StopwatchStateSummary Stopwatch,
    IReadOnlyList<CalendarEventSummary> CalendarEvents,
    string? CalendarStatusMessage,
    IReadOnlyList<ReminderSummary> Reminders,
    IReadOnlyList<TodoSummary> Todos,
    WeatherSummary Weather,
    DevicePowerSummary Power);

/// <summary>
/// Event-bus notification message emitted by ISLA modules (such as due timers, reminders, or updates).
/// </summary>
public sealed record AppNotificationEvent(
    string SourceAppId,
    string SourceDisplayName,
    string Title,
    string Body,
    string Category = "General",
    string? ExternalId = null);

/// <summary>
/// Quiet Hours schedule and manual Do-Not-Disturb configuration.
/// </summary>
public sealed record QuietHoursConfig(
    bool Enabled,
    int StartHour,
    int StartMinute,
    int EndHour,
    int EndMinute,
    bool ManualDoNotDisturb);

/// <summary>
/// Single notification entry rendered in ISLA's active and history feeds.
/// </summary>
public sealed record NotificationItemSummary(
    string Id,
    string SourceAppId,
    string SourceDisplayName,
    string Title,
    string Body,
    string Category,
    bool IsRead,
    bool IsDismissed,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Per-source mute state tracked by the Notifications module.
/// </summary>
public sealed record NotificationAppRuleSummary(
    string AppKey,
    string DisplayName,
    bool IsMuted,
    int SeenCount);

/// <summary>
/// Presentation payload for the Notifications module UI.
/// </summary>
public sealed record NotificationsViewPayload(
    bool IsOsListenerSupported,
    string OsListenerStatusText,
    bool NeedsOsPermission,
    bool IsQuietHoursActiveNow,
    QuietHoursConfig QuietHours,
    int UnreadCount,
    string FilterMode,
    IReadOnlyList<NotificationItemSummary> Items,
    IReadOnlyList<NotificationAppRuleSummary> AppRules);

/// <summary>
/// Persisted world clock row stored in SQLite.
/// </summary>
public sealed record WorldClockStoredItem(
    string Id,
    string Label,
    string TimeZoneId,
    int SortOrder,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Persisted to-do item row stored in SQLite.
/// </summary>
public sealed record TodoStoredItem(
    string Id,
    string Title,
    bool IsCompleted,
    bool IsPinned,
    DateTimeOffset? DueUtc,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Persisted reminder row stored in SQLite.
/// </summary>
public sealed record ReminderStoredItem(
    string Id,
    string Title,
    DateTimeOffset DueUtc,
    bool IsCompleted,
    DateTimeOffset? SnoozedUntilUtc,
    bool Notified,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Persists world clocks, to-do items, and reminders in local storage.
/// </summary>
public interface IWidgetsStore
{
    Task<IReadOnlyList<WorldClockStoredItem>> LoadWorldClocksAsync(CancellationToken cancellationToken = default);

    Task UpsertWorldClockAsync(WorldClockStoredItem item, CancellationToken cancellationToken = default);

    Task DeleteWorldClockAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TodoStoredItem>> LoadTodosAsync(CancellationToken cancellationToken = default);

    Task UpsertTodoAsync(TodoStoredItem item, CancellationToken cancellationToken = default);

    Task DeleteTodoAsync(string id, CancellationToken cancellationToken = default);

    Task ClearCompletedTodosAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReminderStoredItem>> LoadRemindersAsync(CancellationToken cancellationToken = default);

    Task UpsertReminderAsync(ReminderStoredItem item, CancellationToken cancellationToken = default);

    Task DeleteReminderAsync(string id, CancellationToken cancellationToken = default);
}

/// <summary>
/// Persisted notification history row stored in SQLite.
/// </summary>
public sealed record NotificationStoredItem(
    string Id,
    string SourceAppId,
    string SourceDisplayName,
    string Title,
    string Body,
    string Category,
    bool IsRead,
    bool IsDismissed,
    string? ExternalId,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Persists ISLA and mirrored Windows notifications across restarts.
/// </summary>
public interface INotificationsStore
{
    Task<IReadOnlyList<NotificationStoredItem>> LoadAllAsync(CancellationToken cancellationToken = default);

    Task UpsertAsync(NotificationStoredItem item, CancellationToken cancellationToken = default);

    Task DeleteAsync(string id, CancellationToken cancellationToken = default);

    Task MarkAllReadAsync(CancellationToken cancellationToken = default);

    Task DismissAllAsync(CancellationToken cancellationToken = default);

    Task ClearAllAsync(CancellationToken cancellationToken = default);

    Task PruneRetentionAsync(int maxItems, CancellationToken cancellationToken = default);
}
