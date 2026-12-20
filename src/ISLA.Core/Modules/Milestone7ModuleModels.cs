namespace ISLA.Core.Modules;

/// <summary>
/// Presentation snapshot for the verified Windows System Controls module.
/// </summary>
public sealed record SystemControlsViewPayload(
    bool HasOutputAudio,
    string OutputDeviceName,
    int VolumePercent,
    bool IsOutputMuted,
    bool HasMicrophone,
    string MicrophoneName,
    bool IsMicrophoneMuted,
    bool IsMicrophoneInUse,
    bool CanAdjustBrightness,
    int? BrightnessPercent,
    string BrightnessStatusText,
    bool IsRadiosAllowed,
    bool HasWifiRadio,
    bool IsWifiOn,
    bool HasBluetoothRadio,
    bool IsBluetoothOn,
    string RadioAccessStatusText,
    string? StatusMessage);

/// <summary>
/// Safe, non-invasive Windows performance metrics snapshot rendered in the Gaming/Performance view.
/// </summary>
public sealed record GamingMetricsViewPayload(
    bool IsPaused,
    int SampleIntervalMs,
    double CpuUsagePercent,
    double MemoryUsagePercent,
    double MemoryUsedGb,
    double MemoryTotalGb,
    string GpuName,
    double? GpuUsagePercent,
    double? GpuMemoryUsedMb,
    double? GpuMemoryTotalMb,
    string GpuMemoryKind,
    string GpuStatusText,
    double? ThermalCelsius,
    string ThermalSourceText,
    double? DwmRefreshHz,
    string FpsBoundaryNote,
    double IslaWorkingSetMb,
    string? ForegroundProcessName,
    bool IsForegroundProtected,
    bool IsOverlaySuppressed);
