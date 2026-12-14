using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace ISLA.Windows;

public sealed record ForegroundWindowAssessment(
    bool IsFullscreenAppActive,
    bool IsMaximizedWindowActive,
    string? ForegroundClassName);

public interface IFullscreenDetector
{
    ForegroundWindowAssessment EvaluateCurrentState(nint ignoredOwnHwnd = 0);
}

/// <summary>
/// Detects fullscreen and maximized applications using supported Windows shell and bounds queries.
/// </summary>
public sealed unsafe class FullscreenDetector(IDisplayMonitorService monitorService) : IFullscreenDetector
{
    private static readonly string[] IgnoredShellClasses =
    [
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
    ];

    public ForegroundWindowAssessment EvaluateCurrentState(nint ignoredOwnHwnd = 0)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new ForegroundWindowAssessment(false, false, null);
        }

        bool notificationFullscreen = false;
        if (PInvoke.SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE state).Succeeded)
        {
            notificationFullscreen = state is QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
                or QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                or QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
        }

        HWND fgHwnd = PInvoke.GetForegroundWindow();
        if (fgHwnd.IsNull || (nint)fgHwnd.Value == ignoredOwnHwnd)
        {
            return new ForegroundWindowAssessment(notificationFullscreen, false, null);
        }

        char* classBuffer = stackalloc char[256];
        int len = PInvoke.GetClassName(fgHwnd, new PWSTR(classBuffer), 256);
        string className = len > 0 ? new string(classBuffer, 0, len) : string.Empty;

        if (!PInvoke.GetWindowRect(fgHwnd, out RECT rect))
        {
            return new ForegroundWindowAssessment(notificationFullscreen, false, className);
        }

        DisplayMonitorInfo? monitor = monitorService.GetMonitorForWindow((nint)fgHwnd.Value);
        if (monitor is null)
        {
            return new ForegroundWindowAssessment(notificationFullscreen, false, className);
        }

        PixelRect fgBounds = new(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top);
        bool isZoomed = PInvoke.IsZoomed(fgHwnd);
        nint rawStyle = PInvoke.GetWindowLongPtr(fgHwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        long captionMask = (long)WINDOW_STYLE.WS_CAPTION;
        bool hasCaptionStyle = ((long)rawStyle & captionMask) == captionMask;

        return EvaluateForegroundBounds(
            fgBounds,
            monitor.Bounds,
            monitor.WorkArea,
            className,
            notificationFullscreen,
            isZoomed,
            hasCaptionStyle);
    }

    public static ForegroundWindowAssessment EvaluateForegroundBounds(
        PixelRect foregroundBounds,
        PixelRect monitorBounds,
        PixelRect workArea,
        string? className,
        bool notificationStateFullscreen,
        bool isZoomed = false,
        bool hasCaptionStyle = false)
    {
        bool isShellClass = !string.IsNullOrWhiteSpace(className) &&
            IgnoredShellClasses.Any(c => string.Equals(c, className, StringComparison.OrdinalIgnoreCase));

        if (isShellClass)
        {
            return new ForegroundWindowAssessment(false, false, className);
        }

        if (notificationStateFullscreen)
        {
            return new ForegroundWindowAssessment(true, false, className);
        }

        // Standard maximized desktop windows (including browsers when taskbar auto-hide makes workArea == monitorBounds)
        // retain WS_CAPTION + WS_MAXIMIZE even when their DWM resize overhang extends beyond monitorBounds.
        if (isZoomed && hasCaptionStyle)
        {
            return new ForegroundWindowAssessment(false, true, className);
        }

        bool coversMonitor = foregroundBounds.Width > 0
            && foregroundBounds.Height > 0
            && foregroundBounds.X <= monitorBounds.X
            && foregroundBounds.Y <= monitorBounds.Y
            && foregroundBounds.Right >= monitorBounds.Right
            && foregroundBounds.Bottom >= monitorBounds.Bottom;

        if (coversMonitor)
        {
            return new ForegroundWindowAssessment(true, false, className);
        }

        bool matchesWorkArea = foregroundBounds.Width > 0
            && foregroundBounds.Height > 0
            && foregroundBounds.X <= workArea.X
            && foregroundBounds.Y <= workArea.Y
            && foregroundBounds.Right >= workArea.Right
            && foregroundBounds.Bottom >= workArea.Bottom;

        return new ForegroundWindowAssessment(false, matchesWorkArea || isZoomed, className);
    }
}
