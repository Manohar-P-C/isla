using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace ISLA.Windows;

/// <summary>
/// Consent-gated Win32 clipboard format listener bridge and foreground app identifier for ISLA.
/// </summary>
public interface IClipboardMonitorBridge
{
    event EventHandler? ClipboardUpdated;

    void EnableMonitoring();

    void DisableMonitoring();

    string? TryGetForegroundProcessName();
}

/// <summary>
/// Coordinates <c>AddClipboardFormatListener</c> / <c>WM_CLIPBOARDUPDATE</c> registration on the island HWND.
/// </summary>
public sealed unsafe class Win32ClipboardBridge : IClipboardMonitorBridge
{
    private readonly object _sync = new();
    private NativeIslandWindowController? _attachedController;
    private bool _monitoringEnabled;

    public event EventHandler? ClipboardUpdated;

    public void AttachController(NativeIslandWindowController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);

        lock (_sync)
        {
            if (_attachedController is not null)
            {
                _attachedController.ClipboardUpdated -= OnControllerClipboardUpdated;
            }

            _attachedController = controller;
            _attachedController.ClipboardUpdated += OnControllerClipboardUpdated;
            if (_monitoringEnabled)
            {
                _attachedController.SetClipboardMonitoring(true);
            }
        }
    }

    public void DetachController(NativeIslandWindowController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);

        lock (_sync)
        {
            if (ReferenceEquals(_attachedController, controller))
            {
                _attachedController.ClipboardUpdated -= OnControllerClipboardUpdated;
                _attachedController.SetClipboardMonitoring(false);
                _attachedController = null;
            }
        }
    }

    public void EnableMonitoring()
    {
        lock (_sync)
        {
            _monitoringEnabled = true;
            _attachedController?.SetClipboardMonitoring(true);
        }
    }

    public void DisableMonitoring()
    {
        lock (_sync)
        {
            _monitoringEnabled = false;
            _attachedController?.SetClipboardMonitoring(false);
        }
    }

    public string? TryGetForegroundProcessName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            HWND fg = PInvoke.GetForegroundWindow();
            if (fg.IsNull)
            {
                return null;
            }

            uint pid = 0;
            _ = PInvoke.GetWindowThreadProcessId(fg, &pid);
            if (pid == 0)
            {
                return null;
            }

            using Process process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private void OnControllerClipboardUpdated(object? sender, EventArgs e)
    {
        ClipboardUpdated?.Invoke(this, EventArgs.Empty);
    }
}
