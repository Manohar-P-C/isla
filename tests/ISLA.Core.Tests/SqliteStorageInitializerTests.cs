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
