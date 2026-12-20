using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using ISLA.Core.Modules;

namespace ISLA.Modules.Widgets;

/// <summary>
/// Persisted configuration for per-widget visibility, clock formatting, active widget tab, and weather preferences.
/// </summary>
public sealed record WidgetSettingsModel
{
    public string ActiveTab { get; init; } = "clock";

    public bool Use24HourClock { get; init; } = true;

    public bool ShowSeconds { get; init; }

    public bool ShowClock { get; init; } = true;

    public bool ShowTimer { get; init; } = true;

    public bool ShowCalendar { get; init; } = true;

    public bool ShowReminders { get; init; } = true;

    public bool ShowTodo { get; init; } = true;

    public bool ShowWeather { get; init; } = true;

    public bool ShowPower { get; init; } = true;

    public string WeatherCity { get; init; } = string.Empty;

    public bool WeatherUseFahrenheit { get; init; }

    public WidgetVisibilitySummary ToVisibilitySummary() =>
        new(
            Clock: ShowClock,
            Timer: ShowTimer,
            Calendar: ShowCalendar,
            Reminders: ShowReminders,
            Todo: ShowTodo,
            Weather: ShowWeather,
            Power: ShowPower);

    public WidgetSettingsModel Normalize()
    {
        string normalizedTab = ActiveTab?.Trim().ToLowerInvariant() switch
        {
            "clock" or "timer" or "tasks" or "weather" or "power" => ActiveTab.Trim().ToLowerInvariant(),
            _ => "clock",
        };

        return this with
        {
            ActiveTab = normalizedTab,
            WeatherCity = WeatherCity?.Trim() ?? string.Empty,
        };
    }

    public static WidgetSettingsModel Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}")
        {
            return new WidgetSettingsModel().Normalize();
        }

        try
        {
            WidgetSettingsModel? parsed = JsonSerializer.Deserialize(json, WidgetSettingsJsonContext.Default.WidgetSettingsModel);
            return (parsed ?? new WidgetSettingsModel()).Normalize();
        }
        catch (JsonException)
        {
            return new WidgetSettingsModel().Normalize();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(Normalize(), WidgetSettingsJsonContext.Default.WidgetSettingsModel);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(WidgetSettingsModel))]
internal sealed partial class WidgetSettingsJsonContext : JsonSerializerContext;

/// <summary>
/// Result of querying read-only Windows calendar appointments.
/// </summary>
public sealed record CalendarReadResult(
    bool IsAvailable,
    bool NeedsPermission,
    string? StatusMessage,
    IReadOnlyList<CalendarEventSummary> Events);

/// <summary>
/// OS abstraction for reading upcoming user calendar appointments without modifying user calendars.
/// </summary>
public interface ICalendarBackend
{
    Task<CalendarReadResult> ReadUpcomingEventsAsync(
        DateTimeOffset fromUtc,
        TimeSpan range,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// WinRT <c>AppointmentManager</c> read-only adapter handling permission denied and unpackaged limitations honestly.
/// </summary>
public sealed class WindowsCalendarBackend : ICalendarBackend
{
    public async Task<CalendarReadResult> ReadUpcomingEventsAsync(
        DateTimeOffset fromUtc,
        TimeSpan range,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new CalendarReadResult(false, false, "Windows Calendar integration requires Windows 10/11.", []);
        }

        try
        {
            global::Windows.ApplicationModel.Appointments.AppointmentStore? store =
                await global::Windows.ApplicationModel.Appointments.AppointmentManager
                    .RequestStoreAsync(global::Windows.ApplicationModel.Appointments.AppointmentStoreAccessType.AllCalendarsReadOnly)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);

            if (store is null)
            {
                return new CalendarReadResult(
                    IsAvailable: false,
                    NeedsPermission: true,
                    StatusMessage: "Windows Calendar access was not granted.",
                    Events: []);
            }

            IReadOnlyList<global::Windows.ApplicationModel.Appointments.Appointment> appointments =
                await store.FindAppointmentsAsync(fromUtc, range)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);

            List<CalendarEventSummary> mapped = [];
            foreach (global::Windows.ApplicationModel.Appointments.Appointment appt in appointments
                .OrderBy(a => a.StartTime)
                .Take(12))
            {
                DateTimeOffset start = appt.StartTime;
                DateTimeOffset end = appt.Duration > TimeSpan.Zero ? start + appt.Duration : start;
                mapped.Add(new CalendarEventSummary(
                    Id: string.IsNullOrWhiteSpace(appt.LocalId) ? Guid.NewGuid().ToString("N") : appt.LocalId,
                    Title: string.IsNullOrWhiteSpace(appt.Subject) ? "(Untitled event)" : appt.Subject.Trim(),
                    StartTime: start,
                    EndTime: end,
                    IsAllDay: appt.AllDay,
                    Source: "Windows Calendar",
                    Location: string.IsNullOrWhiteSpace(appt.Location) ? null : appt.Location.Trim()));
            }

            return new CalendarReadResult(
                IsAvailable: true,
                NeedsPermission: false,
                StatusMessage: mapped.Count == 0 ? "No upcoming Windows Calendar events in the next 7 days." : null,
                Events: mapped);
        }
        catch (UnauthorizedAccessException)
        {
            return new CalendarReadResult(
                IsAvailable: false,
                NeedsPermission: true,
                StatusMessage: "Allow Calendar access in Windows Privacy Settings to sync system events.",
                Events: []);
        }
        catch (COMException ex) when ((uint)ex.HResult == 0x80070005)
        {
            return new CalendarReadResult(
                IsAvailable: false,
                NeedsPermission: true,
                StatusMessage: "Allow Calendar access in Windows Privacy Settings to sync system events.",
                Events: []);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
        {
            return new CalendarReadResult(
                IsAvailable: false,
                NeedsPermission: false,
                StatusMessage: "Windows Calendar store unavailable in this session; ISLA reminders remain active.",
                Events: []);
        }
    }
}

/// <summary>
/// Normalized weather fetch output returned by <see cref="IWeatherProvider"/>.
/// </summary>
public sealed record WeatherFetchResult(
    bool Succeeded,
    string LocationName,
    double TemperatureCelsius,
    string ConditionText,
    string DetailsText,
    DateTimeOffset FetchedUtc,
    string? ErrorMessage = null);

/// <summary>
/// Abstraction for retrieving current weather observations when the user enables weather updates.
/// </summary>
public interface IWeatherProvider
{
    Task<WeatherFetchResult> FetchCurrentWeatherAsync(string locationQuery, CancellationToken cancellationToken = default);
}

internal sealed class UnconfiguredWeatherProvider : IWeatherProvider
{
    public Task<WeatherFetchResult> FetchCurrentWeatherAsync(string locationQuery, CancellationToken cancellationToken = default) =>
        Task.FromResult(new WeatherFetchResult(
            Succeeded: false,
            LocationName: locationQuery,
            TemperatureCelsius: 0,
            ConditionText: "Unavailable",
            DetailsText: string.Empty,
            FetchedUtc: DateTimeOffset.UtcNow,
            ErrorMessage: "Weather provider is not configured."));
}
