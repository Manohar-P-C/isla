using System.Text.RegularExpressions;

namespace ISLA.Core.Diagnostics;

/// <summary>
/// Redacts tokens, passwords, URL credentials, and local user-profile prefixes from diagnostic text.
/// </summary>
public static partial class PrivacySafeLogRedactor
{
    private static readonly Regex BearerPattern = BearerTokenRegex();
    private static readonly Regex KeySecretPattern = KeySecretRegex();
    private static readonly Regex UrlCredentialPattern = UrlCredentialRegex();

    public static string Redact(string? input, string? userProfileDirectory = null)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        string redacted = BearerPattern.Replace(input, "$1[REDACTED]");
        redacted = KeySecretPattern.Replace(redacted, "$1=[REDACTED]");
        redacted = UrlCredentialPattern.Replace(redacted, "$1[REDACTED]@");

        string profile = string.IsNullOrWhiteSpace(userProfileDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userProfileDirectory;

        if (!string.IsNullOrWhiteSpace(profile))
        {
            redacted = redacted.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }

        return redacted;
    }

    [GeneratedRegex(@"(?i)\b(Bearer\s+)[A-Za-z0-9\-._~+/]+=*", RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|secret|token|api[_-]?key|access[_-]?token|refresh[_-]?token)\s*[:=]\s*([^\s,;""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex KeySecretRegex();

    [GeneratedRegex(@"(?i)(https?://)([^/\s:@]+:[^/\s@]+)@", RegexOptions.CultureInvariant)]
    private static partial Regex UrlCredentialRegex();
}
