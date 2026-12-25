using System.Globalization;
using ISLA.Core.Island;
using ISLA.Core.Modules;
using ISLA.Windows;
using Microsoft.Extensions.Logging;

namespace ISLA.Modules.Gaming;

/// <summary>
/// ISLA Performance &amp; Gaming telemetry module displaying verified CPU, RAM, GPU, ACPI thermal,
/// DWM display refresh cadence, ISLA footprint, and explicit non-invasive overlay/anti-cheat boundaries.
/// Sampling pauses automatically when inactive, paused, or overlay-suppressed.
/// </summary>
public sealed partial class GamingPerformanceModule : IIslaModule, IDisposable
{
    public const string ModuleId = "isla.gaming";

    public const string RefreshActionId = "refresh";
    public const string PauseActionId = "pause";
    public const string ResumeActionId = "resume";
    public const string TogglePauseActionId = "toggle-pause";
    public const string IntervalPrefix = "interval:";

    private readonly IPerformanceMetricsService _metricsService;
    private readonly IFullscreenDetector _fullscreenDetector;
    private readonly IslandStateController? _stateController;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IModuleContext? _context;
    private GamingSettingsModel _settings = new GamingSettingsModel().Normalize();
    private GamingMetricsViewPayload _payload;
    private CancellationTokenSource? _sampleLoopCts;
    private bool _isActivated;
    private ModulePresentationSnapshot _snapshot;
    private bool _disposed;

    public GamingPerformanceModule(
        IPerformanceMetricsService metricsService,
        IFullscreenDetector fullscreenDetector,
        IslandStateController? stateController = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(metricsService);
        ArgumentNullException.ThrowIfNull(fullscreenDetector);

        _metricsService = metricsService;
        _fullscreenDetector = fullscreenDetector;
        _stateController = stateController;
        _timeProvider = timeProvider ?? TimeProvider.System;

        Descriptor = new ModuleDescriptor(
            Id: ModuleId,
            DisplayName: "Perf",
            Description: "CPU, memory, DXGI/PDH GPU, ACPI thermal, DWM refresh cadence, and safe overlay boundaries.",
            Glyph: "Gaming",
            DefaultOrder: 70,
            EnabledByDefault: false);

        _payload = CreateIdlePlaceholder();
        _snapshot = BuildSnapshot();
    }

    public ModuleDescriptor Descriptor { get; }

    public bool IsSamplingLoopActive => _sampleLoopCts is not null && !_disposed;

    public async Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _context = context;
            ModuleSettingsRecord settingsRecord = await context.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
            _settings = GamingSettingsModel.Parse(settingsRecord.SettingsJson);

            if (_stateController is not null)
            {
                _stateController.StateChanged -= OnShellStateChanged;
                _stateController.StateChanged += OnShellStateChanged;
            }

            SampleNowLocked(forceEvenIfPaused: true);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _isActivated = true;
            SampleNowLocked(forceEvenIfPaused: _settings.IsPaused);
            EnsureSamplingLoopLocked();
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeactivateAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _isActivated = false;
            EnsureSamplingLoopLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task HandleActionAsync(string actionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.Equals(actionId, RefreshActionId, StringComparison.OrdinalIgnoreCase))
            {
                SampleNowLocked(forceEvenIfPaused: true);
            }
            else if (string.Equals(actionId, PauseActionId, StringComparison.OrdinalIgnoreCase))
            {
                _settings = (_settings with { IsPaused = true }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                _payload = _payload with { IsPaused = true };
                EnsureSamplingLoopLocked();
            }
            else if (string.Equals(actionId, ResumeActionId, StringComparison.OrdinalIgnoreCase))
            {
                _settings = (_settings with { IsPaused = false }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                SampleNowLocked(forceEvenIfPaused: false);
                EnsureSamplingLoopLocked();
            }
            else if (string.Equals(actionId, TogglePauseActionId, StringComparison.OrdinalIgnoreCase))
            {
                bool nextPaused = !_settings.IsPaused;
                _settings = (_settings with { IsPaused = nextPaused }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                if (!nextPaused)
                {
                    SampleNowLocked(forceEvenIfPaused: false);
                }
                else
                {
                    _payload = _payload with { IsPaused = true };
                }

                EnsureSamplingLoopLocked();
            }
            else if (actionId.StartsWith(IntervalPrefix, StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(actionId[IntervalPrefix.Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int intervalMs))
            {
                _settings = (_settings with { SampleIntervalMs = intervalMs }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                SampleNowLocked(forceEvenIfPaused: _settings.IsPaused);
                RestartSamplingLoopLocked();
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public ModulePresentationSnapshot GetSnapshot() => _snapshot;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_stateController is not null)
        {
            _stateController.StateChanged -= OnShellStateChanged;
        }

        StopSamplingLoop();
        _gate.Dispose();
    }

    private void OnShellStateChanged(object? sender, IslandStateSnapshot e)
    {
        if (_disposed)
        {
            return;
        }

        bool suppressed = IsOverlaySuppressed();
        if (suppressed)
        {
            StopSamplingLoop();
        }

        _ = Task.Run(async () =>
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                await _gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_disposed)
                    {
                        return;
                    }

                    bool nowSuppressed = IsOverlaySuppressed();
                    (string? fgProc, bool fgProtected) = ResolveForegroundInfoLocked();
                    _payload = _payload with
                    {
                        IsOverlaySuppressed = nowSuppressed,
                        ForegroundProcessName = fgProc,
                        IsForegroundProtected = fgProtected,
                    };

                    EnsureSamplingLoopLocked();
                    PublishSnapshotLocked();
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (ObjectDisposedException)
            {
            }
        });
    }

    private bool IsOverlaySuppressed()
    {
        if (_stateController is null)
        {
            return false;
        }

        return _stateController.Current.VisualState == IslandVisualState.Hidden;
    }

    private (string? ForegroundProcessName, bool IsProtectedProcess) ResolveForegroundInfoLocked()
    {
        if (_stateController is not null)
        {
            return (_stateController.ForegroundProcessName, _stateController.IsProtectedForeground);
        }

        ForegroundWindowAssessment assessment = _fullscreenDetector.EvaluateCurrentState(0);
        return (assessment.ForegroundProcessName, assessment.IsProtectedProcess);
    }

    private void SampleNowLocked(bool forceEvenIfPaused)
    {
        bool suppressed = IsOverlaySuppressed();
        (string? fgProc, bool fgProtected) = ResolveForegroundInfoLocked();

        if (_settings.IsPaused && !forceEvenIfPaused)
        {
            _payload = _payload with
            {
                IsPaused = true,
                SampleIntervalMs = _settings.SampleIntervalMs,
                ForegroundProcessName = fgProc,
                IsForegroundProtected = fgProtected,
                IsOverlaySuppressed = suppressed,
            };
            return;
        }

        _payload = _metricsService.SampleMetrics(
            isOverlaySuppressed: suppressed,
            foregroundProcessName: fgProc,
            isForegroundProtected: fgProtected,
            sampleIntervalMs: _settings.SampleIntervalMs,
            isPaused: _settings.IsPaused);
    }

    private async Task SaveSettingsLockedAsync(CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            await _context.SaveSettingsJsonAsync(_settings.ToJson(), cancellationToken).ConfigureAwait(false);
        }
    }

    private void RestartSamplingLoopLocked()
    {
        StopSamplingLoop();
        EnsureSamplingLoopLocked();
    }

    private void EnsureSamplingLoopLocked()
    {
        bool shouldSample = _isActivated && !_settings.IsPaused && !IsOverlaySuppressed() && !_disposed;
        if (!shouldSample)
        {
            StopSamplingLoop();
            return;
        }

        if (_sampleLoopCts is not null)
        {
            return;
        }

        _sampleLoopCts = new CancellationTokenSource();
        CancellationToken token = _sampleLoopCts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    int intervalMs = Math.Clamp(_settings.SampleIntervalMs, 1000, 5000);
                    await Task.Delay(TimeSpan.FromMilliseconds(intervalMs), _timeProvider, token).ConfigureAwait(false);

                    await _gate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        if (!_isActivated || _settings.IsPaused || IsOverlaySuppressed() || _disposed)
                        {
                            StopSamplingLoop();
                            break;
                        }

                        SampleNowLocked(forceEvenIfPaused: false);
                        PublishSnapshotLocked();
                    }
                    finally
                    {
                        _gate.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (_context is not null)
                    {
                        LogPerformanceSamplingFailed(_context.Logger, ex);
                    }
                }
            }
        }, token);
    }

    private void StopSamplingLoop()
    {
        if (_sampleLoopCts is null)
        {
            return;
        }

        try
        {
            _sampleLoopCts.Cancel();
            _sampleLoopCts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            _sampleLoopCts = null;
        }
    }

    private void PublishSnapshotLocked()
    {
        _snapshot = BuildSnapshot();
        _context?.PublishState(_snapshot);
    }

    private ModulePresentationSnapshot BuildSnapshot()
    {
        string cpuText = string.Create(CultureInfo.InvariantCulture, $"CPU {Math.Round(_payload.CpuUsagePercent, MidpointRounding.AwayFromZero):0}%");
        string ramText = string.Create(CultureInfo.InvariantCulture, $"RAM {Math.Round(_payload.MemoryUsagePercent, MidpointRounding.AwayFromZero):0}%");

        string compactLabel = _payload.IsPaused
            ? "Perf (Paused)"
            : _payload.IsOverlaySuppressed
                ? "Perf (Suppressed)"
                : _payload.GpuUsagePercent.HasValue
                    ? string.Create(CultureInfo.InvariantCulture, $"{cpuText} · GPU {Math.Round(_payload.GpuUsagePercent.Value, MidpointRounding.AwayFromZero):0}%")
                    : string.Create(CultureInfo.InvariantCulture, $"{cpuText} · {ramText}");

        string headline = _payload.IsPaused
            ? "Telemetry sampling paused"
            : string.Create(CultureInfo.InvariantCulture, $"{cpuText} · {ramText} ({_payload.MemoryUsedGb:0.0}/{_payload.MemoryTotalGb:0.0} GB)");

        string gpuPart = _payload.GpuUsagePercent.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"GPU {Math.Round(_payload.GpuUsagePercent.Value, MidpointRounding.AwayFromZero):0}%")
            : "GPU N/A";
        string thermalPart = _payload.ThermalCelsius.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{_payload.ThermalCelsius.Value:0.0}°C")
            : "Temp N/A";
        string refreshPart = _payload.DwmRefreshHz.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{_payload.DwmRefreshHz.Value:0}Hz")
            : "DWM N/A";

        string detail = string.Create(CultureInfo.InvariantCulture, $"{gpuPart} · {thermalPart} · {refreshPart}");

        return ModulePresentationSnapshot.CreateReady(
            ModuleId,
            Descriptor.DisplayName,
            compactLabel,
            headline,
            detail,
            primaryActionId: _settings.IsPaused ? ResumeActionId : PauseActionId,
            primaryActionLabel: _settings.IsPaused ? "Resume" : "Pause",
            secondaryActionId: RefreshActionId,
            secondaryActionLabel: "Sample Now") with
        {
            DetailModel = _payload,
        };
    }

    private GamingMetricsViewPayload CreateIdlePlaceholder() =>
        new(
            IsPaused: _settings.IsPaused,
            SampleIntervalMs: _settings.SampleIntervalMs,
            CpuUsagePercent: 0.0,
            MemoryUsagePercent: 0.0,
            MemoryUsedGb: 0.0,
            MemoryTotalGb: 0.0,
            GpuName: "Detecting GPU...",
            GpuUsagePercent: null,
            GpuMemoryUsedMb: null,
            GpuMemoryTotalMb: null,
            GpuMemoryKind: "DXGI",
            GpuStatusText: "Telemetry initializes on view activation.",
            ThermalCelsius: null,
            ThermalSourceText: "ACPI Thermal Zone unavailable",
            DwmRefreshHz: null,
            FpsBoundaryNote: "Display refresh cadence via DwmGetCompositionTimingInfo; ISLA never hooks game swapchains or injects into processes.",
            IslaWorkingSetMb: 0.0,
            ForegroundProcessName: null,
            IsForegroundProtected: false,
            IsOverlaySuppressed: false);

    [LoggerMessage(EventId = 5801, Level = LogLevel.Warning, Message = "Performance telemetry tick encountered a non-fatal sampling error.")]
    private static partial void LogPerformanceSamplingFailed(ILogger logger, Exception exception);
}
