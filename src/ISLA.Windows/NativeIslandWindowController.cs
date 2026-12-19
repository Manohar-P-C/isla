using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Controls;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace ISLA.Windows;

/// <summary>
/// Manages Win32 extended styles, DWM transparent framing, Z-order, hotkeys, and system display/power events for the island HWND.
/// </summary>
public sealed unsafe class NativeIslandWindowController : IDisposable
{
    private const uint WmMouseActivate = 0x0021;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmClipboardUpdate = 0x031D;
    private const uint WmDpiChanged = 0x02E0;
    private const uint WmSettingChange = 0x001A;
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmHotKey = 0x0312;

    private const nint MaNoActivate = 3;
    private const nuint PbtApmResumeSuspend = 0x0007;
    private const nuint PbtApmResumeAutomatic = 0x0012;
    private const uint DwmwaColorNone = 0xFFFFFFFE;
    private const uint DwmBbEnable = 0x00000001;
    private const uint DwmBbBlurRegion = 0x00000002;
    private const int ToggleHotKeyId = 0x4953; // "IS"
    private const uint VkI = 0x49;

    private readonly HWND _hwnd;
    private HWND _previousForegroundHwnd;
    private SUBCLASSPROC? _subclassDelegate;
    private GCHandle _selfHandle;
    private bool _hotKeyRegistered;
    private bool _clipboardListening;
    private bool _disposed;

    public NativeIslandWindowController(nint hwnd)
    {
        if (hwnd == 0)
        {
            throw new ArgumentException("Window handle cannot be zero.", nameof(hwnd));
        }

        _hwnd = new HWND(hwnd);
        InstallSubclass();
    }

    public bool AllowActivation { get; set; }

    public event EventHandler? EnvironmentChanged;
    public event EventHandler? ToggleHotKeyPressed;
    public event EventHandler? ClipboardUpdated;

    public void ConfigureTransparentOverlayStyles()
    {
        if (!OperatingSystem.IsWindows() || _disposed)
        {
            return;
        }

        ApplyExtendedStyles();
        ApplyDwmTransparency();
        EnsureTopMost(activate: false);
    }

    public void ApplyPlacement(PixelRect bounds, bool ensureTopMost = true)
    {
        if (!OperatingSystem.IsWindows() || _disposed)
        {
            return;
        }

        SET_WINDOW_POS_FLAGS flags = SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;
        if (!ensureTopMost)
        {
            flags |= SET_WINDOW_POS_FLAGS.SWP_NOZORDER;
        }

        PInvoke.SetWindowPos(
            _hwnd,
            ensureTopMost ? new HWND(-1) : HWND.Null,
            bounds.X,
            bounds.Y,
            bounds.Width,
            bounds.Height,
            flags);
    }

    public void EnsureTopMost(bool activate)
    {
        if (!OperatingSystem.IsWindows() || _disposed)
        {
            return;
        }

        SET_WINDOW_POS_FLAGS flags = SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE;
        if (!activate)
        {
            flags |= SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;
        }

        PInvoke.SetWindowPos(_hwnd, new HWND(-1), 0, 0, 0, 0, flags);
    }

    public void EnsureTopMostIfNeeded()
    {
        if (!OperatingSystem.IsWindows() || _disposed)
        {
            return;
        }

        nint currentEx = PInvoke.GetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        long topMostMask = (long)WINDOW_EX_STYLE.WS_EX_TOPMOST;
        if (((long)currentEx & topMostMask) == 0)
        {
            EnsureTopMost(activate: false);
        }
    }

    public void SetAllowActivation(bool allowActivation)
    {
        if (AllowActivation == allowActivation || !OperatingSystem.IsWindows() || _disposed)
        {
            AllowActivation = allowActivation;
            return;
        }

        AllowActivation = allowActivation;
        UpdateActivationStyle();
        if (allowActivation)
        {
            HWND currentFg = PInvoke.GetForegroundWindow();
            if (!currentFg.IsNull && currentFg != _hwnd)
            {
                _previousForegroundHwnd = currentFg;
            }

            PInvoke.SetForegroundWindow(_hwnd);
        }
        else if (!_previousForegroundHwnd.IsNull)
        {
            HWND prev = _previousForegroundHwnd;
            _previousForegroundHwnd = HWND.Null;
            if (PInvoke.GetForegroundWindow() == _hwnd && PInvoke.IsWindow(prev))
            {
                PInvoke.SetForegroundWindow(prev);
            }
        }
    }

    public bool TryRegisterToggleHotKey()
    {
        if (!OperatingSystem.IsWindows() || _disposed || _hotKeyRegistered)
        {
            return _hotKeyRegistered;
        }

        HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL |
            HOT_KEY_MODIFIERS.MOD_ALT |
            HOT_KEY_MODIFIERS.MOD_NOREPEAT;

        _hotKeyRegistered = PInvoke.RegisterHotKey(_hwnd, ToggleHotKeyId, modifiers, VkI);
        return _hotKeyRegistered;
    }

    public bool SetClipboardMonitoring(bool enable)
    {
        if (!OperatingSystem.IsWindows() || _disposed)
        {
            return false;
        }

        if (enable == _clipboardListening)
        {
            return _clipboardListening;
        }

        if (enable)
        {
            _clipboardListening = PInvoke.AddClipboardFormatListener(_hwnd);
        }
        else
        {
            PInvoke.RemoveClipboardFormatListener(_hwnd);
            _clipboardListening = false;
        }

        return _clipboardListening;
    }

    public static bool TryGetCursorPosition(out int x, out int y)
    {
        if (OperatingSystem.IsWindows() && PInvoke.GetCursorPos(out System.Drawing.Point pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    public bool IsCursorOverWindow(PixelRect windowBounds)
    {
        if (!OperatingSystem.IsWindows() || _disposed || windowBounds.Width <= 0 || windowBounds.Height <= 0)
        {
            return false;
        }

        if (!TryGetCursorPosition(out int cx, out int cy))
        {
            return false;
        }

        if (cx < windowBounds.X || cx >= windowBounds.Right || cy < windowBounds.Y || cy >= windowBounds.Bottom)
        {
            return false;
        }

        HWND hit = PInvoke.WindowFromPoint(new System.Drawing.Point(cx, cy));
        return !hit.IsNull && (hit == _hwnd || PInvoke.IsChild(_hwnd, hit));
    }

    public static bool IsSystemReducedMotionEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        BOOL animationsEnabled = true;
        if (PInvoke.SystemParametersInfo(
                SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETCLIENTAREAANIMATION,
                0,
                &animationsEnabled,
                0))
        {
            return !animationsEnabled;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (OperatingSystem.IsWindows())
        {
            if (_clipboardListening)
            {
                PInvoke.RemoveClipboardFormatListener(_hwnd);
                _clipboardListening = false;
            }

            if (_hotKeyRegistered)
            {
                PInvoke.UnregisterHotKey(_hwnd, ToggleHotKeyId);
                _hotKeyRegistered = false;
            }

            if (_subclassDelegate is not null)
            {
                PInvoke.RemoveWindowSubclass(_hwnd, _subclassDelegate, 1);
                _subclassDelegate = null;
            }
        }

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }
    }

    private void ApplyExtendedStyles()
    {
        nint currentStyle = PInvoke.GetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        long style = currentStyle;
        style &= ~(long)(WINDOW_STYLE.WS_CAPTION | WINDOW_STYLE.WS_THICKFRAME | WINDOW_STYLE.WS_SYSMENU | WINDOW_STYLE.WS_BORDER | WINDOW_STYLE.WS_DLGFRAME);
        style |= (long)WINDOW_STYLE.WS_POPUP;
        PInvoke.SetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE, (nint)style);

        nint currentEx = PInvoke.GetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        long ex = currentEx;
        ex |= (long)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW;
        ex &= ~(long)(WINDOW_EX_STYLE.WS_EX_APPWINDOW | WINDOW_EX_STYLE.WS_EX_WINDOWEDGE | WINDOW_EX_STYLE.WS_EX_CLIENTEDGE);

        if (AllowActivation)
        {
            ex &= ~(long)WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        }
        else
        {
            ex |= (long)WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        }

        PInvoke.SetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)ex);
        PInvoke.SetWindowPos(
            _hwnd,
            HWND.Null,
            0,
            0,
            0,
            0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE |
            SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
            SET_WINDOW_POS_FLAGS.SWP_NOZORDER |
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
            SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
    }

    private void UpdateActivationStyle()
    {
        nint currentEx = PInvoke.GetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        long ex = currentEx;

        if (AllowActivation)
        {
            ex &= ~(long)WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        }
        else
        {
            ex |= (long)WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        }

        if (ex != currentEx)
        {
            PInvoke.SetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)ex);
        }
    }

    private void ApplyDwmTransparency()
    {
        uint cornerPref = (uint)DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_DONOTROUND;
        PInvoke.DwmSetWindowAttribute(
            _hwnd,
            DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE,
            &cornerPref,
            sizeof(uint));

        uint noBorder = DwmwaColorNone;
        PInvoke.DwmSetWindowAttribute(
            _hwnd,
            DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR,
            &noBorder,
            sizeof(uint));

        MARGINS margins = new()
        {
            cxLeftWidth = -1,
            cxRightWidth = -1,
            cyTopHeight = -1,
            cyBottomHeight = -1,
        };
        PInvoke.DwmExtendFrameIntoClientArea(_hwnd, in margins);

        HRGN region = PInvoke.CreateRectRgn(-2, -2, -1, -1);
        if (!region.IsNull)
        {
            try
            {
                DWM_BLURBEHIND blurBehind = new()
                {
                    dwFlags = DwmBbEnable | DwmBbBlurRegion,
                    fEnable = true,
                    hRgnBlur = region,
                };
                PInvoke.DwmEnableBlurBehindWindow(_hwnd, in blurBehind);
            }
            finally
            {
                PInvoke.DeleteObject(region);
            }
        }
    }

    private void InstallSubclass()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        _selfHandle = GCHandle.Alloc(this);
        _subclassDelegate = SubclassCallback;
        PInvoke.SetWindowSubclass(_hwnd, _subclassDelegate, 1, (nuint)(nint)_selfHandle);
    }

    private static LRESULT SubclassCallback(
        HWND hWnd,
        uint uMsg,
        WPARAM wParam,
        LPARAM lParam,
        nuint uIdSubclass,
        nuint dwRefData)
    {
        if (dwRefData != 0 && GCHandle.FromIntPtr((nint)dwRefData).Target is NativeIslandWindowController controller)
        {
            if (uMsg == WmMouseActivate && !controller.AllowActivation)
            {
                return new LRESULT(MaNoActivate);
            }

            if (uMsg == WmHotKey && wParam.Value == (nuint)ToggleHotKeyId)
            {
                controller.ToggleHotKeyPressed?.Invoke(controller, EventArgs.Empty);
                return new LRESULT(0);
            }

            if (uMsg == WmClipboardUpdate)
            {
                controller.ClipboardUpdated?.Invoke(controller, EventArgs.Empty);
                return new LRESULT(0);
            }

            if (uMsg is WmDisplayChange or WmDpiChanged or WmSettingChange ||
                (uMsg == WmPowerBroadcast && (wParam.Value == PbtApmResumeAutomatic || wParam.Value == PbtApmResumeSuspend)))
            {
                controller.EnvironmentChanged?.Invoke(controller, EventArgs.Empty);
            }
        }

        return PInvoke.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }
}
