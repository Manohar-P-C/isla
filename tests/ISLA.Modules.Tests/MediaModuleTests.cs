using ISLA.Core.Modules;
using ISLA.Modules.Media;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class MediaModuleTests
{
    private sealed class FakeMediaBackend : IWindowsMediaBackend
    {
        public MediaBackendSessionState State { get; set; } = new(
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

        public int ToggleCalls { get; private set; }
        public int PreviousCalls { get; private set; }
        public int NextCalls { get; private set; }
        public TimeSpan? LastSeekPosition { get; private set; }

        public event EventHandler? SessionChanged;

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<MediaBackendSessionState> ReadCurrentStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(State);

        public Task<bool> TogglePlayPauseAsync(CancellationToken cancellationToken = default)
        {
            ToggleCalls++;
            State = State with { IsPlaying = !State.IsPlaying };
            return Task.FromResult(true);
        }

        public Task<bool> SkipPreviousAsync(CancellationToken cancellationToken = default)
        {
            PreviousCalls++;
            return Task.FromResult(true);
        }

        public Task<bool> SkipNextAsync(CancellationToken cancellationToken = default)
        {
            NextCalls++;
            return Task.FromResult(true);
        }

        public Task<bool> SeekToAsync(TimeSpan position, CancellationToken cancellationToken = default)
        {
            LastSeekPosition = position;
            State = State with { Position = position };
            return Task.FromResult(true);
        }

        public void RaiseChanged() => SessionChanged?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
        }
    }

    private sealed class StubModuleContext : IModuleContext
    {
        public string ModuleId => MediaModule.ModuleId;
        public IIslaEventBus EventBus { get; } = new InMemoryIslaEventBus(NullLogger<InMemoryIslaEventBus>.Instance);
        public IModuleSettingsStore SettingsStore { get; } = new InMemoryModuleSettingsStore();
        public Microsoft.Extensions.Logging.ILogger Logger => NullLogger.Instance;
        public ModulePresentationSnapshot? LastPublished { get; private set; }

        public Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModuleSettingsRecord(ModuleId, true, 10));

        public Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public void PublishState(ModulePresentationSnapshot snapshot) => LastPublished = snapshot;
    }

    [Fact]
    public async Task DisplaysEmptyAndUnavailableStatesGracefully()
    {
        FakeMediaBackend backend = new();
        using MediaModule module = new(backend);
        await module.InitializeAsync(new StubModuleContext());

        Assert.Equal(ModuleStateKind.Empty, module.GetSnapshot().StateKind);

        backend.State = backend.State with { IsBackendAvailable = false, StatusReason = "Access denied" };
        await module.HandleActionAsync(MediaModule.RefreshActionId);

        Assert.Equal(ModuleStateKind.Unavailable, module.GetSnapshot().StateKind);
        Assert.Contains("Access denied", module.GetSnapshot().DetailText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExposesMetadataArtworkTransportAndSeekControlsOnlyWhenSupported()
    {
        FakeMediaBackend backend = new()
        {
            State = new MediaBackendSessionState(
                IsBackendAvailable: true,
                HasSession: true,
                SourceApp: "Spotify",
                Title: "Midnight City",
                Artist: "M83",
                Album: "Hurry Up",
                IsPlaying: true,
                CanPlayPause: true,
                CanPrevious: false,
                CanNext: true,
                CanSeek: true,
                Position: TimeSpan.FromSeconds(30),
                Duration: TimeSpan.FromMinutes(4),
                ArtworkBytes: [1, 2, 3, 4]),
        };

        using MediaModule module = new(backend);
        await module.InitializeAsync(new StubModuleContext());

        ModulePresentationSnapshot snap = module.GetSnapshot();
        Assert.Equal(ModuleStateKind.Ready, snap.StateKind);
        MediaViewPayload payload = Assert.IsType<MediaViewPayload>(snap.DetailModel);
        Assert.Equal("Midnight City", payload.Title);
        Assert.Equal("M83", payload.Artist);
        Assert.Equal([1, 2, 3, 4], payload.ArtworkBytes);
        Assert.True(payload.CanSeek);
        Assert.Contains("licensed", payload.LyricsNote!, StringComparison.OrdinalIgnoreCase);

        await module.HandleActionAsync(MediaModule.PlayPauseActionId);
        Assert.Equal(1, backend.ToggleCalls);
        Assert.False(Assert.IsType<MediaViewPayload>(module.GetSnapshot().DetailModel).IsPlaying);

        // Unsupported Previous button should be ignored cleanly
        await module.HandleActionAsync(MediaModule.PreviousActionId);
        Assert.Equal(0, backend.PreviousCalls);

        await module.HandleActionAsync(MediaModule.NextActionId);
        Assert.Equal(1, backend.NextCalls);

        await module.HandleActionAsync("seek:95.5");
        Assert.Equal(TimeSpan.FromSeconds(95.5), backend.LastSeekPosition);

        // Unsupported seek when CanSeek is false should be safely ignored
        backend.State = backend.State with { CanSeek = false };
        await module.HandleActionAsync(MediaModule.RefreshActionId);
        await module.HandleActionAsync("seek:120.0");
        Assert.Equal(TimeSpan.FromSeconds(95.5), backend.LastSeekPosition);

        // Live backend SessionChanged event updates snapshot without manual refresh
        backend.State = backend.State with { Title = "Outro", Artist = "M83" };
        backend.RaiseChanged();
        await Task.Delay(50);
        Assert.Equal("Outro", module.GetSnapshot().Headline);
    }
}
