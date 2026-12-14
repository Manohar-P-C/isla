using ISLA.Core.Settings;
using Xunit;

namespace ISLA.Windows.Tests;

public sealed class IslandPlacementCalculatorTests
{
    [Fact]
    public void CalculateBoundsCentersAcrossMixedDpiMonitorsAndRespectsNotchVsFloating()
    {
        DisplayMonitorInfo highDpiSecondary = new(
            @"\\.\DISPLAY2",
            IsPrimary: false,
            Bounds: new PixelRect(-1920, 0, 1920, 1080),
            WorkArea: new PixelRect(-1920, 0, 1920, 1040),
            DpiX: 144, // 150%
            DpiY: 144);

        IslandShellSettings notchSettings = new()
        {
            PlacementMode = IslandPlacementMode.TopEdgeNotch,
            TopOffsetDip = 8.0,
        };

        PixelRect notchRect = IslandPlacementCalculator.CalculateBounds(highDpiSecondary, notchSettings, 160, 32);
        Assert.Equal(240, notchRect.Width);
        Assert.Equal(48, notchRect.Height);
        Assert.Equal(-1920 + ((1920 - 240) / 2), notchRect.X);
        Assert.Equal(0, notchRect.Y);

        IslandShellSettings floatingSettings = notchSettings with
        {
            PlacementMode = IslandPlacementMode.Floating,
            TopOffsetDip = 8.0,
            HorizontalOffsetDip = 20.0,
        };

        PixelRect floatingRect = IslandPlacementCalculator.CalculateBounds(highDpiSecondary, floatingSettings, 160, 32);
        Assert.Equal(12, floatingRect.Y);
        Assert.Equal(-1920 + ((1920 - 240) / 2) + 30, floatingRect.X);
    }

    [Fact]
    public void CalculateBoundsClampsWithinMonitorBoundsAfterResolutionShrink()
    {
        DisplayMonitorInfo smallMonitor = new(
            @"\\.\DISPLAY1",
            IsPrimary: true,
            Bounds: new PixelRect(0, 0, 800, 600),
            WorkArea: new PixelRect(0, 0, 800, 560),
            DpiX: 96,
            DpiY: 96);

        IslandShellSettings extremeOffset = new()
        {
            PlacementMode = IslandPlacementMode.Floating,
            HorizontalOffsetDip = 5000.0,
            TopOffsetDip = 4000.0,
        };

        PixelRect clamped = IslandPlacementCalculator.CalculateBounds(smallMonitor, extremeOffset, 200, 40);
        Assert.Equal(600, clamped.X);
        Assert.Equal(560, clamped.Y);
        Assert.Equal(200, clamped.Width);
        Assert.Equal(40, clamped.Height);
    }

    [Fact]
    public void IsCursorInTopTriggerZoneDetectsTopEdgeHoverWithOffset()
    {
        DisplayMonitorInfo monitor = new(
            @"\\.\DISPLAY1",
            IsPrimary: true,
            Bounds: new PixelRect(0, 0, 1280, 800),
            WorkArea: new PixelRect(0, 0, 1280, 760),
            DpiX: 96,
            DpiY: 96);

        IslandShellSettings settings = new() { HorizontalOffsetDip = 0 };

        Assert.True(IslandPlacementCalculator.IsCursorInTopTriggerZone(640, 2, monitor, settings));
        Assert.False(IslandPlacementCalculator.IsCursorInTopTriggerZone(640, 40, monitor, settings));
        Assert.False(IslandPlacementCalculator.IsCursorInTopTriggerZone(50, 2, monitor, settings));
    }
}
