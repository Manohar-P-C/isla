namespace ISLA.Windows;

/// <summary>
/// Describes an attached Windows display monitor, its pixel bounds, and its effective DPI.
/// </summary>
public sealed record DisplayMonitorInfo(
    string DeviceName,
    bool IsPrimary,
    PixelRect Bounds,
    PixelRect WorkArea,
    uint DpiX,
    uint DpiY)
{
    public double ScaleFactor => DpiX <= 0 ? 1.0 : DpiX / 96.0;

    public string FriendlyLabel =>
        $"{DeviceName.Replace(@"\\.\", string.Empty, StringComparison.Ordinal)} ({Bounds.Width}x{Bounds.Height} @ {(int)Math.Round(ScaleFactor * 100)}%)"
        + (IsPrimary ? " — Primary" : string.Empty);
}
