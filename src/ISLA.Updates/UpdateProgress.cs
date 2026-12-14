namespace ISLA.Updates;

/// <summary>
/// Reports download and verification progress during an in-app update.
/// </summary>
public sealed record UpdateProgress(
    long DownloadedBytes,
    long? TotalBytes,
    string StatusMessage)
{
    public double? FractionComplete =>
        TotalBytes is > 0
            ? Math.Clamp((double)DownloadedBytes / TotalBytes.Value, 0.0, 1.0)
            : null;
}
