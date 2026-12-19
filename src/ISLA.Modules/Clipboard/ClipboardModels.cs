using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ISLA.Modules.Clipboard;

/// <summary>
/// Persisted configuration for consent-gated clipboard capture, retention, and privacy exclusions.
/// </summary>
public sealed record ClipboardSettingsModel
{
    public const int MinMaxItems = 10;
    public const int MaxMaxItems = 200;
    public const int DefaultMaxItems = 50;

    public const int MinRetentionHours = 1;
    public const int MaxRetentionHours = 720;
    public const int DefaultRetentionHours = 24;

    public static IReadOnlyList<string> DefaultExcludedApps { get; } =
    [
        "keepass",
        "keepassxc",
        "1password",
        "bitwarden",
        "dashlane",
        "lastpass",
        "credentialuibroker",
    ];

    public bool HasConsent { get; init; }

    public int MaxItems { get; init; } = DefaultMaxItems;

    public int RetentionHours { get; init; } = DefaultRetentionHours;

    public IReadOnlyList<string> ExcludedApps { get; init; } = DefaultExcludedApps;

    public ClipboardSettingsModel Normalize()
    {
        int clampedItems = Math.Clamp(MaxItems <= 0 ? DefaultMaxItems : MaxItems, MinMaxItems, MaxMaxItems);
        int clampedHours = Math.Clamp(RetentionHours <= 0 ? DefaultRetentionHours : RetentionHours, MinRetentionHours, MaxRetentionHours);

        IEnumerable<string> rawApps = ExcludedApps is { Count: > 0 } ? ExcludedApps : DefaultExcludedApps;
        List<string> normalizedApps = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        foreach (string candidate in rawApps)
        {
            string? cleaned = ClipboardContentHelper.NormalizeProcessName(candidate);
            if (!string.IsNullOrEmpty(cleaned) && seen.Add(cleaned))
            {
                normalizedApps.Add(cleaned);
            }
        }

        return this with
        {
            MaxItems = clampedItems,
            RetentionHours = clampedHours,
            ExcludedApps = normalizedApps,
        };
    }

    public static ClipboardSettingsModel Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}")
        {
            return new ClipboardSettingsModel().Normalize();
        }

        try
        {
            ClipboardSettingsModel? parsed = JsonSerializer.Deserialize(json, ClipboardJsonContext.Default.ClipboardSettingsModel);
            return (parsed ?? new ClipboardSettingsModel()).Normalize();
        }
        catch (JsonException)
        {
            return new ClipboardSettingsModel().Normalize();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(Normalize(), ClipboardJsonContext.Default.ClipboardSettingsModel);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(ClipboardSettingsModel))]
internal sealed partial class ClipboardJsonContext : JsonSerializerContext;

/// <summary>
/// Normalized payload captured from the Windows clipboard before persistence.
/// </summary>
public sealed record ClipboardCapturedData(
    string ContentKind,
    string PreviewText,
    string? FullText,
    byte[]? ImageBytes,
    int ImageWidth,
    int ImageHeight,
    string? SourceApp,
    string ContentHash,
    long ByteSize);

/// <summary>
/// Result of attempting to inspect the system clipboard.
/// </summary>
public sealed record ClipboardReadOutcome(
    bool HasContent,
    ClipboardCapturedData? Data = null,
    bool IsPermissionDenied = false,
    bool IsTemporarilyLocked = false,
    bool IsOversized = false,
    string? ErrorMessage = null);

/// <summary>
/// OS abstraction for reading and writing supported clipboard formats.
/// </summary>
public interface IClipboardBackend
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<ClipboardReadOutcome> TryReadAsync(string? sourceApp, CancellationToken cancellationToken = default);

    Task<bool> TryWriteTextAsync(string text, CancellationToken cancellationToken = default);

    Task<bool> TryWriteImageAsync(byte[] pngBytes, CancellationToken cancellationToken = default);
}

internal static class ClipboardContentHelper
{
    public const int MaxTextCharacters = 65_536;
    public const int MaxImageBytes = 2 * 1024 * 1024;
    public const int MaxRawBitmapStreamBytes = 16 * 1024 * 1024;
    private const int PreviewMaxChars = 160;

    public static string? NormalizeProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        string trimmed = processName.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4].TrimEnd();
        }

        return trimmed.Length == 0 ? null : trimmed.ToLowerInvariant();
    }

    public static string ClassifyTextKind(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Text";
        }

        string trimmed = text.Trim();
        if (!trimmed.Contains('\n', StringComparison.Ordinal) &&
            !trimmed.Contains('\r', StringComparison.Ordinal) &&
            !trimmed.Any(char.IsWhiteSpace) &&
            Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) &&
            (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            return "Link";
        }

        return "Text";
    }

    public static string TruncateText(string text)
    {
        if (text.Length <= MaxTextCharacters)
        {
            return text;
        }

        return text[..MaxTextCharacters];
    }

    public static string BuildPreview(string text)
    {
        StringBuilder sb = new(Math.Min(text.Length, PreviewMaxChars + 8));
        bool previousWhitespace = false;

        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0 && !previousWhitespace)
                {
                    sb.Append(' ');
                    previousWhitespace = true;
                }
            }
            else
            {
                sb.Append(ch);
                previousWhitespace = false;
            }

            if (sb.Length >= PreviewMaxChars)
            {
                break;
            }
        }

        string result = sb.ToString().Trim();
        if (text.Length > PreviewMaxChars && result.Length >= PreviewMaxChars - 3)
        {
            result = string.Concat(result.AsSpan(0, PreviewMaxChars - 3), "...");
        }

        return result.Length == 0 ? "(whitespace)" : result;
    }

    public static string ComputeTextHash(string kind, string text)
    {
        byte[] prefix = Encoding.UTF8.GetBytes($"{kind}:");
        byte[] body = Encoding.UTF8.GetBytes(text);
        byte[] combined = new byte[prefix.Length + body.Length];
        Buffer.BlockCopy(prefix, 0, combined, 0, prefix.Length);
        Buffer.BlockCopy(body, 0, combined, prefix.Length, body.Length);
        return Convert.ToHexString(SHA256.HashData(combined));
    }

    public static string ComputeImageHash(byte[] pngBytes)
    {
        byte[] prefix = Encoding.UTF8.GetBytes("Image:");
        byte[] combined = new byte[prefix.Length + pngBytes.Length];
        Buffer.BlockCopy(prefix, 0, combined, 0, prefix.Length);
        Buffer.BlockCopy(pngBytes, 0, combined, prefix.Length, pngBytes.Length);
        return Convert.ToHexString(SHA256.HashData(combined));
    }
}
