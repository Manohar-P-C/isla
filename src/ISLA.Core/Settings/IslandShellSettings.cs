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

public enum IslandSizePreset
{
    Compact,
    Standard,
    Large,
}

public enum UpdateChannel
{
    Stable,
    Beta,
}

/// <summary>
/// Per-application overlay suppression override keyed by process executable stem (e.g. "eldenring", "vlc").
/// </summary>
public sealed record OverlayAppRule(string ProcessName, FullscreenBehavior Behavior);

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
        bool autoCheckUpdates = true,
        IReadOnlyList<OverlayAppRule>? overlayAppRules = null,
        IslandSizePreset sizePreset = IslandSizePreset.Standard,
        UpdateChannel updateChannel = UpdateChannel.Stable,
        bool startMinimizedAtLogin = true)
    {
        IsEnabled = isEnabled;
        PlacementMode = placementMode;
        PreferredMonitorDeviceName = preferredMonitorDeviceName;
        HorizontalOffsetDip = horizontalOffsetDip;
        TopOffsetDip = topOffsetDip;
        HoverToExpand = hoverToExpand;
        HoverOpenDelayMs = Math.Clamp(hoverOpenDelayMs, 0, 1000);
        HoverCloseDelayMs = Math.Clamp(hoverCloseDelayMs, 50, 1500);
        AutoHideWhenIdle = autoHideWhenIdle;
        FullscreenBehavior = fullscreenBehavior;
        ReducedMotion = reducedMotion;
        ThemePreset = themePreset;
        SurfaceOpacity = IslandDesignTokens.ClampSurfaceOpacity(surfaceOpacity);
        AutoCheckUpdates = autoCheckUpdates;
        OverlayAppRules = overlayAppRules ?? [];
        SizePreset = sizePreset;
        UpdateChannel = updateChannel;
        StartMinimizedAtLogin = startMinimizedAtLogin;
    }

    public static IslandShellSettings CreateDefault() => new();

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
    public IReadOnlyList<OverlayAppRule> OverlayAppRules { get; init; } = [];
    public IslandSizePreset SizePreset { get; init; } = IslandSizePreset.Standard;
    public UpdateChannel UpdateChannel { get; init; } = UpdateChannel.Stable;
    public bool StartMinimizedAtLogin { get; init; } = true;

    public bool Equals(IslandShellSettings? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return IsEnabled == other.IsEnabled &&
               PlacementMode == other.PlacementMode &&
               string.Equals(PreferredMonitorDeviceName, other.PreferredMonitorDeviceName, StringComparison.Ordinal) &&
               HorizontalOffsetDip == other.HorizontalOffsetDip &&
               TopOffsetDip == other.TopOffsetDip &&
               HoverToExpand == other.HoverToExpand &&
               HoverOpenDelayMs == other.HoverOpenDelayMs &&
               HoverCloseDelayMs == other.HoverCloseDelayMs &&
               AutoHideWhenIdle == other.AutoHideWhenIdle &&
               FullscreenBehavior == other.FullscreenBehavior &&
               ReducedMotion == other.ReducedMotion &&
               ThemePreset == other.ThemePreset &&
               SurfaceOpacity == other.SurfaceOpacity &&
               AutoCheckUpdates == other.AutoCheckUpdates &&
               SizePreset == other.SizePreset &&
               UpdateChannel == other.UpdateChannel &&
               StartMinimizedAtLogin == other.StartMinimizedAtLogin &&
               OverlayAppRules.SequenceEqual(other.OverlayAppRules);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(IsEnabled);
        hash.Add(PlacementMode);
        hash.Add(PreferredMonitorDeviceName, StringComparer.Ordinal);
        hash.Add(HorizontalOffsetDip);
        hash.Add(TopOffsetDip);
        hash.Add(HoverToExpand);
        hash.Add(HoverOpenDelayMs);
        hash.Add(HoverCloseDelayMs);
        hash.Add(AutoHideWhenIdle);
        hash.Add(FullscreenBehavior);
        hash.Add(ReducedMotion);
        hash.Add(ThemePreset);
        hash.Add(SurfaceOpacity);
        hash.Add(AutoCheckUpdates);
        hash.Add(SizePreset);
        hash.Add(UpdateChannel);
        hash.Add(StartMinimizedAtLogin);
        foreach (OverlayAppRule rule in OverlayAppRules)
        {
            hash.Add(rule);
        }

        return hash.ToHashCode();
    }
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
