using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ISLA.Core;
using ISLA.Core.Modules;
using ISLA.Modules.AgentMonitor;
using ISLA.Storage;
using ISLA.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class AgentMonitorModuleTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly AppPaths _paths;
    private readonly SqliteAgentMonitorStore _store;

    public AgentMonitorModuleTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"isla-agents-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _paths = new AppPaths(_tempRoot);
        new SqliteStorageInitializer(new StorageOptions(_paths.DatabasePath))
            .InitializeAsync(CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        _store = new SqliteAgentMonitorStore(new StorageOptions(_paths.DatabasePath));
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
    public async Task TracksAuthorizedFilesHandlesMissingMalformedStaleAndLoopbackWebhookAuth()
    {
        DateTimeOffset now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        FakeTimeProvider time = new(now);
        FakeLauncher launcher = new();
        StubModuleContext ctx = new(AgentMonitorModule.ModuleId);
        List<AppNotificationEvent> emittedAlerts = [];
        using IDisposable sub = ctx.EventBus.Subscribe<AppNotificationEvent>((evt, _) =>
        {
            emittedAlerts.Add(evt);
            return Task.CompletedTask;
        });

        using AgentMonitorModule module = new(_store, new Win32SecretProtector(), launcher, _paths, time);
        await module.InitializeAsync(ctx);

        // Authorized drop-folder sample triggers completion notification & Live health
        await module.HandleActionAsync(AgentMonitorModule.WriteSampleActionId);
        AgentMonitorViewPayload p1 = Assert.IsType<AgentMonitorViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Single(p1.Entries);
        Assert.Equal(AgentHealthKind.Live, p1.Entries[0].HealthKind);
        Assert.Equal(AgentRunState.Completed, p1.Entries[0].RunState);
        Assert.Single(emittedAlerts);

        // Explicitly register external missing file & malformed JSON file
        string missingPath = Path.Combine(_tempRoot, "does-not-exist.json");
        string badJsonPath = Path.Combine(_tempRoot, "broken.json");
        await File.WriteAllTextAsync(badJsonPath, "{ broken json");

        await module.HandleActionAsync($"{AgentMonitorModule.AddFilePrefix}{missingPath}");
        await module.HandleActionAsync($"{AgentMonitorModule.AddFilePrefix}{badJsonPath}");

        AgentMonitorViewPayload p2 = Assert.IsType<AgentMonitorViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Contains(p2.Entries, e => e.HealthKind == AgentHealthKind.Missing);
        Assert.Contains(p2.Entries, e => e.HealthKind == AgentHealthKind.Malformed);

        // Advance time 10 minutes (> default 300s stale threshold) -> sample drops to Stale
        time.SetUtcNow(now.AddMinutes(10));
        await module.HandleActionAsync(AgentMonitorModule.RefreshActionId);
        AgentMonitorViewPayload p3 = Assert.IsType<AgentMonitorViewPayload>(module.GetSnapshot().DetailModel);
        Assert.Contains(p3.Entries, e => e.SourceId == "drop:sample-build-agent.json" && e.HealthKind == AgentHealthKind.Stale);

        // Loopback webhook stays OFF until explicitly enabled, requires Bearer token
        Assert.False(module.IsWebhookRunning);
        await module.HandleActionAsync(AgentMonitorModule.ToggleWebhookActionId);
        Assert.True(module.IsWebhookRunning);

        string webhookUrl = Assert.IsType<AgentMonitorViewPayload>(module.GetSnapshot().DetailModel).WebhookEndpoint!;
        string token = module.CurrentWebhookToken!;

        using HttpClient http = new();
        using StringContent unauthBody = new("""{"agent":"Cli","state":"running","summary":"Step 1"}""", Encoding.UTF8, "application/json");
        HttpResponseMessage unauthRes = await http.PostAsync(webhookUrl, unauthBody);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthRes.StatusCode);

        using HttpRequestMessage authReq = new(HttpMethod.Post, webhookUrl);
        authReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        authReq.Content = new StringContent("""{"agent":"Codex CLI","state":"running","summary":"Running tests"}""", Encoding.UTF8, "application/json");
        HttpResponseMessage okRes = await http.SendAsync(authReq);
        Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);

        AgentMonitorViewPayload p4 = Assert.IsType<AgentMonitorViewPayload>(module.GetSnapshot().DetailModel);
        AgentStatusEntry liveWebhook = Assert.Single(p4.Entries, e => e.SourceKind == AgentSourceKind.LocalWebhook);
        Assert.Equal("Codex CLI", liveWebhook.AgentName);
        Assert.Equal(AgentRunState.Running, liveWebhook.RunState);
        Assert.Equal(AgentHealthKind.Live, liveWebhook.HealthKind);

        // Process hints stay gated OFF until explicitly toggled ON
        Assert.DoesNotContain(p4.Entries, e => e.SourceKind == AgentSourceKind.ProcessHint);
        launcher.RunningStems = ["claude"];
        await module.HandleActionAsync(AgentMonitorModule.ToggleProcessHintsActionId);
        AgentMonitorViewPayload p5 = Assert.IsType<AgentMonitorViewPayload>(module.GetSnapshot().DetailModel);
        AgentStatusEntry hint = Assert.Single(p5.Entries, e => e.SourceKind == AgentSourceKind.ProcessHint);
        Assert.Equal(AgentHealthKind.PresenceOnly, hint.HealthKind);
        Assert.Equal(AgentRunState.Unknown, hint.RunState);
    }

    private sealed class FakeTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _utcNow = initial;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void SetUtcNow(DateTimeOffset next) => _utcNow = next;
    }

    private sealed class FakeLauncher : IAppLauncherService
    {
        public List<string> RunningStems { get; set; } = [];
        public bool TryOpenWebUrl(string url, out string? errorMessage) { errorMessage = null; return true; }
        public bool TryLaunchShortcutTarget(string targetPath, out string? errorMessage) { errorMessage = null; return true; }
        public IReadOnlyList<string> QueryRunningProcessStems(IEnumerable<string> allowlistedStems) => RunningStems;
    }

    private sealed class StubModuleContext(string moduleId) : IModuleContext
    {
        private string _json = "{}";
        public string ModuleId { get; } = moduleId;
        public IIslaEventBus EventBus { get; } = new InMemoryIslaEventBus(NullLogger<InMemoryIslaEventBus>.Instance);
        public IModuleSettingsStore SettingsStore { get; } = new InMemoryModuleSettingsStore();
        public ILogger Logger => NullLogger.Instance;
        public Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ModuleSettingsRecord(ModuleId, true, 90, _json));
        public Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default) { _json = settingsJson; return Task.CompletedTask; }
        public void PublishState(ModulePresentationSnapshot snapshot) { }
    }
}
