using ISLA.Core;
using ISLA.Core.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace ISLA.Storage;

/// <summary>
/// Ensures the SQLite database exists with WAL mode and schema migration tracking enabled.
/// </summary>
public sealed class SqliteStorageInitializer(StorageOptions options) : IIslaLifecycleParticipant
{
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

        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                applied_utc TEXT NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task ShutdownAsync(CancellationToken cancellationToken) => Task.CompletedTask;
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
        services.AddSingleton<IIslaLifecycleParticipant, SqliteStorageInitializer>();

        return services;
    }
}
