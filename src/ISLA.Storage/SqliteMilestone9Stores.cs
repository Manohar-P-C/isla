using System.Globalization;
using ISLA.Core.Modules;
using Microsoft.Data.Sqlite;

namespace ISLA.Storage;

/// <summary>
/// SQLite repository persisting user-authorized AI-agent status sources.
/// </summary>
public sealed class SqliteAgentMonitorStore : IAgentMonitorStore, IDisposable
{
    private const string EnsureTablesSql = """
        CREATE TABLE IF NOT EXISTS agent_authorized_sources (
            source_id TEXT PRIMARY KEY,
            label TEXT NOT NULL,
            target TEXT NOT NULL,
            kind TEXT NOT NULL,
            is_enabled INTEGER NOT NULL
        );
        """;

    private readonly StorageOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteAgentMonitorStore(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<AgentSourceConfigItem>> LoadSourcesAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return [];
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT source_id, label, target, kind, is_enabled
                FROM agent_authorized_sources
                ORDER BY label ASC;
                """;

            List<AgentSourceConfigItem> items = [];
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string rawKind = reader.GetString(3);
                if (!Enum.TryParse(rawKind, ignoreCase: true, out AgentSourceKind kind))
                {
                    kind = AgentSourceKind.AuthorizedFile;
                }

                items.Add(new AgentSourceConfigItem(
                    SourceId: reader.GetString(0),
                    Label: reader.GetString(1),
                    TargetPathOrStem: reader.GetString(2),
                    Kind: kind,
                    IsEnabled: reader.GetInt32(4) != 0));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveSourceAsync(AgentSourceConfigItem source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO agent_authorized_sources (source_id, label, target, kind, is_enabled)
                VALUES ($id, $label, $target, $kind, $enabled)
                ON CONFLICT(source_id) DO UPDATE SET
                    label = excluded.label,
                    target = excluded.target,
                    kind = excluded.kind,
                    is_enabled = excluded.is_enabled;
                """;
            cmd.Parameters.AddWithValue("$id", source.SourceId);
            cmd.Parameters.AddWithValue("$label", source.Label);
            cmd.Parameters.AddWithValue("$target", source.TargetPathOrStem);
            cmd.Parameters.AddWithValue("$kind", source.Kind.ToString());
            cmd.Parameters.AddWithValue("$enabled", source.IsEnabled ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteSourceAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return;
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM agent_authorized_sources WHERE source_id = $id;";
            cmd.Parameters.AddWithValue("$id", sourceId);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
/// SQLite repository persisting pinned web destinations and application shortcuts.
/// </summary>
public sealed class SqliteWebDrawerStore : IWebDrawerStore, IDisposable
{
    private const string EnsureTablesSql = """
        CREATE TABLE IF NOT EXISTS web_destinations (
            id TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            url TEXT NOT NULL,
            open_in_drawer INTEGER NOT NULL,
            sort_order INTEGER NOT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS app_shortcuts (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            target_path TEXT NOT NULL,
            slot_index INTEGER NOT NULL,
            created_utc TEXT NOT NULL
        );
        """;

    private readonly StorageOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteWebDrawerStore(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<PinnedWebDestination>> LoadDestinationsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return [];
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, title, url, open_in_drawer, sort_order, created_utc
                FROM web_destinations
                ORDER BY sort_order ASC, created_utc ASC;
                """;

            List<PinnedWebDestination> items = [];
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                items.Add(new PinnedWebDestination(
                    Id: reader.GetString(0),
                    Title: reader.GetString(1),
                    Url: reader.GetString(2),
                    OpenInDrawer: reader.GetInt32(3) != 0,
                    SortOrder: reader.GetInt32(4),
                    CreatedUtc: DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveDestinationAsync(PinnedWebDestination destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO web_destinations (id, title, url, open_in_drawer, sort_order, created_utc)
                VALUES ($id, $title, $url, $drawer, $order, $createdUtc)
                ON CONFLICT(id) DO UPDATE SET
                    title = excluded.title,
                    url = excluded.url,
                    open_in_drawer = excluded.open_in_drawer,
                    sort_order = excluded.sort_order;
                """;
            cmd.Parameters.AddWithValue("$id", destination.Id);
            cmd.Parameters.AddWithValue("$title", destination.Title);
            cmd.Parameters.AddWithValue("$url", destination.Url);
            cmd.Parameters.AddWithValue("$drawer", destination.OpenInDrawer ? 1 : 0);
            cmd.Parameters.AddWithValue("$order", destination.SortOrder);
            cmd.Parameters.AddWithValue("$createdUtc", destination.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteDestinationAsync(string id, CancellationToken cancellationToken = default)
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
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM web_destinations WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<AppShortcutItem>> LoadShortcutsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return [];
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, target_path, slot_index, created_utc
                FROM app_shortcuts
                ORDER BY slot_index ASC, created_utc ASC;
                """;

            List<AppShortcutItem> items = [];
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                items.Add(new AppShortcutItem(
                    Id: reader.GetString(0),
                    Name: reader.GetString(1),
                    TargetPath: reader.GetString(2),
                    SlotIndex: reader.GetInt32(3),
                    CreatedUtc: DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveShortcutAsync(AppShortcutItem shortcut, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shortcut);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_shortcuts (id, name, target_path, slot_index, created_utc)
                VALUES ($id, $name, $path, $slot, $createdUtc)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    target_path = excluded.target_path,
                    slot_index = excluded.slot_index;
                """;
            cmd.Parameters.AddWithValue("$id", shortcut.Id);
            cmd.Parameters.AddWithValue("$name", shortcut.Name);
            cmd.Parameters.AddWithValue("$path", shortcut.TargetPath);
            cmd.Parameters.AddWithValue("$slot", shortcut.SlotIndex);
            cmd.Parameters.AddWithValue("$createdUtc", shortcut.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteShortcutAsync(string id, CancellationToken cancellationToken = default)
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
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM app_shortcuts WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
