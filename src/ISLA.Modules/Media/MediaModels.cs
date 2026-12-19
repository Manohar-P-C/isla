namespace ISLA.Modules.Media;

/// <summary>
/// Normalized snapshot of the active Windows media session returned by <see cref="IWindowsMediaBackend"/>.
/// </summary>
public sealed record MediaBackendSessionState(
    bool IsBackendAvailable,
    bool HasSession,
    string? SourceApp,
    string Title,
    string Artist,
    string Album,
    bool IsPlaying,
    bool CanPlayPause,
    bool CanPrevious,
    bool CanNext,
    bool CanSeek,
    TimeSpan Position,
    TimeSpan Duration,
    byte[]? ArtworkBytes,
    string? StatusReason = null);

/// <summary>
/// Platform abstraction over Windows Global System Media Transport Controls (GSMTC).
/// </summary>
public interface IWindowsMediaBackend : IDisposable
{
    event EventHandler? SessionChanged;

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<MediaBackendSessionState> ReadCurrentStateAsync(CancellationToken cancellationToken = default);

    Task<bool> TogglePlayPauseAsync(CancellationToken cancellationToken = default);

    Task<bool> SkipPreviousAsync(CancellationToken cancellationToken = default);

    Task<bool> SkipNextAsync(CancellationToken cancellationToken = default);

    Task<bool> SeekToAsync(TimeSpan position, CancellationToken cancellationToken = default);
}
