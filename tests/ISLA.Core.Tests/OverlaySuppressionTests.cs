using System.Text.Json;
using ISLA.Core.Island;
using ISLA.Core.Settings;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class OverlaySuppressionTests
{
    [Fact]
    public void PerAppOverlayRulesOverrideFullscreenAndSuppressWindowedAppsCleanly()
    {
        IslandShellSettings settings = new(
            fullscreenBehavior: FullscreenBehavior.Hide,
            overlayAppRules:
            [
                new OverlayAppRule("game.exe", FullscreenBehavior.KeepCompact),
                new OverlayAppRule("meeting", FullscreenBehavior.Hide),
                new OverlayAppRule("player", FullscreenBehavior.KeepVisible),
            ]);

        IslandStateController controller = new(settings);
        controller.ToggleExpanded();
        Assert.Equal(IslandVisualState.Expanded, controller.Current.VisualState);

        // Windowed "meeting" app explicitly suppressed to Hidden by per-app Hide rule
        controller.UpdateForegroundContext(isFullscreenActive: false, foregroundProcessName: "meeting.exe", isProtectedProcess: false);
        Assert.Equal(IslandVisualState.Hidden, controller.Current.VisualState);
        Assert.True(controller.Current.IsSuppressedByFullscreen);

        // Anti-cheat protected fullscreen game with KeepCompact rule shows non-expanding compact pill
        controller.UpdateForegroundContext(isFullscreenActive: true, foregroundProcessName: "game", isProtectedProcess: true);
        Assert.Equal(IslandVisualState.Compact, controller.Current.VisualState);
        Assert.True(controller.IsProtectedForeground);

        // Fullscreen "player" app allowed by KeepVisible rule
        controller.UpdateForegroundContext(isFullscreenActive: true, foregroundProcessName: "player.exe", isProtectedProcess: false);
        Assert.True(controller.Current.VisualState is IslandVisualState.Collapsed or IslandVisualState.Compact);
        Assert.False(controller.Current.IsSuppressedByFullscreen);
    }

    [Fact]
    public void LegacySettingsJsonWithoutOverlayRulesDeserializesSafely()
    {
        const string legacyJson = """{"isEnabled":true,"placementMode":"Floating","fullscreenBehavior":"Hide"}""";
        IslandShellSettings? parsed = JsonSerializer.Deserialize(legacyJson, SettingsJsonContext.Default.IslandShellSettings);
        Assert.NotNull(parsed);
        Assert.Empty(parsed.OverlayAppRules);

        IslandShellSettings updated = parsed with
        {
            OverlayAppRules = [new OverlayAppRule("valorant", FullscreenBehavior.Hide)],
        };
        string roundtrippedJson = JsonSerializer.Serialize(updated, SettingsJsonContext.Default.IslandShellSettings);
        IslandShellSettings? reloaded = JsonSerializer.Deserialize(roundtrippedJson, SettingsJsonContext.Default.IslandShellSettings);
        Assert.NotNull(reloaded);
        OverlayAppRule rule = Assert.Single(reloaded.OverlayAppRules);
        Assert.Equal("valorant", rule.ProcessName);
        Assert.Equal(FullscreenBehavior.Hide, rule.Behavior);
    }
}
