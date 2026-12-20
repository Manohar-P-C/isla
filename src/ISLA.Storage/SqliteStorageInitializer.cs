using System.Globalization;
using System.Text.Json;
using ISLA.Core;
using ISLA.Core.Diagnostics;
using ISLA.Core.Hosting;
using ISLA.Core.Modules;
using ISLA.Core.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace ISLA.Storage;

/// <summary>
/// Ensures the SQLite database exists with WAL mode and schema migrations applied.
/// </summary>
public sealed class SqliteStorageInitializer(StorageOptions options) : IIslaLifecycleParticipant
{
    private const int InitialSchemaVersion = 1;
    private const int ModuleSettingsSchemaVersion = 2;
    private const int EverydayModulesSchemaVersion = 3;
    private const int WidgetsAndNotificationsSchemaVersion = 4;
    private const int PhoneCompanionSchemaVersion = 5;
    private const int AgentAndDrawerSchemaVersion = 6;

    public string Name => "Storage";

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(options.DatabasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using SqliteConnection connection = new($"Data Source={options.DatabasePath}");
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using SqliteCommand setupCommand = connection.CreateCommand();
        setupCommand.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                applied_utc TEXT NOT NULL
            );
            """;
        await setupCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await ApplyMigrationV1Async(connection, cancellationToken).ConfigureAwait(false);
        await ApplyMigrationV2Async(connection, cancellationToken).ConfigureAwait(false);
        await ApplyMigrationV3Async(connection, cancellationToken).ConfigureAwait(false);
        await ApplyMigrationV4Async(connection, cancellationToken).ConfigureAwait(false);
        await ApplyMigrationV5Async(connection, cancellationToken).ConfigureAwait(false);
        await ApplyMigrationV6Async(connection, cancellationToken).ConfigureAwait(false);
    }

    public Task ShutdownAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<IReadOnlyList<SchemaMigrationSummary>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(options.DatabasePath))
        {
            return [];
        }

        await using SqliteConnection connection = new($"Data Source={options.DatabasePath}");
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using SqliteCommand existsCmd = connection.CreateCommand();
        existsCmd.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name = 'schema_migrations';";
        long hasTable = (long)(await existsCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0L);
        if (hasTable == 0)
        {
            return [];
        }

        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT version, name, applied_utc FROM schema_migrations ORDER BY version;";
        List<SchemaMigrationSummary> results = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new SchemaMigrationSummary(reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
        }

        return results;
    }

    private static async Task<bool> IsMigrationAppliedAsync(
        SqliteConnection connection,
        int version,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand checkCommand = connection.CreateCommand();
        checkCommand.CommandText = "SELECT COUNT(1) FROM schema_migrations WHERE version = $version;";
        checkCommand.Parameters.AddWithValue("$version", version);
        long count = (long)(await checkCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0L);
        return count > 0;
    }

    private static async Task ApplyMigrationV1Async(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        if (await IsMigrationAppliedAsync(connection, InitialSchemaVersion, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await using SqliteTransaction transaction = connection.BeginTransaction();
        await using SqliteCommand migrateCommand = connection.CreateCommand();
        migrateCommand.Transaction = transaction;
        migrateCommand.CommandText = """
            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY,
                value_json TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            INSERT INTO schema_migrations (version, name, applied_utc)
            VALUES ($version, $name, $appliedUtc);
            """;
        migrateCommand.Parameters.AddWithValue("$version", InitialSchemaVersion);
        migrateCommand.Parameters.AddWithValue("$name", "001_create_app_settings");
        migrateCommand.Parameters.AddWithValue("$appliedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await migrateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV2Async(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        if (await IsMigrationAppliedAsync(connection, ModuleSettingsSchemaVersion, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await using SqliteTransaction transaction = connection.BeginTransaction();
        await using SqliteCommand migrateCommand = connection.CreateCommand();
        migrateCommand.Transaction = transaction;
        migrateCommand.CommandText = """
            CREATE TABLE IF NOT EXISTS module_settings (
                module_id TEXT PRIMARY KEY,
                is_enabled INTEGER NOT NULL,
                display_order INTEGER NOT NULL,
                settings_json TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            INSERT INTO schema_migrations (version, name, applied_utc)
            VALUES ($version, $name, $appliedUtc);
            """;
        migrateCommand.Parameters.AddWithValue("$version", ModuleSettingsSchemaVersion);
        migrateCommand.Parameters.AddWithValue("$name", "002_create_module_settings");
        migrateCommand.Parameters.AddWithValue("$appliedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await migrateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV3Async(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        if (await IsMigrationAppliedAsync(connection, EverydayModulesSchemaVersion, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await using SqliteTransaction transaction = connection.BeginTransaction();
        await using SqliteCommand migrateCommand = connection.CreateCommand();
        migrateCommand.Transaction = transaction;
        migrateCommand.CommandText = """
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
            INSERT INTO schema_migrations (version, name, applied_utc)
            VALUES ($version, $name, $appliedUtc);
            """;
        migrateCommand.Parameters.AddWithValue("$version", EverydayModulesSchemaVersion);
        migrateCommand.Parameters.AddWithValue("$name", "003_create_everyday_module_tables");
        migrateCommand.Parameters.AddWithValue("$appliedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await migrateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV4Async(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        if (await IsMigrationAppliedAsync(connection, WidgetsAndNotificationsSchemaVersion, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await using SqliteTransaction transaction = connection.BeginTransaction();
        await using SqliteCommand migrateCommand = connection.CreateCommand();
        migrateCommand.Transaction = transaction;
        migrateCommand.CommandText = """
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
            INSERT INTO schema_migrations (version, name, applied_utc)
            VALUES ($version, $name, $appliedUtc);
            """;
        migrateCommand.Parameters.AddWithValue("$version", WidgetsAndNotificationsSchemaVersion);
        migrateCommand.Parameters.AddWithValue("$name", "004_create_widgets_and_notifications_tables");
        migrateCommand.Parameters.AddWithValue("$appliedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await migrateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV5Async(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        if (await IsMigrationAppliedAsync(connection, PhoneCompanionSchemaVersion, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await using SqliteTransaction transaction = connection.BeginTransaction();
        await using SqliteCommand migrateCommand = connection.CreateCommand();
        migrateCommand.Transaction = transaction;
        migrateCommand.CommandText = """
            CREATE TABLE IF NOT EXISTS phone_paired_devices (
                device_id TEXT PRIMARY KEY,
                device_name TEXT NOT NULL,
                protected_secret_b64 TEXT NOT NULL,
                allow_media INTEGER NOT NULL,
                allow_input INTEGER NOT NULL,
                allow_files INTEGER NOT NULL,
                created_utc TEXT NOT NULL,
                last_seen_utc TEXT NULL,
                last_remote_endpoint TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS phone_transfer_records (
                transfer_id TEXT PRIMARY KEY,
                device_id TEXT NOT NULL,
                device_name TEXT NOT NULL,
                file_name TEXT NOT NULL,
                byte_size INTEGER NOT NULL,
                bytes_received INTEGER NOT NULL,
                sha256_hex TEXT NOT NULL,
                state TEXT NOT NULL,
                saved_path TEXT NULL,
                status_message TEXT NULL,
                created_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_phone_transfers_created ON phone_transfer_records(created_utc DESC);
            INSERT INTO schema_migrations (version, name, applied_utc)
            VALUES ($version, $name, $appliedUtc);
            """;
        migrateCommand.Parameters.AddWithValue("$version", PhoneCompanionSchemaVersion);
        migrateCommand.Parameters.AddWithValue("$name", "005_create_phone_companion_tables");
        migrateCommand.Parameters.AddWithValue("$appliedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await migrateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV6Async(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        if (await IsMigrationAppliedAsync(connection, AgentAndDrawerSchemaVersion, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await using SqliteTransaction transaction = connection.BeginTransaction();
        await using SqliteCommand migrateCommand = connection.CreateCommand();
        migrateCommand.Transaction = transaction;
        migrateCommand.CommandText = """
            CREATE TABLE IF NOT EXISTS agent_authorized_sources (
                source_id TEXT PRIMARY KEY,
                label TEXT NOT NULL,
                target TEXT NOT NULL,
                kind TEXT NOT NULL,
                is_enabled INTEGER NOT NULL
            );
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
            INSERT INTO schema_migrations (version, name, applied_utc)
            VALUES ($version, $name, $appliedUtc);
            """;
        migrateCommand.Parameters.AddWithValue("$version", AgentAndDrawerSchemaVersion);
        migrateCommand.Parameters.AddWithValue("$name", "006_create_agent_and_drawer_tables");
        migrateCommand.Parameters.AddWithValue("$appliedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await migrateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Persists ISLA shell and app settings in the local SQLite database.
/// </summary>
public sealed class SqliteSettingsStore : ISettingsStore, IDisposable
{
    private const string ShellSettingsKey = "shell";
    private readonly StorageOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteSettingsStore(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<IslandShellSettings> LoadShellSettingsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return new IslandShellSettings();
            }

            await using SqliteConnection connection = new($"Data Source={_options.DatabasePath}");
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using SqliteCommand ensureTable = connection.CreateCommand();
            ensureTable.CommandText = """
                CREATE TABLE IF NOT EXISTS app_settings (
                    key TEXT PRIMARY KEY,
                    value_json TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );
                """;
            await ensureTable.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            await using SqliteCommand query = connection.CreateCommand();
            query.CommandText = "SELECT value_json FROM app_settings WHERE key = $key LIMIT 1;";
            query.Parameters.AddWithValue("$key", ShellSettingsKey);

            object? result = await query.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (result is not string json || string.IsNullOrWhiteSpace(json))
            {
                return new IslandShellSettings();
            }

            return JsonSerializer.Deserialize(json, SettingsJsonContext.Default.IslandShellSettings)
                ?? new IslandShellSettings();
        }
        catch (JsonException)
        {
            return new IslandShellSettings();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveShellSettingsAsync(
        IslandShellSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? directory = Path.GetDirectoryName(_options.DatabasePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonSerializer.Serialize(settings, SettingsJsonContext.Default.IslandShellSettings);

            await using SqliteConnection connection = new($"Data Source={_options.DatabasePath}");
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS app_settings (
                    key TEXT PRIMARY KEY,
                    value_json TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );
                INSERT INTO app_settings (key, value_json, updated_utc)
                VALUES ($key, $json, $updatedUtc)
                ON CONFLICT(key) DO UPDATE SET
                    value_json = excluded.value_json,
                    updated_utc = excluded.updated_utc;
                """;
            command.Parameters.AddWithValue("$key", ShellSettingsKey);
            command.Parameters.AddWithValue("$json", json);
            command.Parameters.AddWithValue("$updatedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}

public static class StorageServiceCollectionExtensions
{
    public static IServiceCollection AddIslaStorage(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(sp =>
        {
            AppPaths paths = sp.GetRequiredService<AppPaths>();
            return new StorageOptions(paths.DatabasePath);
        });
        services.AddSingleton<SqliteStorageInitializer>();
        services.AddSingleton<IIslaLifecycleParticipant>(sp => sp.GetRequiredService<SqliteStorageInitializer>());
        services.AddSingleton<ISettingsStore, SqliteSettingsStore>();
        services.AddSingleton<IModuleSettingsStore, SqliteModuleSettingsStore>();
        services.AddSingleton<IClipboardHistoryStore, SqliteClipboardHistoryStore>();
        services.AddSingleton<IFileShelfStore, SqliteFileShelfStore>();
        services.AddSingleton<IWidgetsStore, SqliteWidgetsStore>();
        services.AddSingleton<INotificationsStore, SqliteNotificationsStore>();
        services.AddSingleton<IPhoneCompanionStore, SqlitePhoneCompanionStore>();
        services.AddSingleton<IAgentMonitorStore, SqliteAgentMonitorStore>();
        services.AddSingleton<IWebDrawerStore, SqliteWebDrawerStore>();

        return services;
    }
}
