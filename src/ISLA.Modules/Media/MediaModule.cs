using System.Globalization;
using ISLA.Core.Modules;
using Microsoft.Extensions.Logging;

namespace ISLA.Modules.Media;

/// <summary>
/// ISLA Media module exposing active Windows media session metadata, artwork, transport controls, and seekable progress.
/// </summary>
public sealed partial class MediaModule : IIslaModule, IDisposable
{
    public const string ModuleId = "isla.media";
    public const string PlayPauseActionId = "play-pause";
    public const string PreviousActionId = "previous";
    public const string NextActionId = "next";
    public const string RefreshActionId = "refresh";
    public const string SeekActionPrefix = "seek:";

    internal const string LicensedLyricsNote = "Lyrics display disabled pending licensed provider review.";

    private readonly IWindowsMediaBackend _backend;
    private readonly TimeProvider _timeProvider;
    private IModuleContext? _context;
    private ModulePresentationSnapshot _snapshot;
    private MediaBackendSessionState? _lastBackendState;
    private DateTimeOffset _lastSampleTimeUtc;
    private CancellationTokenSource? _tickCts;
    private bool _disposed;

    public MediaModule(IWindowsMediaBackend backend, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        _backend = backend;
        _timeProvider = timeProvider ?? TimeProvider.System;
        Descriptor = new ModuleDescriptor(
            Id: ModuleId,
            DisplayName: "Media",
            Description: "Windows media session metadata, artwork, playback controls, and progress timeline.",
            Glyph: "Media",
            DefaultOrder: 10,
            EnabledByDefault: true);

        _snapshot = ModulePresentationSnapshot.CreateLoading(ModuleId, Descriptor.DisplayName, "Waiting for Windows media sessions...");
    }

    public ModuleDescriptor Descriptor { get; }

    public async Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        await _backend.InitializeAsync(cancellationToken).ConfigureAwait(false);
        _backend.SessionChanged += OnBackendSessionChanged;
        await RefreshFromBackendAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        await RefreshFromBackendAsync(cancellationToken).ConfigureAwait(false);
        StartProgressLoop();
    }

    public Task DeactivateAsync(CancellationToken cancellationToken = default)
    {
        StopProgressLoop();
        return Task.CompletedTask;
    }

    public async Task HandleActionAsync(string actionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        if (string.Equals(actionId, RefreshActionId, StringComparison.OrdinalIgnoreCase))
        {
            await RefreshFromBackendAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_lastBackendState is not { IsBackendAvailable: true, HasSession: true })
        {
            await RefreshFromBackendAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(actionId, PlayPauseActionId, StringComparison.OrdinalIgnoreCase))
        {
            if (_lastBackendState.CanPlayPause)
            {
                await _backend.TogglePlayPauseAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        else if (string.Equals(actionId, PreviousActionId, StringComparison.OrdinalIgnoreCase))
        {
            if (_lastBackendState.CanPrevious)
            {
                await _backend.SkipPreviousAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        else if (string.Equals(actionId, NextActionId, StringComparison.OrdinalIgnoreCase))
        {
            if (_lastBackendState.CanNext)
            {
                await _backend.SkipNextAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        else if (actionId.StartsWith(SeekActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (_lastBackendState.CanSeek &&
                double.TryParse(actionId.AsSpan(SeekActionPrefix.Length), CultureInfo.InvariantCulture, out double seconds))
            {
                TimeSpan clamped = TimeSpan.FromSeconds(Math.Clamp(seconds, 0.0, Math.Max(0.0, _lastBackendState.Duration.TotalSeconds)));
                await _backend.SeekToAsync(clamped, cancellationToken).ConfigureAwait(false);
            }
        }

        await RefreshFromBackendAsync(cancellationToken).ConfigureAwait(false);
    }

    public ModulePresentationSnapshot GetSnapshot() => _snapshot;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopProgressLoop();
        _backend.SessionChanged -= OnBackendSessionChanged;
        _backend.Dispose();
    }

    internal async Task RefreshFromBackendAsync(CancellationToken cancellationToken = default)
    {
        MediaBackendSessionState state = await _backend.ReadCurrentStateAsync(cancellationToken).ConfigureAwait(false);
        _lastBackendState = state;
        _lastSampleTimeUtc = _timeProvider.GetUtcNow();
        _snapshot = BuildSnapshot(state, _lastSampleTimeUtc);
        _context?.PublishState(_snapshot);
    }

    private void OnBackendSessionChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _ = RefreshSafelyAsync();
    }

    private async Task RefreshSafelyAsync()
    {
        try
        {
            await RefreshFromBackendAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_context is not null)
            {
                LogMediaRefreshFailed(_context.Logger, ex);
            }
        }
    }

    private void StartProgressLoop()
    {
        StopProgressLoop();
        _tickCts = new CancellationTokenSource();
        CancellationToken token = _tickCts.Token;

        _ = Task.Run(async () =>
        {
            using PeriodicTimer timer = new(TimeSpan.FromSeconds(1));
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    if (_lastBackendState is { IsBackendAvailable: true, HasSession: true, IsPlaying: true } state)
                    {
                        _snapshot = BuildSnapshot(state, _timeProvider.GetUtcNow());
                        _context?.PublishState(_snapshot);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on deactivation/dispose.
            }
        }, token);
    }

    private void StopProgressLoop()
    {
        if (_tickCts is null)
        {
            return;
        }

        _tickCts.Cancel();
        _tickCts.Dispose();
        _tickCts = null;
    }

    private ModulePresentationSnapshot BuildSnapshot(MediaBackendSessionState state, DateTimeOffset nowUtc)
    {
        if (!state.IsBackendAvailable)
        {
            return ModulePresentationSnapshot.CreateUnavailable(
                ModuleId,
                Descriptor.DisplayName,
                state.StatusReason ?? "Windows media session controls are unavailable in this environment.",
                "Ensure Windows media services are accessible and try Refresh.");
        }

        if (!state.HasSession)
        {
            return ModulePresentationSnapshot.CreateEmpty(
                ModuleId,
                Descriptor.DisplayName,
                "No active media playback",
                "Play music or video in a Windows app (Spotify, Edge, VLC, etc.) to see live controls here.",
                actionId: RefreshActionId,
                actionLabel: "Refresh");
        }

        TimeSpan effectivePos = state.Position;
        if (state.IsPlaying)
        {
            TimeSpan delta = nowUtc - _lastSampleTimeUtc;
            if (delta > TimeSpan.Zero)
            {
                effectivePos += delta;
            }
        }

        if (state.Duration > TimeSpan.Zero && effectivePos > state.Duration)
        {
            effectivePos = state.Duration;
        }

        string subtitle = string.IsNullOrWhiteSpace(state.Artist)
            ? (string.IsNullOrWhiteSpace(state.SourceApp) ? "Playing media" : state.SourceApp!)
            : state.Artist;

        string compactLabel = state.IsPlaying ? state.Title : $"{state.Title} (Paused)";
        if (compactLabel.Length > 28)
        {
            compactLabel = string.Concat(compactLabel.AsSpan(0, 25), "...");
        }

        MediaViewPayload payload = new(
            SourceApp: state.SourceApp,
            Title: state.Title,
            Artist: state.Artist,
            Album: state.Album,
            IsPlaying: state.IsPlaying,
            CanPlayPause: state.CanPlayPause,
            CanPrevious: state.CanPrevious,
            CanNext: state.CanNext,
            CanSeek: state.CanSeek,
            Position: effectivePos,
            Duration: state.Duration,
            ArtworkBytes: state.ArtworkBytes,
            LyricsNote: LicensedLyricsNote);

        return new ModulePresentationSnapshot(
            ModuleId,
            Descriptor.DisplayName,
            ModuleStateKind.Ready,
            compactLabel,
            state.Title,
            subtitle,
            PrimaryActionId: state.CanPlayPause ? PlayPauseActionId : null,
            PrimaryActionLabel: state.CanPlayPause ? (state.IsPlaying ? "Pause" : "Play") : null,
            IsPrimaryActionEnabled: state.CanPlayPause,
            SecondaryActionId: state.CanNext ? NextActionId : null,
            SecondaryActionLabel: state.CanNext ? "Next" : null,
            RemediationHint: null,
            DetailModel: payload);
    }

    [LoggerMessage(EventId = 5201, Level = LogLevel.Warning, Message = "Failed to refresh Windows media session state.")]
    private static partial void LogMediaRefreshFailed(ILogger logger, Exception exception);
}
