using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ISLA.Core.Modules;

namespace ISLA.Modules.Notifications;

/// <summary>
/// Persisted configuration for quiet hours, Do-Not-Disturb, filter tabs, per-app mutes, and history bounds.
/// </summary>
public sealed record NotificationSettingsModel
{
    public const int DefaultMaxHistoryItems = 150;

    public bool QuietHoursEnabled { get; init; }

    public int QuietStartHour { get; init; } = 22;

    public int QuietStartMinute { get; init; }

    public int QuietEndHour { get; init; } = 7;

    public int QuietEndMinute { get; init; }

    public bool ManualDoNotDisturb { get; init; }

    public string FilterMode { get; init; } = "active";

    public IReadOnlyList<string> MutedApps { get; init; } = [];

    public int MaxHistoryItems { get; init; } = DefaultMaxHistoryItems;

    public QuietHoursConfig ToQuietHoursConfig() =>
        new(
            Enabled: QuietHoursEnabled,
            StartHour: QuietStartHour,
            StartMinute: QuietStartMinute,
            EndHour: QuietEndHour,
            EndMinute: QuietEndMinute,
            ManualDoNotDisturb: ManualDoNotDisturb);

    public NotificationSettingsModel Normalize()
    {
        string normalizedFilter = string.Equals(FilterMode?.Trim(), "history", StringComparison.OrdinalIgnoreCase)
            ? "history"
            : "active";

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<string> cleanedMutes = [];
        if (MutedApps is not null)
        {
            foreach (string app in MutedApps)
            {
                string? key = NormalizeAppKey(app);
                if (!string.IsNullOrEmpty(key) && seen.Add(key))
                {
                    cleanedMutes.Add(key);
                }
            }
        }

        return this with
        {
            QuietStartHour = Math.Clamp(QuietStartHour, 0, 23),
            QuietStartMinute = Math.Clamp(QuietStartMinute, 0, 59),
            QuietEndHour = Math.Clamp(QuietEndHour, 0, 23),
            QuietEndMinute = Math.Clamp(QuietEndMinute, 0, 59),
            FilterMode = normalizedFilter,
            MutedApps = cleanedMutes,
            MaxHistoryItems = Math.Clamp(MaxHistoryItems <= 0 ? DefaultMaxHistoryItems : MaxHistoryItems, 20, 500),
        };
    }

    public static string? NormalizeAppKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return raw.Trim().ToLowerInvariant();
    }

    public static NotificationSettingsModel Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}")
        {
            return new NotificationSettingsModel().Normalize();
        }

        try
        {
            NotificationSettingsModel? parsed = JsonSerializer.Deserialize(json, NotificationJsonContext.Default.NotificationSettingsModel);
            return (parsed ?? new NotificationSettingsModel()).Normalize();
        }
        catch (JsonException)
        {
            return new NotificationSettingsModel().Normalize();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(Normalize(), NotificationJsonContext.Default.NotificationSettingsModel);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(NotificationSettingsModel))]
internal sealed partial class NotificationJsonContext : JsonSerializerContext;

/// <summary>
/// Evaluates quiet hours windows accurately across local time zones, midnight rollovers, and DST transitions.
/// </summary>
internal static class QuietHoursEvaluator
{
    public static bool IsQuietActive(
        NotificationSettingsModel settings,
        DateTimeOffset utcNow,
        TimeZoneInfo localTimeZone)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(localTimeZone);

        if (settings.ManualDoNotDisturb)
        {
            return true;
        }

        if (!settings.QuietHoursEnabled)
        {
            return false;
        }

        DateTimeOffset localNow = TimeZoneInfo.ConvertTime(utcNow, localTimeZone);
        int currentMinutes = (localNow.Hour * 60) + localNow.Minute;
        int startMinutes = (settings.QuietStartHour * 60) + settings.QuietStartMinute;
        int endMinutes = (settings.QuietEndHour * 60) + settings.QuietEndMinute;

        if (startMinutes == endMinutes)
        {
            return false;
        }

        if (startMinutes < endMinutes)
        {
            return currentMinutes >= startMinutes && currentMinutes < endMinutes;
        }

        return currentMinutes >= startMinutes || currentMinutes < endMinutes;
    }

    public static bool TryParseTimePair(string? text, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string[] parts = text.Trim().Split(':');
        if (parts.Length != 2)
        {
            return false;
        }

        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m))
        {
            return false;
        }

        if (h is < 0 or > 23 || m is < 0 or > 59)
        {
            return false;
        }

        hour = h;
        minute = m;
        return true;
    }
}
