using Xunit;

namespace ISLA.Windows.Tests;

public sealed class FullscreenDetectorTests
{
    [Fact]
    public void EvaluateForegroundBoundsDistinguishesFullscreenMaximizedAndShellWindows()
    {
        PixelRect monitorBounds = new(0, 0, 1920, 1080);
        PixelRect workArea = new(0, 0, 1920, 1032);

        ForegroundWindowAssessment desktop = FullscreenDetector.EvaluateForegroundBounds(
            monitorBounds, monitorBounds, workArea, "Progman", notificationStateFullscreen: false);
        Assert.False(desktop.IsFullscreenAppActive);
        Assert.False(desktop.IsMaximizedWindowActive);

        ForegroundWindowAssessment maximized = FullscreenDetector.EvaluateForegroundBounds(
            workArea, monitorBounds, workArea, "Chrome_WidgetWin_1", notificationStateFullscreen: false);
        Assert.False(maximized.IsFullscreenAppActive);
        Assert.True(maximized.IsMaximizedWindowActive);

        ForegroundWindowAssessment borderlessGame = FullscreenDetector.EvaluateForegroundBounds(
            monitorBounds, monitorBounds, workArea, "UnrealWindow", notificationStateFullscreen: false);
        Assert.True(borderlessGame.IsFullscreenAppActive);
        Assert.False(borderlessGame.IsMaximizedWindowActive);
    }
}
