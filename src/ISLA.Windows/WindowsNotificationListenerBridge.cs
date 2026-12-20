using System.Runtime.InteropServices;

namespace ISLA.Windows;

/// <summary>
/// Mirrored Windows notification record extracted from <c>UserNotificationListener</c>.
/// </summary>
public sealed record WindowsNotificationData(
    uint ExternalNotificationId,
    string SourceAppId,
    string SourceDisplayName,
    string Title,
    string Body,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Current capability and permission state of the Windows notification listener.
/// </summary>
public sealed record WindowsNotificationListenerState(
    bool IsSupported,
    bool IsAllowed,
    bool NeedsPermission,
    string StatusMessage);

/// <summary>
/// OS abstraction for probing, requesting permission, reading, and dismissing Windows notifications.
/// </summary>
public interface IWindowsNotificationBridge
{
    event EventHandler? NotificationsChanged;

    Task<WindowsNotificationListenerState> InitializeAsync(CancellationToken cancellationToken = default);

    Task<WindowsNotificationListenerState> RequestAccessAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WindowsNotificationData>> ReadCurrentNotificationsAsync(CancellationToken cancellationToken = default);

    Task<bool> TryDismissNotificationAsync(uint externalNotificationId, CancellationToken cancellationToken = default);
}

/// <summary>
/// WinRT <c>UserNotificationListener</c> adapter with graceful permission and unpackaged-host detection.
/// </summary>
public sealed class WindowsNotificationListenerBridge : IWindowsNotificationBridge, IDisposable
{
    private global::Windows.UI.Notifications.Management.UserNotificationListener? _listener;
    private WindowsNotificationListenerState _lastState = new(
        IsSupported: false,
        IsAllowed: false,
        NeedsPermission: false,
        StatusMessage: "Initializing Windows notification listener...");
    private bool _subscribed;
    private bool _disposed;

    public event EventHandler? NotificationsChanged;

    public Task<WindowsNotificationListenerState> InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            _lastState = new(false, false, false, "Windows notifications require Windows 10/11.");
            return Task.FromResult(_lastState);
        }

        ProbeListener();
        return Task.FromResult(_lastState);
    }

    public async Task<WindowsNotificationListenerState> RequestAccessAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows() || _disposed)
        {
            return _lastState;
        }

        try
        {
            _listener ??= global::Windows.UI.Notifications.Management.UserNotificationListener.Current;
            global::Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus status =
                await _listener.RequestAccessAsync().AsTask(cancellationToken).ConfigureAwait(false);
            _lastState = MapAccessStatus(status);
            EnsureSubscribedIfAllowed();
            return _lastState;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException or NotSupportedException)
        {
            _lastState = ClassifyListenerException(ex);
            return _lastState;
        }
    }

    public async Task<IReadOnlyList<WindowsNotificationData>> ReadCurrentNotificationsAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !_lastState.IsSupported || !_lastState.IsAllowed || _listener is null)
        {
            return [];
        }

        try
        {
            IReadOnlyList<global::Windows.UI.Notifications.UserNotification> raw =
                await _listener.GetNotificationsAsync(global::Windows.UI.Notifications.NotificationKinds.Toast)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);

            List<WindowsNotificationData> items = new(raw.Count);
            foreach (global::Windows.UI.Notifications.UserNotification entry in raw)
            {
                string sourceAppId = entry.AppInfo?.AppUserModelId ?? "windows.app";
                string displayName = entry.AppInfo?.DisplayInfo?.DisplayName ?? sourceAppId;
                ExtractTitleAndBody(entry, out string title, out string body);

                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
                {
                    continue;
                }

                items.Add(new WindowsNotificationData(
                    ExternalNotificationId: entry.Id,
                    SourceAppId: string.IsNullOrWhiteSpace(sourceAppId) ? displayName : sourceAppId,
                    SourceDisplayName: string.IsNullOrWhiteSpace(displayName) ? "Windows" : displayName,
                    Title: string.IsNullOrWhiteSpace(title) ? displayName : title,
                    Body: body,
                    CreatedUtc: entry.CreationTime.ToUniversalTime()));
            }

            return items;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            _lastState = ClassifyListenerException(ex);
            return [];
        }
    }

    public Task<bool> TryDismissNotificationAsync(uint externalNotificationId, CancellationToken cancellationToken = default)
    {
        if (_disposed || !_lastState.IsSupported || !_lastState.IsAllowed || _listener is null)
        {
            return Task.FromResult(false);
        }

        try
        {
            _listener.RemoveNotification(externalNotificationId);
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            return Task.FromResult(false);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_listener is not null && _subscribed)
        {
            try
            {
                _listener.NotificationChanged -= OnListenerNotificationChanged;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
            }

            _subscribed = false;
        }
    }

    private void ProbeListener()
    {
        try
        {
            _listener = global::Windows.UI.Notifications.Management.UserNotificationListener.Current;
            global::Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus status = _listener.GetAccessStatus();
            _lastState = MapAccessStatus(status);
            EnsureSubscribedIfAllowed();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException or NotSupportedException)
        {
            _lastState = ClassifyListenerException(ex);
        }
    }

    private void EnsureSubscribedIfAllowed()
    {
        if (_listener is not null && _lastState.IsAllowed && !_subscribed && !_disposed)
        {
            _listener.NotificationChanged += OnListenerNotificationChanged;
            _subscribed = true;
        }
    }

    private void OnListenerNotificationChanged(
        global::Windows.UI.Notifications.Management.UserNotificationListener sender,
        global::Windows.UI.Notifications.UserNotificationChangedEventArgs args)
    {
        if (!_disposed)
        {
            NotificationsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static WindowsNotificationListenerState MapAccessStatus(
        global::Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus status) =>
        status switch
        {
            global::Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Allowed => new(
                IsSupported: true,
                IsAllowed: true,
                NeedsPermission: false,
                StatusMessage: "Windows Action Center mirroring is active."),
            global::Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Denied => new(
                IsSupported: true,
                IsAllowed: false,
                NeedsPermission: true,
                StatusMessage: "Windows notification permission is denied. Enable Notification Access in Windows Privacy Settings."),
            _ => new(
                IsSupported: true,
                IsAllowed: false,
                NeedsPermission: true,
                StatusMessage: "Grant Windows Notification Access to mirror system toast notifications."),
        };

    private static WindowsNotificationListenerState ClassifyListenerException(Exception ex)
    {
        if (ex is UnauthorizedAccessException ||
            (ex is COMException com && ((uint)com.HResult == 0x80070005)))
        {
            return new(
                IsSupported: true,
                IsAllowed: false,
                NeedsPermission: true,
                StatusMessage: "Windows notification permission is required in Settings > Privacy > Notifications.");
        }

        return new(
            IsSupported: false,
            IsAllowed: false,
            NeedsPermission: false,
            StatusMessage: "Windows Action Center mirroring requires packaged app identity; ISLA internal alerts remain active.");
    }

    private static void ExtractTitleAndBody(
        global::Windows.UI.Notifications.UserNotification entry,
        out string title,
        out string body)
    {
        title = string.Empty;
        body = string.Empty;

        try
        {
            global::Windows.UI.Notifications.NotificationBinding? toastBinding =
                entry.Notification?.Visual?.GetBinding(global::Windows.UI.Notifications.KnownNotificationBindings.ToastGeneric);
            if (toastBinding is null)
            {
                return;
            }

            IReadOnlyList<global::Windows.UI.Notifications.AdaptiveNotificationText> textElements = toastBinding.GetTextElements();
            if (textElements.Count == 0)
            {
                return;
            }

            title = textElements[0].Text?.Trim() ?? string.Empty;
            if (textElements.Count > 1)
            {
                body = string.Join(
                    " — ",
                    textElements.Skip(1).Select(t => t.Text?.Trim()).Where(s => !string.IsNullOrWhiteSpace(s)));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // Ignore malformed notification visuals from third-party apps safely.
        }
    }
}
