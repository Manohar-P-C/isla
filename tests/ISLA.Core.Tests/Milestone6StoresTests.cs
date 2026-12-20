using ISLA.Core.Modules;
using ISLA.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class Milestone6StoresTests : IDisposable
{
    private readonly string _tempDir;
    private readonly StorageOptions _options;
    private readonly SqliteWidgetsStore _widgetsStore;
    private readonly SqliteNotificationsStore _notificationsStore;

    public Milestone6StoresTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"isla-m6-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _options = new StorageOptions(Path.Combine(_tempDir, "isla.db"));
        new SqliteStorageInitializer(_options).InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
        _widgetsStore = new SqliteWidgetsStore(_options);
        _notificationsStore = new SqliteNotificationsStore(_options);
    }

    public void Dispose()
    {
        _widgetsStore.Dispose();
        _notificationsStore.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task WidgetsStorePersistsWorldClocksTodosAndRemindersAcrossReloads()
    {
        DateTimeOffset now = new(2026, 3, 8, 6, 30, 0, TimeSpan.Zero);

        await _widgetsStore.UpsertWorldClockAsync(new WorldClockStoredItem("nyc", "New York", "America/New_York", 1, now));
        await _widgetsStore.UpsertWorldClockAsync(new WorldClockStoredItem("tyo", "Tokyo", "Asia/Tokyo", 0, now));

        IReadOnlyList<WorldClockStoredItem> clocks = await _widgetsStore.LoadWorldClocksAsync();
        Assert.Equal(2, clocks.Count);
        Assert.Equal("Tokyo", clocks[0].Label);
        Assert.Equal("New York", clocks[1].Label);

        await _widgetsStore.UpsertTodoAsync(new TodoStoredItem("t1", "Unpinned task", false, false, null, now));
        await _widgetsStore.UpsertTodoAsync(new TodoStoredItem("t2", "Completed task", true, true, null, now.AddMinutes(1)));
        await _widgetsStore.UpsertTodoAsync(new TodoStoredItem("t3", "Pinned active", false, true, now.AddHours(3), now.AddMinutes(2)));

        IReadOnlyList<TodoStoredItem> todos = await _widgetsStore.LoadTodosAsync();
        Assert.Equal(["t3", "t1", "t2"], todos.Select(x => x.Id).ToArray());

        await _widgetsStore.ClearCompletedTodosAsync();
        IReadOnlyList<TodoStoredItem> remainingTodos = await _widgetsStore.LoadTodosAsync();
        Assert.Equal(2, remainingTodos.Count);
        Assert.DoesNotContain(remainingTodos, x => x.Id == "t2");

        DateTimeOffset reminderDue = new(2026, 11, 1, 5, 45, 0, TimeSpan.Zero);
        DateTimeOffset snoozedUntil = reminderDue.AddMinutes(15);
        await _widgetsStore.UpsertReminderAsync(new ReminderStoredItem("r1", "DST sync check", reminderDue, false, snoozedUntil, true, now));

        IReadOnlyList<ReminderStoredItem> reminders = await _widgetsStore.LoadRemindersAsync();
        ReminderStoredItem loadedReminder = Assert.Single(reminders);
        Assert.Equal("DST sync check", loadedReminder.Title);
        Assert.Equal(reminderDue, loadedReminder.DueUtc);
        Assert.Equal(snoozedUntil, loadedReminder.SnoozedUntilUtc);
        Assert.True(loadedReminder.Notified);
    }

    [Fact]
    public async Task NotificationsStorePersistsReadDismissAndRetentionBounds()
    {
        DateTimeOffset baseTime = new(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 5; i++)
        {
            await _notificationsStore.UpsertAsync(new NotificationStoredItem(
                Id: $"n{i}",
                SourceAppId: i % 2 == 0 ? "isla.timer" : "mail",
                SourceDisplayName: i % 2 == 0 ? "ISLA Timer" : "Mail",
                Title: $"Alert {i}",
                Body: $"Body {i}",
                Category: "Alert",
                IsRead: false,
                IsDismissed: false,
                ExternalId: $"ext-{i}",
                CreatedUtc: baseTime.AddMinutes(i)));
        }

        await _notificationsStore.MarkAllReadAsync();
        IReadOnlyList<NotificationStoredItem> afterRead = await _notificationsStore.LoadAllAsync();
        Assert.All(afterRead, item => Assert.True(item.IsRead));

        await _notificationsStore.PruneRetentionAsync(maxItems: 3);
        IReadOnlyList<NotificationStoredItem> pruned = await _notificationsStore.LoadAllAsync();
        Assert.Equal(3, pruned.Count);
        Assert.Equal(["n4", "n3", "n2"], pruned.Select(x => x.Id).ToArray());

        await _notificationsStore.DismissAllAsync();
        IReadOnlyList<NotificationStoredItem> dismissed = await _notificationsStore.LoadAllAsync();
        Assert.All(dismissed, item => Assert.True(item.IsDismissed));

        await _notificationsStore.ClearAllAsync();
        Assert.Empty(await _notificationsStore.LoadAllAsync());
    }
}
