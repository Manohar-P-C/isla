namespace ISLA.Updates;

/// <summary>
/// Represents a published GitHub Release and its verified Windows installer assets.
/// </summary>
public sealed record ReleaseInfo(
    SemanticVersion Version,
    string TagName,
    string ReleasePageUrl,
    string MsiAssetName,
    string MsiDownloadUrl,
    string ChecksumsDownloadUrl,
    string ReleaseTitle,
    bool IsPreRelease = false)
{
    public bool SupportsVerifiedMsiUpgrade =>
        !string.IsNullOrWhiteSpace(MsiAssetName)
        && !string.IsNullOrWhiteSpace(MsiDownloadUrl)
        && !string.IsNullOrWhiteSpace(ChecksumsDownloadUrl);
}
