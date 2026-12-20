using ISLA.Core.Modules;
using ISLA.Modules.WebDrawer;
using ISLA.Storage;
using ISLA.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class WebDrawerModuleTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly SqliteWebDrawerStore _store;

    public WebDrawerModuleTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"isla-drawer-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        StorageOptions opts = new(Path.Combine(_tempRoot, "isla.db"));
        new SqliteStorageInitializer(opts).InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
        _store = new SqliteWebDrawerStore(opts);
    }

    public void Dispose()
    {
        _store.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ManagesPinnedSitesSafeUrlsShortcutsAndReversibleQuickDock()
    {
        FakeLauncher launcher = new();
        StubModuleContext ctx = new(WebDrawerModule.ModuleId);
        List<WebDrawerOpenRequestedEvent> openEvents = [];
        List<WebDrawerDockStateChangedEvent> dockEvents = [];

        using IDisposable sub1 = ctx.EventBus.Subscribe<WebDrawerOpenRequestedEvent>((e, _) => { openEvents.Add(e); return Task.CompletedTask; });
        using IDisposable sub2 = ctx.EventBus.Subscribe<WebDrawerDockStateChangedEvent>((e, _) => { dockEvents.Add(e); return Task.CompletedTask; });

        using WebDrawerModule module = new(_store, launcher);
        await module.InitializeAsync(ctx);

        // Quick Dock starts OFF cleanly (non-destructive opt-in)
        Assert.False(Assert.IsType<WebDrawerViewPayload>(module.GetSnapshot().DetailModel).IsBottomDockEnabled);

        // Reject unsafe scheme cleanly
        await module.HandleActionAsync("add-web:true|XSS|javascript:alert(1)");
        WebDrawerViewPayload pBad = Assert.IsType<WebDrawerViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Empty(pBad.Destinations);
        Assert.Contains("Blocked unsupported URL scheme", pBad.StatusMessage, StringComparison.Ordinal);

        // Pin preset (and verify duplicate preset click is deduplicated) & custom external destination
        await module.HandleActionAsync("add-preset:github");
        await module.HandleActionAsync("add-preset:github");
        await module.HandleActionAsync("add-web:false|Docs|https://learn.microsoft.com");
        WebDrawerViewPayload pPinned = Assert.IsType<WebDrawerViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Equal(2, pPinned.Destinations.Count);

        // Opening in-drawer destination emits WebDrawerOpenRequestedEvent without calling external browser
        await module.HandleActionAsync($"{WebDrawerModule.OpenWebPrefix}{pPinned.Destinations[0].Id}");
        Assert.Single(openEvents);
        Assert.Equal("https://github.com/", openEvents[0].Url);

        // Opening external-flagged destination calls IAppLauncherService
        await module.HandleActionAsync($"{WebDrawerModule.OpenWebPrefix}{pPinned.Destinations[1].Id}");
        Assert.Single(launcher.OpenedUrls);

        // Shortcuts add & launch
        await module.HandleActionAsync("add-shortcut:Notepad|notepad");
        WebDrawerViewPayload pSc = Assert.IsType<WebDrawerViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Single(pSc.Shortcuts);
        await module.HandleActionAsync($"{WebDrawerModule.LaunchShortcutPrefix}{pSc.Shortcuts[0].Id}");
        Assert.Equal(["notepad"], launcher.LaunchedShortcuts);

        // Toggle Quick Dock ON then OFF (fully reversible)
        await module.HandleActionAsync(WebDrawerModule.ToggleDockActionId);
        Assert.True(Assert.IsType<WebDrawerViewPayload>(module.GetSnapshot().DetailModel).IsBottomDockEnabled);
        await module.HandleActionAsync(WebDrawerModule.ToggleDockActionId);
        Assert.False(Assert.IsType<WebDrawerViewPayload>(module.GetSnapshot().DetailModel).IsBottomDockEnabled);
        Assert.False(dockEvents[^1].IsBottomDockEnabled);
    }

    private sealed class FakeLauncher : IAppLauncherService
    {
        public List<string> OpenedUrls { get; } = [];
        public List<string> LaunchedShortcuts { get; } = [];

        public bool TryOpenWebUrl(string url, out string? errorMessage) { OpenedUrls.Add(url); errorMessage = null; return true; }
        public bool TryLaunchShortcutTarget(string targetPath, out string? errorMessage) { LaunchedShortcuts.Add(targetPath); errorMessage = null; return true; }
        public IReadOnlyList<string> QueryRunningProcessStems(IEnumerable<string> allowlistedStems) => [];
    }

    private sealed class StubModuleContext(string moduleId) : IModuleContext
    {
        private string _json = "{}";
        public string ModuleId { get; } = moduleId;
        public IIslaEventBus EventBus { get; } = new InMemoryIslaEventBus(NullLogger<InMemoryIslaEventBus>.Instance);
        public IModuleSettingsStore SettingsStore { get; } = new InMemoryModuleSettingsStore();
        public ILogger Logger => NullLogger.Instance;
        public Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ModuleSettingsRecord(ModuleId, true, 100, _json));
        public Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default) { _json = settingsJson; return Task.CompletedTask; }
        public void PublishState(ModulePresentationSnapshot snapshot) { }
    }
}
