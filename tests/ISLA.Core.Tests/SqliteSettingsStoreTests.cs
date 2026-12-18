using ISLA.Core.Design;
using ISLA.Core.Settings;
using ISLA.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class SqliteSettingsStoreTests
{
    [Fact]
    public async Task SaveAndLoadShellSettingsPersistsAcrossStoreInstances()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-settings-{Guid.NewGuid():N}");
        try
        {
            AppPaths paths = new(tempRoot);
            StorageOptions options = new(paths.DatabasePath);
            SqliteStorageInitializer initializer = new(options);
            await initializer.InitializeAsync(CancellationToken.None);

            // Idempotent re-initialization
            await initializer.InitializeAsync(CancellationToken.None);

            SqliteSettingsStore writerStore = new(options);
            IslandShellSettings defaults = await writerStore.LoadShellSettingsAsync();
            Assert.True(defaults.IsEnabled);
            Assert.Equal(IslandPlacementMode.Floating, defaults.PlacementMode);

            IslandShellSettings updated = defaults with
            {
                PlacementMode = IslandPlacementMode.TopEdgeNotch,
                PreferredMonitorDeviceName = @"\\.\DISPLAY2",
                HorizontalOffsetDip = -48.5,
                TopOffsetDip = 0.0,
                AutoHideWhenIdle = true,
                FullscreenBehavior = FullscreenBehavior.KeepCompact,
                ReducedMotion = true,
                ThemePreset = IslandThemePreset.SlateFrosted,
                SurfaceOpacity = 0.84,
            };
            await writerStore.SaveShellSettingsAsync(updated);

            SqliteSettingsStore readerStore = new(options);
            IslandShellSettings reloaded = await readerStore.LoadShellSettingsAsync();
            Assert.Equal(updated, reloaded);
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
