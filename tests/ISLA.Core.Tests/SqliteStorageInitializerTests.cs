using ISLA.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class SqliteStorageInitializerTests
{
    [Fact]
    public async Task InitializeAsyncCreatesDatabaseAndSchemaMigrationsTable()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-db-{Guid.NewGuid():N}");
        try
        {
            AppPaths paths = new(tempRoot);
            SqliteStorageInitializer initializer = new(new StorageOptions(paths.DatabasePath));

            await initializer.InitializeAsync(CancellationToken.None);

            Assert.True(File.Exists(paths.DatabasePath));
            await using SqliteConnection connection = new($"Data Source={paths.DatabasePath}");
            await connection.OpenAsync();
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name IN ('schema_migrations', 'app_settings', 'module_settings', 'clipboard_items', 'shelf_items', 'world_clocks', 'todo_items', 'reminder_items', 'notifications_history') ORDER BY name;";
            List<string> tables = [];
            await using (SqliteDataReader reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    tables.Add(reader.GetString(0));
                }
            }

            Assert.Equal(["app_settings", "clipboard_items", "module_settings", "notifications_history", "reminder_items", "schema_migrations", "shelf_items", "todo_items", "world_clocks"], tables);

            IReadOnlyList<ISLA.Core.Diagnostics.SchemaMigrationSummary> migrations = await initializer.GetAppliedMigrationsAsync();
            Assert.Equal([1, 2, 3, 4, 5, 6], [.. migrations.Select(m => m.Version)]);

            // Verify idempotency on second run
            await initializer.InitializeAsync(CancellationToken.None);
            IReadOnlyList<ISLA.Core.Diagnostics.SchemaMigrationSummary> migrationsAfterReinit = await initializer.GetAppliedMigrationsAsync();
            Assert.Equal(6, migrationsAfterReinit.Count);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InitializeAsyncUpgradesPreExistingV1DatabaseWithoutLosingSettings()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-db-v1-{Guid.NewGuid():N}");
        try
        {
            AppPaths paths = new(tempRoot);
            Directory.CreateDirectory(paths.DataDirectory);

            await using (SqliteConnection seedConn = new($"Data Source={paths.DatabasePath}"))
            {
                await seedConn.OpenAsync();
                await using SqliteCommand seedCmd = seedConn.CreateCommand();
                seedCmd.CommandText = """
                    CREATE TABLE schema_migrations (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_utc TEXT NOT NULL);
                    CREATE TABLE app_settings (key TEXT PRIMARY KEY, value_json TEXT NOT NULL, updated_utc TEXT NOT NULL);
                    INSERT INTO schema_migrations (version, name, applied_utc) VALUES (1, '001_create_app_settings', '2026-01-01T00:00:00Z');
                    INSERT INTO app_settings (key, value_json, updated_utc) VALUES ('legacy_key', '{"ok":true}', '2026-01-01T00:00:00Z');
                    """;
                await seedCmd.ExecuteNonQueryAsync();
            }

            SqliteStorageInitializer initializer = new(new StorageOptions(paths.DatabasePath));
            await initializer.InitializeAsync(CancellationToken.None);

            IReadOnlyList<ISLA.Core.Diagnostics.SchemaMigrationSummary> migrations = await initializer.GetAppliedMigrationsAsync();
            Assert.Equal([1, 2, 3, 4, 5, 6], [.. migrations.Select(m => m.Version)]);

            await using SqliteConnection checkConn = new($"Data Source={paths.DatabasePath}");
            await checkConn.OpenAsync();
            await using SqliteCommand checkCmd = checkConn.CreateCommand();
            checkCmd.CommandText = "SELECT value_json FROM app_settings WHERE key = 'legacy_key';";
            string? preserved = (string?)await checkCmd.ExecuteScalarAsync();
            Assert.Equal("{\"ok\":true}", preserved);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
