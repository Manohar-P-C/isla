using System.Reflection;

namespace ISLA.Core;

/// <summary>
/// Provides canonical application identity, version, and repository metadata embedded at build time.
/// </summary>
public sealed record AppInfo(
    string ProductName,
    string VersionText,
    string RepositorySlug,
    string UpgradeCode)
{
    /// <summary>
    /// GitHub repository identifier used for release discovery and in-app updates.
    /// </summary>
    public const string DefaultRepositorySlug = "Manohar-P-C/isla";

    /// <summary>
    /// Stable Windows Installer UpgradeCode GUID shared across all per-user ISLA releases.
    /// </summary>
    public const string DefaultUpgradeCode = "4f8b92c1-7d3e-4a16-9b5a-8c2d6e0f3a19";

    public Uri LatestReleaseApiUri =>
        new($"https://api.github.com/repos/{RepositorySlug}/releases/latest");

    public Uri AllReleasesApiUri =>
        new($"https://api.github.com/repos/{RepositorySlug}/releases?per_page=15");

    public string ReleasesPageUrl =>
        $"https://github.com/{RepositorySlug}/releases";

    public static AppInfo FromEntryAssembly()
    {
        Assembly assembly = Assembly.GetEntryAssembly() ?? typeof(AppInfo).Assembly;
        string? rawVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        string cleanVersion = NormalizeInformationalVersion(rawVersion)
            ?? assembly.GetName().Version?.ToString(3)
            ?? "0.1.0";

        return new AppInfo(
            ProductName: "ISLA",
            VersionText: cleanVersion,
            RepositorySlug: DefaultRepositorySlug,
            UpgradeCode: DefaultUpgradeCode);
    }

    public static string? NormalizeInformationalVersion(string? rawVersion)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
        {
            return null;
        }

        int plusIndex = rawVersion.IndexOf('+', StringComparison.Ordinal);
        string trimmed = plusIndex >= 0 ? rawVersion[..plusIndex] : rawVersion;
        return trimmed.Trim();
    }
}
