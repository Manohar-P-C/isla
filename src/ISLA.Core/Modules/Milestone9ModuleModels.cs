using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ISLA.Core.Modules;

public enum AgentSourceKind
{
    DropDirectory,
    AuthorizedFile,
    LocalWebhook,
    ProcessHint,
}

public enum AgentHealthKind
{
    Live,
    Stale,
    Missing,
    Malformed,
    PresenceOnly,
}

public enum AgentRunState
{
    Idle,
    Running,
    Waiting,
    Completed,
    Error,
    Unknown,
}

public sealed record AgentSourceConfigItem(
    string SourceId,
    string Label,
    string TargetPathOrStem,
    AgentSourceKind Kind,
    bool IsEnabled = true);

public sealed record AgentStatusEntry(
    string SourceId,
    string AgentName,
    AgentSourceKind SourceKind,
    string SourceLabel,
    AgentRunState RunState,
    AgentHealthKind HealthKind,
    string Summary,
    string? DetailUrl,
    DateTimeOffset? UpdatedUtc,
    string FreshnessText,
    string? ErrorDetail);

public sealed record AgentMonitorViewPayload(
    IReadOnlyList<AgentSourceConfigItem> Sources,
    IReadOnlyList<AgentStatusEntry> Entries,
    bool IsWebhookEnabled,
    string? WebhookEndpoint,
    string? WebhookToken,
    bool EnableProcessHints,
    int StaleThresholdSeconds,
    string? StatusMessage);

public sealed record PinnedWebDestination(
    string Id,
    string Title,
    string Url,
    bool OpenInDrawer,
    int SortOrder,
    DateTimeOffset CreatedUtc);

public sealed record AppShortcutItem(
    string Id,
    string Name,
    string TargetPath,
    int SlotIndex,
    DateTimeOffset CreatedUtc);

public sealed record WebDrawerViewPayload(
    IReadOnlyList<PinnedWebDestination> Destinations,
    IReadOnlyList<AppShortcutItem> Shortcuts,
    string? ActiveDrawerUrl,
    string? ActiveDrawerTitle,
    bool IsBottomDockEnabled,
    string? StatusMessage);

/// <summary>
/// Persists user-authorized AI agent status sources (with DPAPI-wrapped webhook token).
/// </summary>
public interface IAgentMonitorStore
{
    Task<IReadOnlyList<AgentSourceConfigItem>> LoadSourcesAsync(CancellationToken cancellationToken = default);

    Task SaveSourceAsync(AgentSourceConfigItem source, CancellationToken cancellationToken = default);

    Task DeleteSourceAsync(string sourceId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Persists pinned web destinations and app shortcuts across restarts.
/// </summary>
public interface IWebDrawerStore
{
    Task<IReadOnlyList<PinnedWebDestination>> LoadDestinationsAsync(CancellationToken cancellationToken = default);

    Task SaveDestinationAsync(PinnedWebDestination destination, CancellationToken cancellationToken = default);

    Task DeleteDestinationAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AppShortcutItem>> LoadShortcutsAsync(CancellationToken cancellationToken = default);

    Task SaveShortcutAsync(AppShortcutItem shortcut, CancellationToken cancellationToken = default);

    Task DeleteShortcutAsync(string id, CancellationToken cancellationToken = default);
}

public sealed record WebDrawerOpenRequestedEvent(string Url, string Title);

public sealed record WebDrawerCloseRequestedEvent;

public sealed record WebDrawerDockStateChangedEvent(
    bool IsBottomDockEnabled,
    IReadOnlyList<PinnedWebDestination> Destinations,
    IReadOnlyList<AppShortcutItem> Shortcuts);

/// <summary>
/// Validates pinned URLs strictly to safe HTTP/HTTPS destinations and strips unsafe/control text.
/// </summary>
public static class WebDestinationValidator
{
    public static bool TryValidateWebUrl(string? rawUrl, out string normalizedUrl, out string? errorMessage)
    {
        normalizedUrl = string.Empty;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            errorMessage = "Enter a valid https:// or http:// URL.";
            return false;
        }

        string trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            errorMessage = "Malformed web URL.";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = string.Create(CultureInfo.InvariantCulture, $"Blocked unsupported URL scheme '{uri.Scheme}'. Only https:// and http:// are permitted.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            errorMessage = "URL host cannot be empty.";
            return false;
        }

        normalizedUrl = uri.AbsoluteUri;
        return true;
    }

    public static string SanitizeLabel(string? raw, int maxLength, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        StringBuilder sb = new();
        foreach (char ch in raw.Trim())
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            if (sb.Length >= maxLength)
            {
                break;
            }

            sb.Append(ch);
        }

        string result = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(result) ? fallback : result;
    }
}

/// <summary>
/// Safely parses untrusted local agent JSON payloads without ever fabricating live active status on missing/stale data.
/// </summary>
public static class AgentStatusJsonParser
{
    public const int MaxPayloadBytes = 64 * 1024;

    public static AgentStatusEntry ParseUntrustedJson(
        string sourceId,
        AgentSourceKind sourceKind,
        string sourceLabel,
        ReadOnlySpan<byte> utf8Bytes,
        DateTimeOffset nowUtc,
        TimeSpan staleThreshold,
        DateTimeOffset? fallbackTimestampUtc = null)
    {
        // Strip optional UTF-8 BOM so scripts created by Windows/PowerShell tools parse cleanly.
        if (utf8Bytes.Length >= 3 &&
            utf8Bytes[0] == 0xEF &&
            utf8Bytes[1] == 0xBB &&
            utf8Bytes[2] == 0xBF)
        {
            utf8Bytes = utf8Bytes[3..];
        }

        if (utf8Bytes.IsEmpty)
        {
            return CreateMalformed(sourceId, sourceKind, sourceLabel, "Empty status payload.");
        }

        if (utf8Bytes.Length > MaxPayloadBytes)
        {
            return CreateMalformed(sourceId, sourceKind, sourceLabel, "Status payload exceeds 64 KB limit.");
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(utf8Bytes.ToArray());
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return CreateMalformed(sourceId, sourceKind, sourceLabel, "Expected top-level JSON object.");
            }

            JsonElement root = doc.RootElement;
            string agentName = WebDestinationValidator.SanitizeLabel(
                ReadOptionalString(root, "agent") ?? ReadOptionalString(root, "name") ?? sourceLabel,
                64,
                sourceLabel);

            string? rawState = ReadOptionalString(root, "state") ?? ReadOptionalString(root, "status");
            AgentRunState parsedState = ParseRunState(rawState);

            string summary = WebDestinationValidator.SanitizeLabel(
                ReadOptionalString(root, "summary") ?? ReadOptionalString(root, "message") ?? "Status update received.",
                200,
                "Status update received.");

            string? rawUrl = ReadOptionalString(root, "url") ?? ReadOptionalString(root, "detailUrl");
            string? detailUrl = rawUrl is not null && WebDestinationValidator.TryValidateWebUrl(rawUrl, out string cleanUrl, out _)
                ? cleanUrl
                : null;

            DateTimeOffset? updatedUtc = null;
            string? rawTimestamp = ReadOptionalString(root, "updatedUtc") ?? ReadOptionalString(root, "timestamp");
            if (!string.IsNullOrWhiteSpace(rawTimestamp) &&
                DateTimeOffset.TryParse(rawTimestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset ts))
            {
                updatedUtc = ts;
            }
            else if (fallbackTimestampUtc.HasValue)
            {
                updatedUtc = fallbackTimestampUtc.Value;
            }

            if (!updatedUtc.HasValue)
            {
                // Safety rule: never claim an agent is Running without verifiable timestamp evidence.
                AgentRunState degradedState = parsedState == AgentRunState.Running ? AgentRunState.Unknown : parsedState;
                return new AgentStatusEntry(
                    sourceId,
                    agentName,
                    sourceKind,
                    sourceLabel,
                    degradedState,
                    AgentHealthKind.Stale,
                    summary,
                    detailUrl,
                    null,
                    "Missing timestamp (unverified)",
                    null);
            }

            TimeSpan age = nowUtc - updatedUtc.Value;
            if (age < TimeSpan.Zero)
            {
                age = TimeSpan.Zero;
            }

            bool isStale = age > staleThreshold;
            string freshness = FormatFreshness(age, isStale);

            AgentHealthKind health = isStale ? AgentHealthKind.Stale : AgentHealthKind.Live;
            // Safety rule: never present a stale status as actively Running.
            AgentRunState effectiveState = isStale && parsedState == AgentRunState.Running
                ? AgentRunState.Unknown
                : parsedState;

            return new AgentStatusEntry(
                sourceId,
                agentName,
                sourceKind,
                sourceLabel,
                effectiveState,
                health,
                summary,
                detailUrl,
                updatedUtc,
                freshness,
                null);
        }
        catch (JsonException ex)
        {
            return CreateMalformed(sourceId, sourceKind, sourceLabel, $"Malformed JSON: {WebDestinationValidator.SanitizeLabel(ex.Message, 100, "parse error")}");
        }
    }

    public static AgentStatusEntry CreateMalformed(string sourceId, AgentSourceKind kind, string sourceLabel, string detail) =>
        new(
            sourceId,
            sourceLabel,
            kind,
            sourceLabel,
            AgentRunState.Unknown,
            AgentHealthKind.Malformed,
            "Invalid agent status data.",
            null,
            null,
            "Malformed",
            detail);

    private static string? ReadOptionalString(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out JsonElement el) || el.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return el.GetString();
    }

    private static AgentRunState ParseRunState(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return AgentRunState.Unknown;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "idle" => AgentRunState.Idle,
            "running" or "active" or "working" or "in_progress" => AgentRunState.Running,
            "waiting" or "paused" or "needs_input" => AgentRunState.Waiting,
            "completed" or "done" or "success" or "succeeded" => AgentRunState.Completed,
            "error" or "failed" => AgentRunState.Error,
            _ => AgentRunState.Unknown,
        };
    }

    private static string FormatFreshness(TimeSpan age, bool isStale)
    {
        string rel = age.TotalSeconds < 45
            ? "Just now"
            : age.TotalMinutes < 60
                ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)age.TotalMinutes)}m ago")
                : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)age.TotalHours)}h ago");
        return isStale ? string.Create(CultureInfo.InvariantCulture, $"Stale ({rel})") : rel;
    }
}
