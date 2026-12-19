using System.Globalization;
using ISLA.Core.Modules;
using Microsoft.Data.Sqlite;

namespace ISLA.Storage;

/// <summary>
/// SQLite repository backing Clipboard history, search, pinning, and retention policies.
/// </summary>
public sealed class SqliteClipboardHistoryStore : IClipboardHistoryStore, IDisposable
{
    private const string EnsureTableSql = """
        CREATE TABLE IF NOT EXISTS clipboard_items (
            id TEXT PRIMARY KEY,
            content_kind TEXT NOT NULL,
            preview_text TEXT NOT NULL,
            full_text TEXT NULL,
            image_bytes BLOB NULL,
            image_width INTEGER NOT NULL,
            image_height INTEGER NOT NULL,
            source_app TEXT NULL,
            content_hash TEXT NOT NULL,
            byte_size INTEGER NOT NULL,
            is_pinned INTEGER NOT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_clipboard_created ON clipboard_items(is_pinned DESC, created_utc DESC);
        """;

    private readonly StorageOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteClipboardHistoryStore(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<ClipboardStoredItem>> LoadAllAsync(CancellationToken cancellationToken = default)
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
                SELECT id, content_kind, preview_text, full_text, image_bytes, image_width, image_height,
                       source_app, content_hash, byte_size, is_pinned, created_utc
                FROM clipboard_items
                ORDER BY is_pinned DESC, created_utc DESC;
                """;

            List<ClipboardStoredItem> items = [];
            await using SqliteDataReader reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                byte[]? imageBytes = reader.IsDBNull(4) ? null : (byte[])reader.GetValue(4);
                items.Add(new ClipboardStoredItem(
                    Id: reader.GetString(0),
                    ContentKind: reader.GetString(1),
                    PreviewText: reader.GetString(2),
                    FullText: reader.IsDBNull(3) ? null : reader.GetString(3),
                    ImageBytes: imageBytes,
                    ImageWidth: reader.GetInt32(5),
                    ImageHeight: reader.GetInt32(6),
                    SourceApp: reader.IsDBNull(7) ? null : reader.GetString(7),
                    ContentHash: reader.GetString(8),
                    ByteSize: reader.GetInt64(9),
                    IsPinned: reader.GetInt64(10) != 0,
                    CreatedUtc: DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertAsync(ClipboardStoredItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO clipboard_items (
                    id, content_kind, preview_text, full_text, image_bytes, image_width, image_height,
                    source_app, content_hash, byte_size, is_pinned, created_utc)
                VALUES (
                    $id, $kind, $preview, $fullText, $imageBytes, $width, $height,
                    $sourceApp, $hash, $byteSize, $isPinned, $createdUtc)
                ON CONFLICT(id) DO UPDATE SET
                    content_kind = excluded.content_kind,
                    preview_text = excluded.preview_text,
                    full_text = excluded.full_text,
                    image_bytes = excluded.image_bytes,
                    image_width = excluded.image_width,
                    image_height = excluded.image_height,
                    source_app = excluded.source_app,
                    content_hash = excluded.content_hash,
                    byte_size = excluded.byte_size,
                    is_pinned = excluded.is_pinned,
                    created_utc = excluded.created_utc;
                """;
            command.Parameters.AddWithValue("$id", item.Id);
            command.Parameters.AddWithValue("$kind", item.ContentKind);
            command.Parameters.AddWithValue("$preview", item.PreviewText);
            command.Parameters.AddWithValue("$fullText", (object?)item.FullText ?? DBNull.Value);
            command.Parameters.AddWithValue("$imageBytes", (object?)item.ImageBytes ?? DBNull.Value);
            command.Parameters.AddWithValue("$width", item.ImageWidth);
            command.Parameters.AddWithValue("$height", item.ImageHeight);
            command.Parameters.AddWithValue("$sourceApp", (object?)item.SourceApp ?? DBNull.Value);
            command.Parameters.AddWithValue("$hash", item.ContentHash);
            command.Parameters.AddWithValue("$byteSize", item.ByteSize);
            command.Parameters.AddWithValue("$isPinned", item.IsPinned ? 1 : 0);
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

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return;
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM clipboard_items WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearUnpinnedOrAllAsync(bool clearPinned, CancellationToken cancellationToken = default)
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
            command.CommandText = clearPinned
                ? "DELETE FROM clipboard_items;"
                : "DELETE FROM clipboard_items WHERE is_pinned = 0;";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PruneRetentionAsync(int maxUnpinnedItems, DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return;
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand expiredCmd = connection.CreateCommand();
            expiredCmd.CommandText = "DELETE FROM clipboard_items WHERE is_pinned = 0 AND created_utc < $cutoff;";
            expiredCmd.Parameters.AddWithValue("$cutoff", cutoffUtc.ToString("O", CultureInfo.InvariantCulture));
            await expiredCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            if (maxUnpinnedItems >= 0)
            {
                await using SqliteCommand limitCmd = connection.CreateCommand();
                limitCmd.CommandText = """
                    DELETE FROM clipboard_items
                    WHERE id IN (
                        SELECT id FROM clipboard_items
                        WHERE is_pinned = 0
                        ORDER BY created_utc DESC
                        LIMIT -1 OFFSET $keepCount
                    );
                    """;
                limitCmd.Parameters.AddWithValue("$keepCount", maxUnpinnedItems);
                await limitCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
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

/// <summary>
/// SQLite repository backing File Shelf pinned and recent entries.
/// </summary>
public sealed class SqliteFileShelfStore : IFileShelfStore, IDisposable
{
    private const string EnsureTableSql = """
        CREATE TABLE IF NOT EXISTS shelf_items (
            id TEXT PRIMARY KEY,
            full_path TEXT NOT NULL UNIQUE,
            display_name TEXT NOT NULL,
            is_directory INTEGER NOT NULL,
            byte_size INTEGER NOT NULL,
            is_pinned INTEGER NOT NULL,
            added_utc TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_shelf_pinned_added ON shelf_items(is_pinned DESC, added_utc DESC);
        """;

    private readonly StorageOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteFileShelfStore(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<ShelfStoredItem>> LoadAllAsync(CancellationToken cancellationToken = default)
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
                SELECT id, full_path, display_name, is_directory, byte_size, is_pinned, added_utc
                FROM shelf_items
                ORDER BY is_pinned DESC, added_utc DESC;
                """;

            List<ShelfStoredItem> items = [];
            await using SqliteDataReader reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                items.Add(new ShelfStoredItem(
                    Id: reader.GetString(0),
                    FullPath: reader.GetString(1),
                    DisplayName: reader.GetString(2),
                    IsDirectory: reader.GetInt64(3) != 0,
                    ByteSize: reader.GetInt64(4),
                    IsPinned: reader.GetInt64(5) != 0,
                    AddedUtc: DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertAsync(ShelfStoredItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO shelf_items (id, full_path, display_name, is_directory, byte_size, is_pinned, added_utc)
                VALUES ($id, $fullPath, $displayName, $isDirectory, $byteSize, $isPinned, $addedUtc)
                ON CONFLICT(full_path) DO UPDATE SET
                    display_name = excluded.display_name,
                    is_directory = excluded.is_directory,
                    byte_size = excluded.byte_size,
                    is_pinned = excluded.is_pinned,
                    added_utc = excluded.added_utc;
                """;
            command.Parameters.AddWithValue("$id", item.Id);
            command.Parameters.AddWithValue("$fullPath", item.FullPath);
            command.Parameters.AddWithValue("$displayName", item.DisplayName);
            command.Parameters.AddWithValue("$isDirectory", item.IsDirectory ? 1 : 0);
            command.Parameters.AddWithValue("$byteSize", item.ByteSize);
            command.Parameters.AddWithValue("$isPinned", item.IsPinned ? 1 : 0);
            command.Parameters.AddWithValue("$addedUtc", item.AddedUtc.ToString("O", CultureInfo.InvariantCulture));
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

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return;
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM shelf_items WHERE id = $id;";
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
        cmd.CommandText = EnsureTableSql;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }
}
