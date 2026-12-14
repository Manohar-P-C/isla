using System.Globalization;
using System.Text.RegularExpressions;

namespace ISLA.Updates;

/// <summary>
/// Represents a parsed semantic version (MAJOR.MINOR.PATCH[-prerelease]) with precedence ordering.
/// </summary>
public sealed partial record SemanticVersion : IComparable<SemanticVersion>
{
    private static readonly Regex Pattern = VersionRegex();

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string PreRelease { get; }

    public SemanticVersion(int major, int minor, int patch, string? preRelease = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(major);
        ArgumentOutOfRangeException.ThrowIfNegative(minor);
        ArgumentOutOfRangeException.ThrowIfNegative(patch);

        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = preRelease?.Trim() ?? string.Empty;
    }

    public string Normalized =>
        string.IsNullOrEmpty(PreRelease)
            ? $"{Major}.{Minor}.{Patch}"
            : $"{Major}.{Minor}.{Patch}-{PreRelease}";

    public bool IsNewerThan(SemanticVersion other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return CompareTo(other) > 0;
    }

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        int cmp = Major.CompareTo(other.Major);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0)
        {
            return cmp;
        }

        bool selfHasPre = !string.IsNullOrEmpty(PreRelease);
        bool otherHasPre = !string.IsNullOrEmpty(other.PreRelease);

        if (!selfHasPre && !otherHasPre)
        {
            return 0;
        }

        if (!selfHasPre)
        {
            return 1;
        }

        if (!otherHasPre)
        {
            return -1;
        }

        return ComparePreRelease(PreRelease, other.PreRelease);
    }

    public static bool operator <(SemanticVersion? left, SemanticVersion? right) =>
        left is null ? right is not null : left.CompareTo(right) < 0;

    public static bool operator <=(SemanticVersion? left, SemanticVersion? right) =>
        left is null || left.CompareTo(right) <= 0;

    public static bool operator >(SemanticVersion? left, SemanticVersion? right) =>
        left is not null && left.CompareTo(right) > 0;

    public static bool operator >=(SemanticVersion? left, SemanticVersion? right) =>
        left is null ? right is null : left.CompareTo(right) >= 0;

    public override string ToString() => Normalized;

    public static bool TryParse(string? raw, out SemanticVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..].Trim();
        }

        int plusIndex = trimmed.IndexOf('+', StringComparison.Ordinal);
        if (plusIndex >= 0)
        {
            trimmed = trimmed[..plusIndex];
        }

        Match match = Pattern.Match(trimmed);
        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int major) ||
            !int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int minor) ||
            !int.TryParse(match.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int patch))
        {
            return false;
        }

        string preRelease = match.Groups["pre"].Value;
        version = new SemanticVersion(major, minor, patch, preRelease);
        return true;
    }

    private static int ComparePreRelease(string left, string right)
    {
        string[] leftParts = left.Split('.');
        string[] rightParts = right.Split('.');
        int count = Math.Min(leftParts.Length, rightParts.Length);

        for (int i = 0; i < count; i++)
        {
            string l = leftParts[i];
            string r = rightParts[i];
            bool lNum = int.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out int lVal);
            bool rNum = int.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out int rVal);

            int cmp = (lNum, rNum) switch
            {
                (true, true) => lVal.CompareTo(rVal),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.Compare(l, r, StringComparison.OrdinalIgnoreCase),
            };

            if (cmp != 0)
            {
                return cmp;
            }
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    [GeneratedRegex(@"^(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?:-(?<pre>[0-9A-Za-z.-]+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();
}
