using ISLA.Core.Modules;
using ISLA.Modules.Notifications;
using ISLA.Storage;
using ISLA.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class NotificationsModuleTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteNotificationsStore _store;

    public NotificationsModuleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"isla-notify-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        StorageOptions options = new(Path.Combine(_tempDir, "isla.db"));
        new SqliteStorageInitializer(options).InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
        _store = new SqliteNotificationsStore(options);
    }

    public void Dispose()
    {
        _store.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task QuietHoursRespectOvernightSchedulesAndDstTransitions()
    {
        // NY timezone: 2026-03-08 06:30 UTC is 01:30 EST; 07:30 UTC jumps past 2 AM to 03:30 EDT.
        TimeZoneInfo nyZone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        FakeTimeProvider time = new(new DateTimeOffset(2026, 3, 8, 6, 30, 0, TimeSpan.Zero)); // 01:30 EST
        StubModuleContext context = new();

        using NotificationsModule module = new(_store, new FakeNotificationBridge(), time, nyZone);
        await module.InitializeAsync(context);

        // Configure Quiet Hours 02:00 - 04:00 local -> at 01:30 EST it is NOT quiet
        await module.HandleActionAsync("set-quiet-hours:true|02:00|04:00");
        Assert.False(Assert.IsType<NotificationsViewPayload>(module.GetSnapshot().DetailModel).IsQuietHoursActiveNow);

        // 07:30 UTC = 03:30 EDT after spring-forward -> inside 02:00 - 04:00 quiet window
        time.SetUtcNow(new DateTimeOffset(2026, 3, 8, 7, 30, 0, TimeSpan.Zero));
        await module.HandleActionAsync(NotificationsModule.RefreshActionId);
        Assert.True(Assert.IsType<NotificationsViewPayload>(module.GetSnapshot().DetailModel).IsQuietHoursActiveNow);
        Assert.Contains("Quiet", module.GetSnapshot().CompactText, StringComparison.Ordinal);

        // Test overnight Quiet Hours 22:00 -> 07:00
        await module.HandleActionAsync("set-quiet-hours:true|22:00|07:00");
        // At 03:30 EDT -> STILL inside overnight window
        Assert.True(Assert.IsType<NotificationsViewPayload>(module.GetSnapshot().DetailModel).IsQuietHoursActiveNow);

        // 13:00 UTC = 09:00 EDT -> outside overnight window
        time.SetUtcNow(new DateTimeOffset(2026, 3, 8, 13, 0, 0, TimeSpan.Zero));
        await module.HandleActionAsync(NotificationsModule.RefreshActionId);
        Assert.False(Assert.IsType<NotificationsViewPayload>(module.GetSnapshot().DetailModel).IsQuietHoursActiveNow);
    }

    [Fact]
    public async Task MirrorsWindowsNotificationsHandlesPermissionsAndAppliesPerAppMuteRules()
    {
        FakeNotificationBridge bridge = new()
        {
            State = new WindowsNotificationListenerState(true, false, true, "Permission needed"),
        };
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero));
        StubModuleContext context = new();

        using (NotificationsModule module = new(_store, bridge, time))
        {
            await module.InitializeAsync(context);
            Assert.Equal(ModuleStateKind.PermissionRequired, module.GetSnapshot().StateKind);

            // Grant permission cleanly and mirror 2 OS toasts
            bridge.GrantAccess(
            [
                new WindowsNotificationData(101, "Slack", "Slack", "Standup", "Starting in 5m", time.GetUtcNow()),
                new WindowsNotificationData(102, "Mail", "Windows Mail", "Invoice", "Attached PDF", time.GetUtcNow().AddMinutes(1)),
            ]);
            await module.HandleActionAsync(NotificationsModule.RequestPermissionActionId);

            NotificationsViewPayload payload = Assert.IsType<NotificationsViewPayload>(module.GetSnapshot().DetailModel);
            Assert.Equal(2, payload.UnreadCount);
            Assert.Equal(2, payload.Items.Count);
            Assert.Equal("Alerts (2)", module.GetSnapshot().CompactText);

            // Mute Slack -> future Slack notifications stay suppressed cleanly without unread increment
            await module.HandleActionAsync("mute-app:slack");
            bridge.RaiseNewNotification(new WindowsNotificationData(103, "Slack", "Slack", "Random", "Should stay muted", time.GetUtcNow().AddMinutes(2)));
            await Task.Delay(50);

            NotificationsViewPayload afterMute = Assert.IsType<NotificationsViewPayload>(module.GetSnapshot().DetailModel);
            Assert.Equal(2, afterMute.UnreadCount);
            Assert.Equal(2, afterMute.Items.Count); // Active feed hides muted pre-dismissed arrival

            // Internal EventBus notification (e.g. Timer) still arrives normally
            await context.EventBus.PublishAsync(new AppNotificationEvent("isla.widgets.timer", "ISLA Timer", "Timer Finished", "5m done", "Timer"));
            NotificationsViewPayload afterInternal = Assert.IsType<NotificationsViewPayload>(module.GetSnapshot().DetailModel);
            Assert.Equal(3, afterInternal.UnreadCount);

            // Dismissing Windows item propagates to OS bridge cleanly
            string mailId = afterInternal.Items.First(i => i.SourceDisplayName == "Windows Mail").Id;
            await module.HandleActionAsync($"dismiss:{mailId}");
            Assert.Equal((uint)102, bridge.LastDismissedId);

            // Switch to History view shows all stored notifications including muted/dismissed
            await module.HandleActionAsync("filter:history");
            NotificationsViewPayload history = Assert.IsType<NotificationsViewPayload>(module.GetSnapshot().DetailModel);
            Assert.Equal(4, history.Items.Count);
        }

        // Restart preserves SQLite notification history and muted app rules
        using NotificationsModule restarted = new(_store, bridge, time);
        await restarted.InitializeAsync(context);
        NotificationsViewPayload reloaded = Assert.IsType<NotificationsViewPayload>(restarted.GetSnapshot().DetailModel);
        Assert.Equal("history", reloaded.FilterMode);
        Assert.Equal(4, reloaded.Items.Count);
        Assert.Contains(reloaded.AppRules, r => r.AppKey == "slack" && r.IsMuted);
    }

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _now = utcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void SetUtcNow(DateTimeOffset value) => _now = value;
    }

    private sealed class FakeNotificationBridge : IWindowsNotificationBridge
    {
        private readonly List<WindowsNotificationData> _items = [];

        public WindowsNotificationListenerState State { get; set; } = new(false, false, false, "Unsupported");

        public uint? LastDismissedId { get; private set; }

        public event EventHandler? NotificationsChanged;

        public Task<WindowsNotificationListenerState> InitializeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(State);

        public Task<WindowsNotificationListenerState> RequestAccessAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(State);

        public void GrantAccess(IEnumerable<WindowsNotificationData> initial)
        {
            State = new WindowsNotificationListenerState(true, true, false, "Active");
            _items.Clear();
            _items.AddRange(initial);
        }

        public void RaiseNewNotification(WindowsNotificationData item)
        {
            _items.Add(item);
            NotificationsChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<IReadOnlyList<WindowsNotificationData>> ReadCurrentNotificationsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WindowsNotificationData>>([.. _items]);

        public Task<bool> TryDismissNotificationAsync(uint externalNotificationId, CancellationToken cancellationToken = default)
        {
            LastDismissedId = externalNotificationId;
            return Task.FromResult(true);
        }
    }

    private sealed class StubModuleContext : IModuleContext
    {
        private string _settingsJson = "{}";

        public string ModuleId => NotificationsModule.ModuleId;

        public IIslaEventBus EventBus { get; } = new InMemoryIslaEventBus(NullLogger<InMemoryIslaEventBus>.Instance);

        public IModuleSettingsStore SettingsStore { get; } = new InMemoryModuleSettingsStore();

        public ILogger Logger => NullLogger.Instance;

        public Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModuleSettingsRecord(ModuleId, true, 50, _settingsJson));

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
