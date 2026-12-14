using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;

namespace ISLA.Windows;

public interface IDisplayMonitorService
{
    IReadOnlyList<DisplayMonitorInfo> GetMonitors();

    DisplayMonitorInfo? GetTargetMonitor(string? preferredDeviceName);

    DisplayMonitorInfo? GetMonitorForWindow(nint hwnd);
}

/// <summary>
/// Enumerates Windows displays and per-monitor DPI values using Win32 and SHCore APIs.
/// </summary>
public sealed unsafe class DisplayMonitorService : IDisplayMonitorService
{
    public IReadOnlyList<DisplayMonitorInfo> GetMonitors()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        List<DisplayMonitorInfo> monitors = [];
        MONITORENUMPROC callback = (hMonitor, hdc, lprcMonitor, dwData) =>
        {
            DisplayMonitorInfo? info = ReadMonitorInfo(hMonitor);
            if (info is not null)
            {
                monitors.Add(info);
            }

            return true;
        };

        BOOL success = PInvoke.EnumDisplayMonitors(
            HDC.Null,
            (RECT?)null,
            callback,
            default);

        GC.KeepAlive(callback);

        if (!success)
        {
            return monitors;
        }

        monitors.Sort(static (a, b) =>
        {
            int primaryCmp = b.IsPrimary.CompareTo(a.IsPrimary);
            if (primaryCmp != 0)
            {
                return primaryCmp;
            }

            int xCmp = a.Bounds.X.CompareTo(b.Bounds.X);
            return xCmp != 0 ? xCmp : a.Bounds.Y.CompareTo(b.Bounds.Y);
        });

        return monitors;
    }

    public DisplayMonitorInfo? GetTargetMonitor(string? preferredDeviceName)
    {
        IReadOnlyList<DisplayMonitorInfo> monitors = GetMonitors();
        if (monitors.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferredDeviceName))
        {
            DisplayMonitorInfo? match = monitors.FirstOrDefault(m =>
                string.Equals(m.DeviceName, preferredDeviceName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return monitors.FirstOrDefault(static m => m.IsPrimary) ?? monitors[0];
    }

    public DisplayMonitorInfo? GetMonitorForWindow(nint hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0)
        {
            return null;
        }

        HMONITOR hMonitor = PInvoke.MonitorFromWindow(
            new HWND(hwnd),
            MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);

        return hMonitor.IsNull ? null : ReadMonitorInfo(hMonitor);
    }

    private static DisplayMonitorInfo? ReadMonitorInfo(HMONITOR hMonitor)
    {
        const uint MonitorInfoFPrimary = 1;
        MONITORINFOEXW info = default;
        info.monitorInfo.cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>();

        if (!PInvoke.GetMonitorInfo(hMonitor, (MONITORINFO*)&info))
        {
            return null;
        }

        uint dpiX = 96;
        uint dpiY = 96;
        HRESULT dpiHr = PInvoke.GetDpiForMonitor(hMonitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out uint x, out uint y);
        if (dpiHr.Succeeded && x > 0 && y > 0)
        {
            dpiX = x;
            dpiY = y;
        }

        RECT rc = info.monitorInfo.rcMonitor;
        RECT work = info.monitorInfo.rcWork;
        bool isPrimary = (info.monitorInfo.dwFlags & MonitorInfoFPrimary) != 0;
        string deviceName = info.szDevice.ToString().TrimEnd('\0');

        return new DisplayMonitorInfo(
            deviceName,
            isPrimary,
            new PixelRect(rc.left, rc.top, rc.right - rc.left, rc.bottom - rc.top),
            new PixelRect(work.left, work.top, work.right - work.left, work.bottom - work.top),
            dpiX,
            dpiY);
    }
}
