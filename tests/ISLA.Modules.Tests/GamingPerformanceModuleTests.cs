using ISLA.Core.Island;
using ISLA.Core.Modules;
using ISLA.Core.Settings;
using ISLA.Modules.Gaming;
using ISLA.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class GamingPerformanceModuleTests
{
    [Fact]
    public async Task SamplingLoopStartsOnlyWhenActivatedAndStopsOnDeactivateOrPause()
    {
        FakeMetricsService metrics = new()
        {
            CpuPercent = 24.5,
            MemoryPercent = 58.2,
            GpuUsagePercent = 31.0,
            ThermalCelsius = 52.4,
            DwmRefreshHz = 120.0,
        };
        FakeFullscreenDetector detector = new();
        StubModuleContext context = new(GamingPerformanceModule.ModuleId);

        using GamingPerformanceModule module = new(metrics, detector);
        await module.InitializeAsync(context);

        Assert.False(module.IsSamplingLoopActive);
        Assert.Equal(1, metrics.SampleCalls);

        await module.ActivateAsync();
        Assert.True(module.IsSamplingLoopActive);
        Assert.Equal(2, metrics.SampleCalls);
        Assert.Equal("CPU 25% · GPU 31%", module.GetSnapshot().CompactText);

        await module.HandleActionAsync(GamingPerformanceModule.PauseActionId);
        Assert.False(module.IsSamplingLoopActive);
        Assert.Equal("Perf (Paused)", module.GetSnapshot().CompactText);

        await module.HandleActionAsync(GamingPerformanceModule.RefreshActionId);
        Assert.Equal(3, metrics.SampleCalls);
        Assert.False(module.IsSamplingLoopActive);

        await module.HandleActionAsync(GamingPerformanceModule.ResumeActionId);
        Assert.True(module.IsSamplingLoopActive);

        await module.DeactivateAsync();
        Assert.False(module.IsSamplingLoopActive);
    }

    [Fact]
    public async Task IntervalSelectionPersistsAndUnavailableGpuThermalDwmStayExplicit()
    {
        FakeMetricsService metrics = new()
        {
            CpuPercent = 12.0,
            MemoryPercent = 41.0,
            GpuName = "Microsoft Basic Display",
            GpuUsagePercent = null,
            ThermalCelsius = null,
            DwmRefreshHz = null,
        };
        FakeFullscreenDetector detector = new();
        StubModuleContext context = new(GamingPerformanceModule.ModuleId);

        using GamingPerformanceModule module = new(metrics, detector);
        await module.InitializeAsync(context);

        await module.HandleActionAsync("interval:5000");
        GamingSettingsModel persisted = GamingSettingsModel.Parse(context.SavedSettingsJson);
        Assert.Equal(5000, persisted.SampleIntervalMs);

        await module.HandleActionAsync("interval:250");
        persisted = GamingSettingsModel.Parse(context.SavedSettingsJson);
        Assert.Equal(1000, persisted.SampleIntervalMs);

        ModulePresentationSnapshot snap = module.GetSnapshot();
        Assert.Equal("CPU 12% · RAM 41%", snap.CompactText);
        Assert.Contains("GPU N/A · Temp N/A · DWM N/A", snap.DetailText, StringComparison.Ordinal);
        Assert.Contains("never hooks game swapchains", Assert.IsType<GamingMetricsViewPayload>(snap.DetailModel).FpsBoundaryNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OverlaySuppressionStopsSamplingAndSurfacesProtectedForegroundBoundary()
    {
        FakeMetricsService metrics = new() { CpuPercent = 19.0, MemoryPercent = 49.0 };
        FakeFullscreenDetector detector = new();
        IslandStateController controller = new(new IslandShellSettings
        {
            FullscreenBehavior = FullscreenBehavior.KeepVisible,
            OverlayAppRules =
            [
                new OverlayAppRule("valorant", FullscreenBehavior.Hide),
            ],
        });
        StubModuleContext context = new(GamingPerformanceModule.ModuleId);

        using GamingPerformanceModule module = new(metrics, detector, controller);
        await module.InitializeAsync(context);
        await module.ActivateAsync();
        Assert.True(module.IsSamplingLoopActive);

        controller.UpdateForegroundContext(isFullscreenActive: true, foregroundProcessName: "valorant", isProtectedProcess: true);

        await WaitUntilAsync(() =>
            !module.IsSamplingLoopActive &&
            module.GetSnapshot().DetailModel is GamingMetricsViewPayload p &&
            p.IsOverlaySuppressed);
        GamingMetricsViewPayload suppressedPayload = Assert.IsType<GamingMetricsViewPayload>(module.GetSnapshot().DetailModel);
        Assert.True(suppressedPayload.IsOverlaySuppressed);
        Assert.True(suppressedPayload.IsForegroundProtected);
        Assert.Equal("valorant", suppressedPayload.ForegroundProcessName);
        Assert.Equal("Perf (Suppressed)", module.GetSnapshot().CompactText);

        controller.UpdateForegroundContext(isFullscreenActive: false, foregroundProcessName: "notepad", isProtectedProcess: false);
        await WaitUntilAsync(() => module.IsSamplingLoopActive);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 40; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.True(condition(), "Condition was not satisfied within timeout.");
    }

    private sealed class FakeMetricsService : IPerformanceMetricsService
    {
        public int SampleCalls { get; private set; }

        public double CpuPercent { get; set; } = 10.0;

        public double MemoryPercent { get; set; } = 45.0;

        public string GpuName { get; set; } = "Test GPU";

        public double? GpuUsagePercent { get; set; }

        public double? ThermalCelsius { get; set; }

        public double? DwmRefreshHz { get; set; }

        public GamingMetricsViewPayload SampleMetrics(
            bool isOverlaySuppressed,
            string? foregroundProcessName,
            bool isForegroundProtected,
            int sampleIntervalMs,
            bool isPaused)
        {
            SampleCalls++;
            return new GamingMetricsViewPayload(
                IsPaused: isPaused,
                SampleIntervalMs: sampleIntervalMs,
                CpuUsagePercent: CpuPercent,
                MemoryUsagePercent: MemoryPercent,
                MemoryUsedGb: 8.0,
                MemoryTotalGb: 16.0,
                GpuName: GpuName,
                GpuUsagePercent: GpuUsagePercent,
                GpuMemoryUsedMb: GpuUsagePercent.HasValue ? 512.0 : null,
                GpuMemoryTotalMb: GpuUsagePercent.HasValue ? 4096.0 : null,
                GpuMemoryKind: "Dedicated VRAM",
                GpuStatusText: GpuUsagePercent.HasValue ? "PDH live" : "GPU counter unavailable",
                ThermalCelsius: ThermalCelsius,
                ThermalSourceText: ThermalCelsius.HasValue ? "ACPI Thermal Zone" : "Thermal Zone unavailable",
                DwmRefreshHz: DwmRefreshHz,
                FpsBoundaryNote: "Non-invasive DWM composition cadence only; ISLA never hooks game swapchains or injects into processes.",
                IslaWorkingSetMb: 44.5,
                ForegroundProcessName: foregroundProcessName,
                IsForegroundProtected: isForegroundProtected,
                IsOverlaySuppressed: isOverlaySuppressed);
        }
    }

    private sealed class FakeFullscreenDetector : IFullscreenDetector
    {
        public ForegroundWindowAssessment Assessment { get; set; } = new(false, false, "Notepad", "notepad", false);

        public ForegroundWindowAssessment EvaluateCurrentState(nint ignoredOwnHwnd = 0) => Assessment;
    }

    private sealed class StubModuleContext(string moduleId) : IModuleContext
    {
        public string ModuleId { get; } = moduleId;

        public string SavedSettingsJson { get; private set; } = "{}";

        public IIslaEventBus EventBus { get; } = new InMemoryIslaEventBus(NullLogger<InMemoryIslaEventBus>.Instance);

        public IModuleSettingsStore SettingsStore { get; } = new InMemoryModuleSettingsStore();

        public ILogger Logger => NullLogger.Instance;

        public Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModuleSettingsRecord(ModuleId, true, 70, SavedSettingsJson));

        public Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default)
        {
            SavedSettingsJson = settingsJson;
            return Task.CompletedTask;
        }

        public void PublishState(ModulePresentationSnapshot snapshot)
        {
        }
    }
}
