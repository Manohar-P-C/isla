using System.Collections.Concurrent;

namespace ISLA.Core.Modules;

/// <summary>
/// Thread-safe fallback <see cref="IModuleSettingsStore"/> used when persistent database storage is not registered.
/// </summary>
public sealed class InMemoryModuleSettingsStore : IModuleSettingsStore
{
    private readonly ConcurrentDictionary<string, ModuleSettingsRecord> _records = new(StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlyList<ModuleSettingsRecord>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<ModuleSettingsRecord> snapshot = [.. _records.Values.OrderBy(r => r.DisplayOrder).ThenBy(r => r.ModuleId, StringComparer.OrdinalIgnoreCase)];
        return Task.FromResult(snapshot);
    }

    public Task<ModuleSettingsRecord?> LoadAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        cancellationToken.ThrowIfCancellationRequested();
        _records.TryGetValue(moduleId, out ModuleSettingsRecord? record);
        return Task.FromResult(record);
    }

    public Task SaveAsync(ModuleSettingsRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        cancellationToken.ThrowIfCancellationRequested();
        _records[record.ModuleId] = record;
        return Task.CompletedTask;
    }
}
