using System.Text.Json.Serialization;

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
/// Persisted user preferences governing island placement, interaction, fullscreen rules, and updates.
/// </summary>
public sealed record IslandShellSettings
{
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
