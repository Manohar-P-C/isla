using ISLA.Core.Settings;
using ISLA.Island;
using Microsoft.Extensions.Logging;

namespace ISLA.App;

/// <summary>
/// Centralizes live updates and SQLite persistence for <see cref="IslandShellSettings"/> across the island, tray, and settings UI.
/// </summary>
public sealed partial class IslandSettingsCoordinator
{
    private readonly ISettingsStore _settingsStore;
    private readonly IslandWindow _islandWindow;
    private readonly ILogger<IslandSettingsCoordinator> _logger;

    public IslandSettingsCoordinator(
        ISettingsStore settingsStore,
        IslandWindow islandWindow,
        ILogger<IslandSettingsCoordinator> logger)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(islandWindow);
        ArgumentNullException.ThrowIfNull(logger);

        _settingsStore = settingsStore;
        _islandWindow = islandWindow;
        _logger = logger;
    }

    public IslandShellSettings CurrentSettings { get; private set; } = new();

    public event EventHandler<IslandShellSettings>? SettingsChanged;

    public async Task LoadAndApplyAsync(CancellationToken cancellationToken = default)
    {
        CurrentSettings = await _settingsStore.LoadShellSettingsAsync(cancellationToken);
        _islandWindow.ApplySettings(CurrentSettings);
        SettingsChanged?.Invoke(this, CurrentSettings);
    }

    public async Task UpdateSettingsAsync(
        IslandShellSettings updated,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updated);
        if (updated == CurrentSettings)
        {
            return;
        }

        CurrentSettings = updated;
        _islandWindow.ApplySettings(updated);
        SettingsChanged?.Invoke(this, updated);

        try
        {
            await _settingsStore.SaveShellSettingsAsync(updated, cancellationToken);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogPersistFailed(_logger, ex);
        }
    }

    [LoggerMessage(EventId = 3201, Level = LogLevel.Warning, Message = "Failed to persist updated ISLA shell settings.")]
    private static partial void LogPersistFailed(ILogger logger, Exception exception);
}
