using System.Globalization;
using ISLA.Core.Modules;
using Microsoft.Data.Sqlite;

namespace ISLA.Storage;

/// <summary>
/// Persists per-module enablement, ordering, and scoped JSON settings in SQLite (<c>module_settings</c>).
/// </summary>
public sealed class SqliteModuleSettingsStore : IModuleSettingsStore, IDisposable
{
    private const string EnsureTableSql = """
        CREATE TABLE IF NOT EXISTS module_settings (
            module_id TEXT PRIMARY KEY,
            is_enabled INTEGER NOT NULL,
            display_order INTEGER NOT NULL,
            settings_json TEXT NOT NULL,
            updated_utc TEXT NOT NULL
        );
        """;

    private readonly StorageOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteModuleSettingsStore(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<ModuleSettingsRecord>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return [];
            }

            await using SqliteConnection connection = new($"Data Source={_options.DatabasePath}");
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await EnsureModuleSettingsTableAsync(connection, cancellationToken).ConfigureAwait(false);

            await using SqliteCommand query = connection.CreateCommand();
            query.CommandText = """
                SELECT module_id, is_enabled, display_order, settings_json
                FROM module_settings
                ORDER BY display_order ASC, module_id ASC;
                """;

            List<ModuleSettingsRecord> results = [];
            await using SqliteDataReader reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results.Add(new ModuleSettingsRecord(
                    ModuleId: reader.GetString(0),
                    IsEnabled: reader.GetInt64(1) != 0,
                    DisplayOrder: reader.GetInt32(2),
                    SettingsJson: reader.GetString(3)));
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ModuleSettingsRecord?> LoadAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return null;
            }

            await using SqliteConnection connection = new($"Data Source={_options.DatabasePath}");
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await EnsureModuleSettingsTableAsync(connection, cancellationToken).ConfigureAwait(false);

            await using SqliteCommand query = connection.CreateCommand();
            query.CommandText = """
                SELECT module_id, is_enabled, display_order, settings_json
                FROM module_settings
                WHERE module_id = $moduleId
                LIMIT 1;
                """;
            query.Parameters.AddWithValue("$moduleId", moduleId);

            await using SqliteDataReader reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return new ModuleSettingsRecord(
                ModuleId: reader.GetString(0),
                IsEnabled: reader.GetInt64(1) != 0,
                DisplayOrder: reader.GetInt32(2),
                SettingsJson: reader.GetString(3));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(ModuleSettingsRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? directory = Path.GetDirectoryName(_options.DatabasePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using SqliteConnection connection = new($"Data Source={_options.DatabasePath}");
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS module_settings (
                    module_id TEXT PRIMARY KEY,
                    is_enabled INTEGER NOT NULL,
                    display_order INTEGER NOT NULL,
                    settings_json TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );
                INSERT INTO module_settings (module_id, is_enabled, display_order, settings_json, updated_utc)
                VALUES ($moduleId, $isEnabled, $displayOrder, $settingsJson, $updatedUtc)
                ON CONFLICT(module_id) DO UPDATE SET
                    is_enabled = excluded.is_enabled,
                    display_order = excluded.display_order,
                    settings_json = excluded.settings_json,
                    updated_utc = excluded.updated_utc;
                """;
            command.Parameters.AddWithValue("$moduleId", record.ModuleId);
            command.Parameters.AddWithValue("$isEnabled", record.IsEnabled ? 1 : 0);
            command.Parameters.AddWithValue("$displayOrder", record.DisplayOrder);
            command.Parameters.AddWithValue("$settingsJson", string.IsNullOrWhiteSpace(record.SettingsJson) ? "{}" : record.SettingsJson);
            command.Parameters.AddWithValue("$updatedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task EnsureModuleSettingsTableAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand ensureCmd = connection.CreateCommand();
        ensureCmd.CommandText = EnsureTableSql;
        await ensureCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
