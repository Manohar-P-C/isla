using System.Text.Json;
using ISLA.Core.Design;
using ISLA.Core.Settings;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class DesignTokenTests
{
    [Fact]
    public void ResolvePaletteAppliesClampedOpacityAndForcesOpaqueForHighContrast()
    {
        IslandThemePalette dimmed = IslandDesignTokens.ResolvePalette(IslandThemePreset.MidnightGlass, 0.35);
        Assert.Equal((byte)Math.Round(255 * IslandDesignTokens.MinSurfaceOpacity), dimmed.SurfaceBackground.A);
        Assert.Equal(1.0, dimmed.StrokeThicknessDip);

        IslandThemePalette highContrast = IslandDesignTokens.ResolvePalette(IslandThemePreset.HighContrast, 0.80);
        Assert.Equal(255, highContrast.SurfaceBackground.A);
        Assert.Equal(1.5, highContrast.StrokeThicknessDip);
    }

    [Fact]
    public void AllThemePresetsMaintainReadablePrimaryTextContrast()
    {
        foreach (IslandThemePreset preset in IslandDesignTokens.AllPresets)
        {
            IslandThemePalette palette = IslandDesignTokens.ResolvePalette(preset);
            double contrast = palette.PrimaryText.ContrastRatioAgainst(palette.SurfaceBackground);
            Assert.True(contrast >= 7.0, $"Expected AAA-grade contrast for {preset}, got {contrast:F2}");

            double accentContrast = palette.AccentForeground.ContrastRatioAgainst(palette.Accent);
            Assert.True(accentContrast >= 4.5, $"Expected readable accent button contrast for {preset}, got {accentContrast:F2}");
        }
    }

    [Fact]
    public void DeserializeLegacyShellSettingsJsonUsesDefaultAppearanceValues()
    {
        const string legacyJson = """
            {"IsEnabled":true,"PlacementMode":"TopEdgeNotch","HorizontalOffsetDip":12.0,"TopOffsetDip":0.0}
            """;

        IslandShellSettings? settings = JsonSerializer.Deserialize(legacyJson, SettingsJsonContext.Default.IslandShellSettings);
        Assert.NotNull(settings);
        Assert.Equal(IslandPlacementMode.TopEdgeNotch, settings.PlacementMode);
        Assert.True(settings.HoverToExpand);
        Assert.Equal(160, settings.HoverOpenDelayMs);
        Assert.True(settings.AutoCheckUpdates);
        Assert.Equal(IslandThemePreset.ObsidianDark, settings.ThemePreset);
        Assert.Equal(IslandDesignTokens.DefaultSurfaceOpacity, settings.SurfaceOpacity);
    }
}
