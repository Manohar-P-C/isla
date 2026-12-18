using System.Text.Json.Serialization;
using ISLA.Core.Design;

namespace ISLA.Core.Settings;

public enum IslandPlacementMode
{
    Floating,
    TopEdgeNotch,
}

public enum FullscreenBehavior
{
    Hide,
    KeepCompact,
    KeepVisible,
}

/// <summary>
/// Persisted user preferences governing island placement, interaction, fullscreen rules, appearance, and updates.
/// </summary>
public sealed record IslandShellSettings
{
    public IslandShellSettings()
    {
    }

    [JsonConstructor]
    public IslandShellSettings(
        bool isEnabled = true,
        IslandPlacementMode placementMode = IslandPlacementMode.Floating,
        string? preferredMonitorDeviceName = null,
        double horizontalOffsetDip = 0.0,
        double topOffsetDip = 8.0,
        bool hoverToExpand = true,
        int hoverOpenDelayMs = 160,
        int hoverCloseDelayMs = 280,
        bool autoHideWhenIdle = false,
        FullscreenBehavior fullscreenBehavior = FullscreenBehavior.Hide,
        bool reducedMotion = false,
        IslandThemePreset themePreset = IslandThemePreset.ObsidianDark,
        double surfaceOpacity = IslandDesignTokens.DefaultSurfaceOpacity,
        bool autoCheckUpdates = true)
    {
        IsEnabled = isEnabled;
        PlacementMode = placementMode;
        PreferredMonitorDeviceName = preferredMonitorDeviceName;
        HorizontalOffsetDip = horizontalOffsetDip;
        TopOffsetDip = topOffsetDip;
        HoverToExpand = hoverToExpand;
        HoverOpenDelayMs = hoverOpenDelayMs;
        HoverCloseDelayMs = hoverCloseDelayMs;
        AutoHideWhenIdle = autoHideWhenIdle;
        FullscreenBehavior = fullscreenBehavior;
        ReducedMotion = reducedMotion;
        ThemePreset = themePreset;
        SurfaceOpacity = IslandDesignTokens.ClampSurfaceOpacity(surfaceOpacity);
        AutoCheckUpdates = autoCheckUpdates;
    }

    public bool IsEnabled { get; init; } = true;
    public IslandPlacementMode PlacementMode { get; init; } = IslandPlacementMode.Floating;
    public string? PreferredMonitorDeviceName { get; init; }
    public double HorizontalOffsetDip { get; init; }
    public double TopOffsetDip { get; init; } = 8.0;
    public bool HoverToExpand { get; init; } = true;
    public int HoverOpenDelayMs { get; init; } = 160;
    public int HoverCloseDelayMs { get; init; } = 280;
    public bool AutoHideWhenIdle { get; init; }
    public FullscreenBehavior FullscreenBehavior { get; init; } = FullscreenBehavior.Hide;
    public bool ReducedMotion { get; init; }
    public IslandThemePreset ThemePreset { get; init; } = IslandThemePreset.ObsidianDark;
    public double SurfaceOpacity { get; init; } = IslandDesignTokens.DefaultSurfaceOpacity;
    public bool AutoCheckUpdates { get; init; } = true;
}

/// <summary>
/// Persists and retrieves typed application settings across restarts.
/// </summary>
public interface ISettingsStore
{
    Task<IslandShellSettings> LoadShellSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveShellSettingsAsync(IslandShellSettings settings, CancellationToken cancellationToken = default);
}

[JsonSerializable(typeof(IslandShellSettings))]
[JsonSourceGenerationOptions(WriteIndented = false, UseStringEnumConverter = true)]
public sealed partial class SettingsJsonContext : JsonSerializerContext;
