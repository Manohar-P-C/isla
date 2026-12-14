using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace ISLA.Windows;

/// <summary>
/// Manages ISLA's Windows notification-area (system tray) icon and context menu without WinForms dependencies.
/// </summary>
public sealed unsafe class TrayIconController : IDisposable
{
    private const uint TrayCallbackMessage = 0x8000 + 101; // WM_APP + 101
    private const uint WmCommand = 0x0111;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmLButtonDblClk = 0x0203;
    private const uint WmRButtonUp = 0x0205;
    private const uint TrayIconId = 1;

    private const uint MenuCmdToggleIsland = 1001;
    private const uint MenuCmdOpenSettings = 1002;
    private const uint MenuCmdExitApp = 1003;

    private readonly HWND _ownerHwnd;
    private readonly string _iconPath;
    private readonly uint _taskbarCreatedMessage;
    private HICON _iconHandle;
    private SUBCLASSPROC? _subclassDelegate;
    private GCHandle _selfHandle;
    private bool _iconAdded;
    private bool _disposed;

    public TrayIconController(nint ownerHwnd, string iconPath)
    {
        if (ownerHwnd == 0)
        {
            throw new ArgumentException("Owner HWND cannot be zero.", nameof(ownerHwnd));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(iconPath);

        _ownerHwnd = new HWND(ownerHwnd);
        _iconPath = iconPath;
        _taskbarCreatedMessage = OperatingSystem.IsWindows() ? PInvoke.RegisterWindowMessage("TaskbarCreated") : 0;
        InstallSubclass();
        AddTrayIcon();
    }

    public event EventHandler? ToggleIslandRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? ExitRequested;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (OperatingSystem.IsWindows())
        {
            if (_iconAdded)
            {
                NOTIFYICONDATAW nid = CreateNotifyData();
                PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, in nid);
                _iconAdded = false;
            }

            if (!_iconHandle.IsNull)
            {
                PInvoke.DestroyIcon(_iconHandle);
                _iconHandle = HICON.Null;
            }

            if (_subclassDelegate is not null)
            {
                PInvoke.RemoveWindowSubclass(_ownerHwnd, _subclassDelegate, 2);
                _subclassDelegate = null;
            }
        }

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }
    }

    private void AddTrayIcon()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        if (_iconHandle.IsNull && File.Exists(_iconPath))
        {
            fixed (char* iconPathPtr = _iconPath)
            {
                HANDLE loaded = PInvoke.LoadImage(
                    HINSTANCE.Null,
                    iconPathPtr,
                    GDI_IMAGE_TYPE.IMAGE_ICON,
                    16,
                    16,
                    IMAGE_FLAGS.LR_LOADFROMFILE);
                if (!loaded.IsNull)
                {
                    _iconHandle = new HICON(loaded.Value);
                }
            }
        }

        NOTIFYICONDATAW nid = CreateNotifyData();
        nid.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_TIP;
        if (!_iconHandle.IsNull)
        {
            nid.uFlags |= NOTIFY_ICON_DATA_FLAGS.NIF_ICON;
            nid.hIcon = _iconHandle;
        }

        nid.uCallbackMessage = TrayCallbackMessage;
        nid.szTip = "ISLA Desktop Companion";

        _iconAdded = PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, in nid);
    }

    private NOTIFYICONDATAW CreateNotifyData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _ownerHwnd,
        uID = TrayIconId,
    };

    private void ShowContextMenu()
    {
        if (!OperatingSystem.IsWindows() || _disposed)
        {
            return;
        }

        HMENU rawMenu = PInvoke.CreatePopupMenu();
        if (rawMenu.IsNull)
        {
            return;
        }

        using DestroyMenuSafeHandle menu = new((nint)rawMenu.Value, ownsHandle: true);

        PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, MenuCmdToggleIsland, "Toggle Island");
        PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, MenuCmdOpenSettings, "Settings & Updates");
        PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
        PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, MenuCmdExitApp, "Exit ISLA");

        PInvoke.GetCursorPos(out System.Drawing.Point pt);
        PInvoke.SetForegroundWindow(_ownerHwnd);
        PInvoke.TrackPopupMenuEx(
            rawMenu,
            (uint)(TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON | TRACK_POPUP_MENU_FLAGS.TPM_BOTTOMALIGN),
            pt.X,
            pt.Y,
            _ownerHwnd,
            null);
    }

    private void InstallSubclass()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        _selfHandle = GCHandle.Alloc(this);
        _subclassDelegate = SubclassCallback;
        PInvoke.SetWindowSubclass(_ownerHwnd, _subclassDelegate, 2, (nuint)(nint)_selfHandle);
    }

    private static LRESULT SubclassCallback(
        HWND hWnd,
        uint uMsg,
        WPARAM wParam,
        LPARAM lParam,
        nuint uIdSubclass,
        nuint dwRefData)
    {
        if (dwRefData != 0 && GCHandle.FromIntPtr((nint)dwRefData).Target is TrayIconController controller)
        {
            if (controller._taskbarCreatedMessage != 0 && uMsg == controller._taskbarCreatedMessage)
            {
                controller.AddTrayIcon();
            }
            else if (uMsg == TrayCallbackMessage)
            {
                uint trayEvent = (uint)(lParam.Value & 0xFFFF);
                if (trayEvent is WmLButtonUp or WmLButtonDblClk)
                {
                    controller.OpenSettingsRequested?.Invoke(controller, EventArgs.Empty);
                }
                else if (trayEvent == WmRButtonUp)
                {
                    controller.ShowContextMenu();
                }

                return new LRESULT(0);
            }
            else if (uMsg == WmCommand)
            {
                uint cmdId = (uint)(wParam.Value & 0xFFFF);
                switch (cmdId)
                {
                    case MenuCmdToggleIsland:
                        controller.ToggleIslandRequested?.Invoke(controller, EventArgs.Empty);
                        return new LRESULT(0);
                    case MenuCmdOpenSettings:
                        controller.OpenSettingsRequested?.Invoke(controller, EventArgs.Empty);
                        return new LRESULT(0);
                    case MenuCmdExitApp:
                        controller.ExitRequested?.Invoke(controller, EventArgs.Empty);
                        return new LRESULT(0);
                }
            }
        }

        return PInvoke.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }
}
