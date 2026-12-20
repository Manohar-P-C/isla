using System.Globalization;
using ISLA.Core.Modules;
using Microsoft.Data.Sqlite;

namespace ISLA.Storage;

/// <summary>
/// SQLite repository backing world clocks, to-do items, and reminders for the Widgets module.
/// </summary>
public sealed class SqliteWidgetsStore : IWidgetsStore, IDisposable
{
    private const string EnsureTablesSql = """
        CREATE TABLE IF NOT EXISTS world_clocks (
            id TEXT PRIMARY KEY,
            label TEXT NOT NULL,
            time_zone_id TEXT NOT NULL,
            sort_order INTEGER NOT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_world_clocks_order ON world_clocks(sort_order ASC, created_utc ASC);
        CREATE TABLE IF NOT EXISTS todo_items (
            id TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            is_completed INTEGER NOT NULL,
            is_pinned INTEGER NOT NULL,
            due_utc TEXT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_todo_order ON todo_items(is_completed ASC, is_pinned DESC, created_utc DESC);
        CREATE TABLE IF NOT EXISTS reminder_items (
            id TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            due_utc TEXT NOT NULL,
            is_completed INTEGER NOT NULL,
            snoozed_until_utc TEXT NULL,
            notified INTEGER NOT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_reminder_due ON reminder_items(is_completed ASC, due_utc ASC);
        """;

    private readonly StorageOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteWidgetsStore(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<WorldClockStoredItem>> LoadWorldClocksAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return [];
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand query = connection.CreateCommand();
            query.CommandText = """
                SELECT id, label, time_zone_id, sort_order, created_utc
                FROM world_clocks
                ORDER BY sort_order ASC, created_utc ASC;
                """;

            List<WorldClockStoredItem> items = [];
            await using SqliteDataReader reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                items.Add(new WorldClockStoredItem(
                    Id: reader.GetString(0),
                    Label: reader.GetString(1),
                    TimeZoneId: reader.GetString(2),
                    SortOrder: reader.GetInt32(3),
                    CreatedUtc: DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertWorldClockAsync(WorldClockStoredItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO world_clocks (id, label, time_zone_id, sort_order, created_utc)
                VALUES ($id, $label, $tzId, $sortOrder, $createdUtc)
                ON CONFLICT(id) DO UPDATE SET
                    label = excluded.label,
                    time_zone_id = excluded.time_zone_id,
                    sort_order = excluded.sort_order;
                """;
            command.Parameters.AddWithValue("$id", item.Id);
            command.Parameters.AddWithValue("$label", item.Label);
            command.Parameters.AddWithValue("$tzId", item.TimeZoneId);
            command.Parameters.AddWithValue("$sortOrder", item.SortOrder);
            command.Parameters.AddWithValue("$createdUtc", item.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteWorldClockAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        await ExecuteByIdAsync("DELETE FROM world_clocks WHERE id = $id;", id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TodoStoredItem>> LoadTodosAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return [];
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand query = connection.CreateCommand();
            query.CommandText = """
                SELECT id, title, is_completed, is_pinned, due_utc, created_utc
                FROM todo_items
                ORDER BY is_completed ASC, is_pinned DESC, created_utc DESC;
                """;

            List<TodoStoredItem> items = [];
            await using SqliteDataReader reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                DateTimeOffset? dueUtc = reader.IsDBNull(4)
                    ? null
                    : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                items.Add(new TodoStoredItem(
                    Id: reader.GetString(0),
                    Title: reader.GetString(1),
                    IsCompleted: reader.GetInt64(2) != 0,
                    IsPinned: reader.GetInt64(3) != 0,
                    DueUtc: dueUtc,
                    CreatedUtc: DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertTodoAsync(TodoStoredItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO todo_items (id, title, is_completed, is_pinned, due_utc, created_utc)
                VALUES ($id, $title, $isCompleted, $isPinned, $dueUtc, $createdUtc)
                ON CONFLICT(id) DO UPDATE SET
                    title = excluded.title,
                    is_completed = excluded.is_completed,
                    is_pinned = excluded.is_pinned,
                    due_utc = excluded.due_utc;
                """;
            command.Parameters.AddWithValue("$id", item.Id);
            command.Parameters.AddWithValue("$title", item.Title);
            command.Parameters.AddWithValue("$isCompleted", item.IsCompleted ? 1 : 0);
            command.Parameters.AddWithValue("$isPinned", item.IsPinned ? 1 : 0);
            command.Parameters.AddWithValue("$dueUtc", item.DueUtc is { } due ? due.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
            command.Parameters.AddWithValue("$createdUtc", item.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteTodoAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        await ExecuteByIdAsync("DELETE FROM todo_items WHERE id = $id;", id, cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearCompletedTodosAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return;
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM todo_items WHERE is_completed = 1;";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ReminderStoredItem>> LoadRemindersAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return [];
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand query = connection.CreateCommand();
            query.CommandText = """
                SELECT id, title, due_utc, is_completed, snoozed_until_utc, notified, created_utc
                FROM reminder_items
                ORDER BY is_completed ASC, due_utc ASC;
                """;

            List<ReminderStoredItem> items = [];
            await using SqliteDataReader reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                DateTimeOffset? snoozedUntil = reader.IsDBNull(4)
                    ? null
                    : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                items.Add(new ReminderStoredItem(
                    Id: reader.GetString(0),
                    Title: reader.GetString(1),
                    DueUtc: DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    IsCompleted: reader.GetInt64(3) != 0,
                    SnoozedUntilUtc: snoozedUntil,
                    Notified: reader.GetInt64(5) != 0,
                    CreatedUtc: DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertReminderAsync(ReminderStoredItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO reminder_items (id, title, due_utc, is_completed, snoozed_until_utc, notified, created_utc)
                VALUES ($id, $title, $dueUtc, $isCompleted, $snoozedUntilUtc, $notified, $createdUtc)
                ON CONFLICT(id) DO UPDATE SET
                    title = excluded.title,
                    due_utc = excluded.due_utc,
                    is_completed = excluded.is_completed,
                    snoozed_until_utc = excluded.snoozed_until_utc,
                    notified = excluded.notified;
                """;
            command.Parameters.AddWithValue("$id", item.Id);
            command.Parameters.AddWithValue("$title", item.Title);
            command.Parameters.AddWithValue("$dueUtc", item.DueUtc.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$isCompleted", item.IsCompleted ? 1 : 0);
            command.Parameters.AddWithValue(
                "$snoozedUntilUtc",
                item.SnoozedUntilUtc is { } snooze ? snooze.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
            command.Parameters.AddWithValue("$notified", item.Notified ? 1 : 0);
            command.Parameters.AddWithValue("$createdUtc", item.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteReminderAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        await ExecuteByIdAsync("DELETE FROM reminder_items WHERE id = $id;", id, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteByIdAsync(string sql, string id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return;
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$id", id);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SqliteConnection> OpenEnsuredConnectionAsync(CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(_options.DatabasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        SqliteConnection connection = new($"Data Source={_options.DatabasePath}");
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = EnsureTablesSql;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }
}

/// <summary>
/// SQLite repository backing notification history, read/dismissed states, and bounded retention.
/// </summary>
public sealed class SqliteNotificationsStore : INotificationsStore, IDisposable
{
    private const string EnsureTableSql = """
        CREATE TABLE IF NOT EXISTS notifications_history (
            id TEXT PRIMARY KEY,
            source_app TEXT NOT NULL,
            source_display_name TEXT NOT NULL,
            title TEXT NOT NULL,
            body TEXT NOT NULL,
            category TEXT NOT NULL,
            is_read INTEGER NOT NULL,
            is_dismissed INTEGER NOT NULL,
            external_id TEXT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_notifications_created ON notifications_history(created_utc DESC);
        """;

    private readonly StorageOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteNotificationsStore(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<NotificationStoredItem>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return [];
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand query = connection.CreateCommand();
            query.CommandText = """
                SELECT id, source_app, source_display_name, title, body, category, is_read, is_dismissed, external_id, created_utc
                FROM notifications_history
                ORDER BY created_utc DESC;
                """;

            List<NotificationStoredItem> items = [];
            await using SqliteDataReader reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                items.Add(new NotificationStoredItem(
                    Id: reader.GetString(0),
                    SourceAppId: reader.GetString(1),
                    SourceDisplayName: reader.GetString(2),
                    Title: reader.GetString(3),
                    Body: reader.GetString(4),
                    Category: reader.GetString(5),
                    IsRead: reader.GetInt64(6) != 0,
                    IsDismissed: reader.GetInt64(7) != 0,
                    ExternalId: reader.IsDBNull(8) ? null : reader.GetString(8),
                    CreatedUtc: DateTimeOffset.Parse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertAsync(NotificationStoredItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO notifications_history (
                    id, source_app, source_display_name, title, body, category, is_read, is_dismissed, external_id, created_utc)
                VALUES (
                    $id, $sourceApp, $sourceDisplayName, $title, $body, $category, $isRead, $isDismissed, $externalId, $createdUtc)
                ON CONFLICT(id) DO UPDATE SET
                    source_app = excluded.source_app,
                    source_display_name = excluded.source_display_name,
                    title = excluded.title,
                    body = excluded.body,
                    category = excluded.category,
                    is_read = excluded.is_read,
                    is_dismissed = excluded.is_dismissed,
                    external_id = excluded.external_id,
                    created_utc = excluded.created_utc;
                """;
            command.Parameters.AddWithValue("$id", item.Id);
            command.Parameters.AddWithValue("$sourceApp", item.SourceAppId);
            command.Parameters.AddWithValue("$sourceDisplayName", item.SourceDisplayName);
            command.Parameters.AddWithValue("$title", item.Title);
            command.Parameters.AddWithValue("$body", item.Body);
            command.Parameters.AddWithValue("$category", item.Category);
            command.Parameters.AddWithValue("$isRead", item.IsRead ? 1 : 0);
            command.Parameters.AddWithValue("$isDismissed", item.IsDismissed ? 1 : 0);
            command.Parameters.AddWithValue("$externalId", item.ExternalId ?? (object)DBNull.Value);
            command.Parameters.AddWithValue("$createdUtc", item.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        await ExecuteSqlAsync(
            "DELETE FROM notifications_history WHERE id = $id;",
            cmd => cmd.Parameters.AddWithValue("$id", id),
            cancellationToken).ConfigureAwait(false);
    }

    public Task MarkAllReadAsync(CancellationToken cancellationToken = default) =>
        ExecuteSqlAsync("UPDATE notifications_history SET is_read = 1 WHERE is_read = 0;", null, cancellationToken);

    public Task DismissAllAsync(CancellationToken cancellationToken = default) =>
        ExecuteSqlAsync("UPDATE notifications_history SET is_dismissed = 1, is_read = 1 WHERE is_dismissed = 0;", null, cancellationToken);

    public Task ClearAllAsync(CancellationToken cancellationToken = default) =>
        ExecuteSqlAsync("DELETE FROM notifications_history;", null, cancellationToken);

    public async Task PruneRetentionAsync(int maxItems, CancellationToken cancellationToken = default)
    {
        if (maxItems < 0)
        {
            return;
        }

        await ExecuteSqlAsync(
            """
            DELETE FROM notifications_history
            WHERE id IN (
                SELECT id FROM notifications_history
                ORDER BY created_utc DESC
                LIMIT -1 OFFSET $keepCount
            );
            """,
            cmd => cmd.Parameters.AddWithValue("$keepCount", maxItems),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteSqlAsync(
        string sql,
        Action<SqliteCommand>? bindParameters,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return;
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            bindParameters?.Invoke(command);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SqliteConnection> OpenEnsuredConnectionAsync(CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(_options.DatabasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        SqliteConnection connection = new($"Data Source={_options.DatabasePath}");
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = EnsureTableSql;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }
}
