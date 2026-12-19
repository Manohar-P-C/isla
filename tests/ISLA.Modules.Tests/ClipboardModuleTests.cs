using ISLA.Core.Modules;
using ISLA.Modules.Clipboard;
using ISLA.Storage;
using ISLA.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class ClipboardModuleTests : IDisposable
{
    private readonly string _tempDir;
    private readonly StorageOptions _storageOptions;
    private readonly SqliteClipboardHistoryStore _store;

    public ClipboardModuleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"isla-clip-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _storageOptions = new StorageOptions(Path.Combine(_tempDir, "isla.db"));
        new SqliteStorageInitializer(_storageOptions).InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
        _store = new SqliteClipboardHistoryStore(_storageOptions);
    }

    public void Dispose()
    {
        _store.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Ignore transient SQLite handle locks during temp cleanup.
        }
    }

    [Fact]
    public async Task InitializesWithoutConsentInPermissionRequiredStateAndNeverReadsClipboard()
    {
        FakeClipboardBackend backend = new();
        FakeClipboardBridge bridge = new();
        FakeModuleContext context = new(ClipboardModule.ModuleId);
        using ClipboardModule module = new(_store, backend, bridge);

        await module.InitializeAsync(context);

        ModulePresentationSnapshot snapshot = module.GetSnapshot();
        Assert.Equal(ModuleStateKind.PermissionRequired, snapshot.StateKind);
        Assert.Equal(ClipboardModule.GrantConsentActionId, snapshot.PrimaryActionId);
        Assert.False(bridge.MonitoringEnabled);
        Assert.Equal(0, backend.ReadCalls);
        ClipboardViewPayload payload = Assert.IsType<ClipboardViewPayload>(snapshot.DetailModel);
        Assert.False(payload.HasConsent);
    }

    [Fact]
    public async Task GrantConsentCapturesTextLinkAndImageDeduplicatesAndPersistsAcrossRestart()
    {
        FakeClipboardBackend backend = new();
        FakeClipboardBridge bridge = new() { ForegroundProcessName = "notepad" };
        FakeModuleContext context = new(ClipboardModule.ModuleId);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));

        using (ClipboardModule module = new(_store, backend, bridge, time))
        {
            await module.InitializeAsync(context);
            await module.HandleActionAsync(ClipboardModule.GrantConsentActionId);

            Assert.True(bridge.MonitoringEnabled);

            backend.SetText("Hello ISLA clipboard", sourceApp: "notepad");
            await module.HandleActionAsync(ClipboardModule.RefreshActionId);

            time.Advance(TimeSpan.FromMinutes(1));
            backend.SetText("https://github.com/Manohar-P-C/isla", sourceApp: "msedge");
            await module.HandleActionAsync(ClipboardModule.RefreshActionId);

            time.Advance(TimeSpan.FromMinutes(1));
            backend.SetImage([137, 80, 78, 71, 13, 10, 26, 10], 128, 64, sourceApp: "mspaint");
            await module.HandleActionAsync(ClipboardModule.RefreshActionId);

            time.Advance(TimeSpan.FromMinutes(1));
            backend.SetText("Hello ISLA clipboard", sourceApp: "notepad");
            await module.HandleActionAsync(ClipboardModule.RefreshActionId);

            ModulePresentationSnapshot snapshot = module.GetSnapshot();
            Assert.Equal(ModuleStateKind.Ready, snapshot.StateKind);
            ClipboardViewPayload payload = Assert.IsType<ClipboardViewPayload>(snapshot.DetailModel);
            Assert.True(payload.HasConsent);
            Assert.Equal(3, payload.TotalCount);
            Assert.Equal("Text", payload.Items[0].ContentKind);
            Assert.Equal("Image", payload.Items[1].ContentKind);
            Assert.Equal(128, payload.Items[1].ImageWidth);
            Assert.Equal("Link", payload.Items[2].ContentKind);
            Assert.Equal("https://github.com/Manohar-P-C/isla", payload.Items[2].LinkUrl);
        }

        // Verify persisted consent and SQLite history reload on restart.
        FakeClipboardBridge bridgeRestart = new();
        using ClipboardModule restarted = new(_store, new FakeClipboardBackend(), bridgeRestart, time);
        await restarted.InitializeAsync(context);

        Assert.True(bridgeRestart.MonitoringEnabled);
        ModulePresentationSnapshot restartedSnapshot = restarted.GetSnapshot();
        Assert.Equal(ModuleStateKind.Ready, restartedSnapshot.StateKind);
        ClipboardViewPayload restartedPayload = Assert.IsType<ClipboardViewPayload>(restartedSnapshot.DetailModel);
        Assert.Equal(3, restartedPayload.TotalCount);
    }

    [Fact]
    public async Task ExcludedSensitiveAppsAreNeverReadFromClipboard()
    {
        FakeClipboardBackend backend = new();
        FakeClipboardBridge bridge = new() { ForegroundProcessName = "KeePassXC.exe" };
        FakeModuleContext context = new(ClipboardModule.ModuleId);
        using ClipboardModule module = new(_store, backend, bridge);

        await module.InitializeAsync(context);
        await module.HandleActionAsync(ClipboardModule.GrantConsentActionId);

        int readsAfterGrant = backend.ReadCalls;
        backend.SetText("super-secret-password");
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);
        Assert.Equal(readsAfterGrant, backend.ReadCalls);

        await module.HandleActionAsync($"{ClipboardModule.AddExcludedAppPrefix}MyVault.exe");
        bridge.ForegroundProcessName = "myvault";
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);
        Assert.Equal(readsAfterGrant, backend.ReadCalls);
        Assert.Equal(ModuleStateKind.Empty, module.GetSnapshot().StateKind);
    }

    [Fact]
    public async Task SearchPinDeleteClearUnpinnedAndRetentionPruningWorkEndToEnd()
    {
        FakeClipboardBackend backend = new();
        FakeClipboardBridge bridge = new() { ForegroundProcessName = "code" };
        FakeModuleContext context = new(ClipboardModule.ModuleId);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
        using ClipboardModule module = new(_store, backend, bridge, time);

        await module.InitializeAsync(context);
        await module.HandleActionAsync(ClipboardModule.GrantConsentActionId);

        backend.SetText("Invoice #401 approved");
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);

        time.Advance(TimeSpan.FromMinutes(1));
        backend.SetText("Draft release notes");
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);

        time.Advance(TimeSpan.FromMinutes(1));
        backend.SetText("Third temporary line");
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);

        // Search filter narrows visible items while preserving TotalCount.
        await module.HandleActionAsync($"{ClipboardModule.SearchActionPrefix}invoice");
        ClipboardViewPayload filtered = Assert.IsType<ClipboardViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Equal(3, filtered.TotalCount);
        Assert.Single(filtered.Items);

        string invoiceId = filtered.Items[0].Id;
        await module.HandleActionAsync($"{ClipboardModule.SearchActionPrefix}");
        await module.HandleActionAsync($"{ClipboardModule.PinActionPrefix}{invoiceId}");

        // Delete a single item.
        ClipboardViewPayload afterPin = Assert.IsType<ClipboardViewPayload>(module.GetSnapshot().DetailModel);
        string? unpinnedId = afterPin.Items.First(x => !x.IsPinned).Id;
        await module.HandleActionAsync($"{ClipboardModule.DeleteActionPrefix}{unpinnedId}");
        Assert.Equal(2, Assert.IsType<ClipboardViewPayload>(module.GetSnapshot().DetailModel).TotalCount);

        // Clear unpinned preserves pinned entry.
        await module.HandleActionAsync(ClipboardModule.ClearUnpinnedActionId);
        ClipboardViewPayload afterClear = Assert.IsType<ClipboardViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Equal(1, afterClear.TotalCount);
        Assert.Equal(invoiceId, afterClear.Items[0].Id);

        // Advance beyond default 24h retention after clearing clipboard -> pinned survives, expired pruned.
        backend.SetText("Ephemeral copy");
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);
        backend.Clear();
        time.Advance(TimeSpan.FromHours(25));
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);

        ClipboardViewPayload afterRetention = Assert.IsType<ClipboardViewPayload>(module.GetSnapshot().DetailModel);
        ClipboardEntrySummary surviving = Assert.Single(afterRetention.Items);
        Assert.True(surviving.IsPinned);
        Assert.Equal(invoiceId, surviving.Id);
    }

    [Fact]
    public async Task CopyBackAndPermissionRecoveryPreserveHistorySafely()
    {
        FakeClipboardBackend backend = new();
        FakeClipboardBridge bridge = new() { ForegroundProcessName = "notepad" };
        FakeModuleContext context = new(ClipboardModule.ModuleId);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));
        using ClipboardModule module = new(_store, backend, bridge, time);

        await module.InitializeAsync(context);
        await module.HandleActionAsync(ClipboardModule.GrantConsentActionId);

        backend.SetText("Reusable command snippet");
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);
        string itemId = Assert.IsType<ClipboardViewPayload>(module.GetSnapshot().DetailModel).Items[0].Id;

        await module.HandleActionAsync($"{ClipboardModule.CopyActionPrefix}{itemId}");
        Assert.Equal("Reusable command snippet", backend.LastWrittenText);

        // Permission error switches snapshot state cleanly without deleting persisted history.
        backend.NextOutcomeOverride = new ClipboardReadOutcome(HasContent: false, IsPermissionDenied: true, ErrorMessage: "Access denied");
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);
        ModulePresentationSnapshot lockedSnapshot = module.GetSnapshot();
        Assert.Equal(ModuleStateKind.PermissionRequired, lockedSnapshot.StateKind);
        Assert.Single(Assert.IsType<ClipboardViewPayload>(lockedSnapshot.DetailModel).Items);

        // Transient clipboard lock also leaves ready state intact.
        backend.NextOutcomeOverride = null;
        backend.SetText("Reusable command snippet");
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);
        Assert.Equal(ModuleStateKind.Ready, module.GetSnapshot().StateKind);

        backend.NextOutcomeOverride = new ClipboardReadOutcome(HasContent: false, IsTemporarilyLocked: true, ErrorMessage: "Busy");
        await module.HandleActionAsync(ClipboardModule.RefreshActionId);
        Assert.Equal(ModuleStateKind.Ready, module.GetSnapshot().StateKind);
    }

    private sealed class FakeClipboardBridge : IClipboardMonitorBridge
    {
        public event EventHandler? ClipboardUpdated;

        public bool MonitoringEnabled { get; private set; }

        public string? ForegroundProcessName { get; set; } = "notepad";

        public void EnableMonitoring() => MonitoringEnabled = true;

        public void DisableMonitoring() => MonitoringEnabled = false;

        public string? TryGetForegroundProcessName() => ForegroundProcessName;

        public void RaiseClipboardUpdated() => ClipboardUpdated?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeClipboardBackend : IClipboardBackend
    {
        private ClipboardCapturedData? _current;

        public int ReadCalls { get; private set; }

        public string? LastWrittenText { get; private set; }

        public ClipboardReadOutcome? NextOutcomeOverride { get; set; }

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Clear() => _current = null;

        public void SetText(string text, string? sourceApp = "notepad")
        {
            string kind = text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "Link" : "Text";
            _current = new ClipboardCapturedData(
                ContentKind: kind,
                PreviewText: text,
                FullText: text,
                ImageBytes: null,
                ImageWidth: 0,
                ImageHeight: 0,
                SourceApp: sourceApp,
                ContentHash: $"{kind}:{text}",
                ByteSize: text.Length);
        }

        public void SetImage(byte[] pngBytes, int width, int height, string? sourceApp = "mspaint")
        {
            _current = new ClipboardCapturedData(
                ContentKind: "Image",
                PreviewText: $"Image ({width} x {height} px)",
                FullText: null,
                ImageBytes: pngBytes,
                ImageWidth: width,
                ImageHeight: height,
                SourceApp: sourceApp,
                ContentHash: $"Image:{Convert.ToBase64String(pngBytes)}",
                ByteSize: pngBytes.LongLength);
        }

        public Task<ClipboardReadOutcome> TryReadAsync(string? sourceApp, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            if (NextOutcomeOverride is not null)
            {
                return Task.FromResult(NextOutcomeOverride);
            }

            if (_current is null)
            {
                return Task.FromResult(new ClipboardReadOutcome(HasContent: false));
            }

            return Task.FromResult(new ClipboardReadOutcome(HasContent: true, Data: _current with { SourceApp = sourceApp }));
        }

        public Task<bool> TryWriteTextAsync(string text, CancellationToken cancellationToken = default)
        {
            LastWrittenText = text;
            SetText(text);
            return Task.FromResult(true);
        }

        public Task<bool> TryWriteImageAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
        {
            SetImage(pngBytes, 64, 64);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset start) => _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class FakeModuleContext : IModuleContext
    {
        private string _settingsJson = "{}";

        public FakeModuleContext(string moduleId) => ModuleId = moduleId;

        public string ModuleId { get; }

        public IIslaEventBus EventBus { get; } = new InMemoryIslaEventBus(NullLogger<InMemoryIslaEventBus>.Instance);

        public IModuleSettingsStore SettingsStore { get; } = new InMemoryModuleSettingsStore();

        public ILogger Logger => NullLogger.Instance;

        public Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModuleSettingsRecord(ModuleId, true, 20, _settingsJson));

        public Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default)
        {
            _settingsJson = settingsJson;
            return Task.CompletedTask;
        }

        public void PublishState(ModulePresentationSnapshot snapshot)
        {
        }
    }
}
