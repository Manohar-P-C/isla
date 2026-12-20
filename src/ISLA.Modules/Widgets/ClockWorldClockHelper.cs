using System.Globalization;
using ISLA.Core.Modules;

namespace ISLA.Modules.Widgets;

/// <summary>
/// DST-aware formatting and time-zone resolution helpers for local and world clock widgets.
/// </summary>
internal static class ClockWorldClockHelper
{
    public static bool TryResolveTimeZone(string timeZoneId, out TimeZoneInfo timeZone)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            timeZone = TimeZoneInfo.Utc;
            return false;
        }

        string trimmed = timeZoneId.Trim();
        try
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(trimmed);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            timeZone = TimeZoneInfo.Utc;
            return false;
        }
    }

    public static string FormatTime(DateTimeOffset dateTime, bool use24HourClock, bool showSeconds)
    {
        string format = (use24HourClock, showSeconds) switch
        {
            (true, true) => "HH:mm:ss",
            (true, false) => "HH:mm",
            (false, true) => "h:mm:ss tt",
            (false, false) => "h:mm tt",
        };
        return dateTime.ToString(format, CultureInfo.InvariantCulture);
    }

    public static string FormatOffset(TimeSpan offset)
    {
        if (offset == TimeSpan.Zero)
        {
            return "UTC";
        }

        string sign = offset < TimeSpan.Zero ? "-" : "+";
        TimeSpan abs = offset.Duration();
        return string.Create(CultureInfo.InvariantCulture, $"UTC{sign}{(int)abs.TotalHours:D2}:{abs.Minutes:D2}");
    }

    public static WorldClockSummary BuildWorldClockSummary(
        WorldClockStoredItem stored,
        DateTimeOffset utcNow,
        bool use24HourClock,
        bool showSeconds)
    {
        ArgumentNullException.ThrowIfNull(stored);

        if (!TryResolveTimeZone(stored.TimeZoneId, out TimeZoneInfo tz))
        {
            return new WorldClockSummary(
                Id: stored.Id,
                Label: stored.Label,
                TimeZoneId: stored.TimeZoneId,
                FormattedTime: "--:--",
                FormattedDate: "Invalid zone",
                OffsetText: "N/A",
                IsDaylightSaving: false);
        }

        DateTimeOffset converted = TimeZoneInfo.ConvertTime(utcNow, tz);
        bool isDst = tz.IsDaylightSavingTime(converted);
        return new WorldClockSummary(
            Id: stored.Id,
            Label: stored.Label,
            TimeZoneId: tz.Id,
            FormattedTime: FormatTime(converted, use24HourClock, showSeconds),
            FormattedDate: converted.ToString("ddd, MMM d", CultureInfo.InvariantCulture),
            OffsetText: FormatOffset(converted.Offset),
            IsDaylightSaving: isDst);
    }
}
