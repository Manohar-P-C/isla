using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace ISLA.Modules.Media;

/// <summary>
/// WinRT GlobalSystemMediaTransportControls backend detecting active Windows players (Spotify, Chrome, Edge, VLC, etc.).
/// </summary>
public sealed class WindowsMediaBackend : IWindowsMediaBackend
{
    private const uint MaxArtworkBytes = 2 * 1024 * 1024;

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private string? _lastThumbnailTrackKey;
    private byte[]? _cachedArtworkBytes;
    private bool _backendUnavailable;
    private string? _unavailableReason;
    private bool _disposed;

    public event EventHandler? SessionChanged;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _manager is not null)
        {
            return;
        }

        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_manager is null)
            {
                _backendUnavailable = true;
                _unavailableReason = "Windows media session manager returned unavailable.";
                return;
            }

            _manager.CurrentSessionChanged += OnManagerCurrentSessionChanged;
            _manager.SessionsChanged += OnManagerSessionsChanged;
            AttachToSession(ResolvePreferredSession(_manager));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _backendUnavailable = true;
            _unavailableReason = ex.Message;
        }
    }

    public async Task<MediaBackendSessionState> ReadCurrentStateAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _backendUnavailable || _manager is null)
        {
            return new MediaBackendSessionState(
                IsBackendAvailable: !_backendUnavailable,
                HasSession: false,
                SourceApp: null,
                Title: string.Empty,
                Artist: string.Empty,
                Album: string.Empty,
                IsPlaying: false,
                CanPlayPause: false,
                CanPrevious: false,
                CanNext: false,
                CanSeek: false,
                Position: TimeSpan.Zero,
                Duration: TimeSpan.Zero,
                ArtworkBytes: null,
                StatusReason: _unavailableReason);
        }

        GlobalSystemMediaTransportControlsSession? session = _currentSession ?? ResolvePreferredSession(_manager);
        AttachToSession(session);
        if (session is null)
        {
            return new MediaBackendSessionState(
                IsBackendAvailable: true,
                HasSession: false,
                SourceApp: null,
                Title: string.Empty,
                Artist: string.Empty,
                Album: string.Empty,
                IsPlaying: false,
                CanPlayPause: false,
                CanPrevious: false,
                CanNext: false,
                CanSeek: false,
                Position: TimeSpan.Zero,
                Duration: TimeSpan.Zero,
                ArtworkBytes: null);
        }

        try
        {
            GlobalSystemMediaTransportControlsSessionMediaProperties? props = await session.TryGetMediaPropertiesAsync();
            GlobalSystemMediaTransportControlsSessionPlaybackInfo playback = session.GetPlaybackInfo();
            GlobalSystemMediaTransportControlsSessionTimelineProperties timeline = session.GetTimelineProperties();

            string title = props?.Title?.Trim() ?? string.Empty;
            string artist = props?.Artist?.Trim() ?? string.Empty;
            string album = props?.AlbumTitle?.Trim() ?? string.Empty;
            string sourceApp = FormatAppName(session.SourceAppUserModelId);

            if (string.IsNullOrWhiteSpace(title))
            {
                title = string.IsNullOrWhiteSpace(sourceApp) ? "Active Media" : sourceApp;
            }

            string trackKey = $"{sourceApp}|{title}|{artist}|{album}";
            byte[]? artwork = _cachedArtworkBytes;
            if (!string.Equals(trackKey, _lastThumbnailTrackKey, StringComparison.Ordinal))
            {
                artwork = await ReadThumbnailAsync(props?.Thumbnail, cancellationToken).ConfigureAwait(false);
                _lastThumbnailTrackKey = trackKey;
                _cachedArtworkBytes = artwork;
            }

            GlobalSystemMediaTransportControlsSessionPlaybackControls controls = playback.Controls;
            bool isPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            bool canPlayPause = controls.IsPlayEnabled || controls.IsPauseEnabled || controls.IsPlayPauseToggleEnabled;
            TimeSpan duration = timeline.EndTime > timeline.StartTime
                ? timeline.EndTime - timeline.StartTime
                : TimeSpan.Zero;
            TimeSpan position = timeline.Position >= timeline.StartTime
                ? timeline.Position - timeline.StartTime
                : TimeSpan.Zero;
            if (duration > TimeSpan.Zero && position > duration)
            {
                position = duration;
            }

            return new MediaBackendSessionState(
                IsBackendAvailable: true,
                HasSession: true,
                SourceApp: sourceApp,
                Title: title,
                Artist: artist,
                Album: album,
                IsPlaying: isPlaying,
                CanPlayPause: canPlayPause,
                CanPrevious: controls.IsPreviousEnabled,
                CanNext: controls.IsNextEnabled,
                CanSeek: controls.IsPlaybackPositionEnabled && duration > TimeSpan.Zero,
                Position: position,
                Duration: duration,
                ArtworkBytes: artwork);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new MediaBackendSessionState(
                IsBackendAvailable: true,
                HasSession: false,
                SourceApp: null,
                Title: string.Empty,
                Artist: string.Empty,
                Album: string.Empty,
                IsPlaying: false,
                CanPlayPause: false,
                CanPrevious: false,
                CanNext: false,
                CanSeek: false,
                Position: TimeSpan.Zero,
                Duration: TimeSpan.Zero,
                ArtworkBytes: null,
                StatusReason: ex.Message);
        }
    }

    public async Task<bool> TogglePlayPauseAsync(CancellationToken cancellationToken = default)
    {
        GlobalSystemMediaTransportControlsSession? session = _currentSession;
        if (session is null)
        {
            return false;
        }

        return await session.TryTogglePlayPauseAsync();
    }

    public async Task<bool> SkipPreviousAsync(CancellationToken cancellationToken = default)
    {
        GlobalSystemMediaTransportControlsSession? session = _currentSession;
        if (session is null)
        {
            return false;
        }

        return await session.TrySkipPreviousAsync();
    }

    public async Task<bool> SkipNextAsync(CancellationToken cancellationToken = default)
    {
        GlobalSystemMediaTransportControlsSession? session = _currentSession;
        if (session is null)
        {
            return false;
        }

        return await session.TrySkipNextAsync();
    }

    public async Task<bool> SeekToAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        GlobalSystemMediaTransportControlsSession? session = _currentSession;
        if (session is null)
        {
            return false;
        }

        GlobalSystemMediaTransportControlsSessionTimelineProperties timeline = session.GetTimelineProperties();
        long targetTicks = (timeline.StartTime + position).Ticks;
        return await session.TryChangePlaybackPositionAsync(targetTicks);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetachCurrentSession();
        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnManagerCurrentSessionChanged;
            _manager.SessionsChanged -= OnManagerSessionsChanged;
            _manager = null;
        }
    }

    private static GlobalSystemMediaTransportControlsSession? ResolvePreferredSession(
        GlobalSystemMediaTransportControlsSessionManager manager)
    {
        GlobalSystemMediaTransportControlsSession? current = manager.GetCurrentSession();
        if (current is not null)
        {
            return current;
        }

        IReadOnlyList<GlobalSystemMediaTransportControlsSession> all = manager.GetSessions();
        return all.Count > 0 ? all[0] : null;
    }

    private void AttachToSession(GlobalSystemMediaTransportControlsSession? next)
    {
        if (ReferenceEquals(_currentSession, next))
        {
            return;
        }

        DetachCurrentSession();
        _currentSession = next;
        _lastThumbnailTrackKey = null;
        _cachedArtworkBytes = null;

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += OnSessionDataChanged;
            _currentSession.PlaybackInfoChanged += OnSessionDataChanged;
            _currentSession.TimelinePropertiesChanged += OnSessionDataChanged;
        }
    }

    private void DetachCurrentSession()
    {
        if (_currentSession is null)
        {
            return;
        }

        _currentSession.MediaPropertiesChanged -= OnSessionDataChanged;
        _currentSession.PlaybackInfoChanged -= OnSessionDataChanged;
        _currentSession.TimelinePropertiesChanged -= OnSessionDataChanged;
        _currentSession = null;
    }

    private void OnManagerCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachToSession(ResolvePreferredSession(sender));
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnManagerSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        AttachToSession(ResolvePreferredSession(sender));
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSessionDataChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static async Task<byte[]?> ReadThumbnailAsync(
        IRandomAccessStreamReference? thumbnail,
        CancellationToken cancellationToken)
    {
        if (thumbnail is null)
        {
            return null;
        }

        try
        {
            using IRandomAccessStreamWithContentType stream = await thumbnail.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > MaxArtworkBytes)
            {
                return null;
            }

            byte[] buffer = new byte[(int)stream.Size];
            await stream.ReadAsync(buffer.AsBuffer(), (uint)buffer.Length, InputStreamOptions.None)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);
            return buffer;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static string FormatAppName(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid))
        {
            return string.Empty;
        }

        string trimmed = aumid.Trim();
        int bangIndex = trimmed.IndexOf('!', StringComparison.Ordinal);
        if (bangIndex > 0)
        {
            trimmed = trimmed[..bangIndex];
        }

        int exeIndex = trimmed.LastIndexOf('\\');
        if (exeIndex >= 0 && exeIndex + 1 < trimmed.Length)
        {
            trimmed = trimmed[(exeIndex + 1)..];
        }

        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed;
    }
}
