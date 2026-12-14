using ISLA.Core.Settings;

namespace ISLA.Windows;

/// <summary>
/// Computes DPI-aware physical-pixel island coordinates clamped safely within the target display.
/// </summary>
public static class IslandPlacementCalculator
{
    public static int DipToPhysicalPixels(double dip, uint dpi)
    {
        double safeDpi = dpi == 0 ? 96.0 : dpi;
        return (int)Math.Round(dip * (safeDpi / 96.0), MidpointRounding.AwayFromZero);
    }

    public static PixelRect CalculateBounds(
        DisplayMonitorInfo monitor,
        IslandShellSettings settings,
        double widthDip,
        double heightDip)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(settings);

        int rawWidth = Math.Max(1, DipToPhysicalPixels(widthDip, monitor.DpiX));
        int rawHeight = Math.Max(1, DipToPhysicalPixels(heightDip, monitor.DpiY));

        int width = Math.Min(rawWidth, Math.Max(1, monitor.Bounds.Width));
        int height = Math.Min(rawHeight, Math.Max(1, monitor.Bounds.Height));

        double topMarginDip = settings.PlacementMode == IslandPlacementMode.TopEdgeNotch
            ? 0.0
            : Math.Max(0.0, settings.TopOffsetDip);

        int horizOffsetPx = DipToPhysicalPixels(settings.HorizontalOffsetDip, monitor.DpiX);
        int topOffsetPx = DipToPhysicalPixels(topMarginDip, monitor.DpiY);

        int centeredX = monitor.Bounds.X + (int)Math.Round((monitor.Bounds.Width - width) / 2.0, MidpointRounding.AwayFromZero) + horizOffsetPx;
        int idealY = monitor.Bounds.Y + topOffsetPx;

        int maxX = Math.Max(monitor.Bounds.X, monitor.Bounds.Right - width);
        int maxY = Math.Max(monitor.Bounds.Y, monitor.Bounds.Bottom - height);

        int clampedX = Math.Clamp(centeredX, monitor.Bounds.X, maxX);
        int clampedY = Math.Clamp(idealY, monitor.Bounds.Y, maxY);

        return new PixelRect(clampedX, clampedY, width, height);
    }

    public static bool IsCursorInTopTriggerZone(
        int cursorX,
        int cursorY,
        DisplayMonitorInfo monitor,
        IslandShellSettings settings,
        double triggerWidthDip = 220.0,
        double triggerHeightDip = 10.0)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(settings);

        int widthPx = Math.Max(1, DipToPhysicalPixels(triggerWidthDip, monitor.DpiX));
        int heightPx = Math.Max(2, DipToPhysicalPixels(triggerHeightDip, monitor.DpiY));
        int horizOffsetPx = DipToPhysicalPixels(settings.HorizontalOffsetDip, monitor.DpiX);

        int centerX = monitor.Bounds.X + (monitor.Bounds.Width / 2) + horizOffsetPx;
        int left = Math.Clamp(centerX - (widthPx / 2), monitor.Bounds.X, Math.Max(monitor.Bounds.X, monitor.Bounds.Right - widthPx));
        PixelRect triggerZone = new(left, monitor.Bounds.Y, Math.Min(widthPx, monitor.Bounds.Width), heightPx);

        return triggerZone.Contains(cursorX, cursorY);
    }
}
