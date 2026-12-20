using System.Diagnostics;
using ISLA.Core.Modules;
using Xunit;

namespace ISLA.Windows.Tests;

public sealed class SystemControlsAndMetricsTests
{
    [Fact]
    public void CpuDeltaAndKelvinConversionCalculateAccurateBoundedValues()
    {
        // Idle 500, KernelDelta 1000 (includes idle 500), UserDelta 1000 => total 2000, busy 1500 => 75.0%
        double cpu = Win32PerformanceMetricsService.ComputeCpuPercent(
            prevIdle: 1000, prevKernel: 2000, prevUser: 3000,
            curIdle: 1500, curKernel: 3000, curUser: 4000);
        Assert.Equal(75.0, cpu);

        // Zero delta or counter wrap handles gracefully without overflow
        Assert.Equal(0.0, Win32PerformanceMetricsService.ComputeCpuPercent(100, 100, 100, 100, 100, 100));
        Assert.Equal(0.0, Win32PerformanceMetricsService.ComputeCpuPercent(500, 500, 500, 100, 100, 100));

        // Kelvin thermal sanity bounds
        Assert.Equal(27.9, Win32PerformanceMetricsService.ConvertKelvinToCelsius(301.0));
        Assert.Null(Win32PerformanceMetricsService.ConvertKelvinToCelsius(0.0));
        Assert.Null(Win32PerformanceMetricsService.ConvertKelvinToCelsius(500.0));
        Assert.Null(Win32PerformanceMetricsService.ConvertKelvinToCelsius(double.NaN));
    }

    [Fact]
    public void PerformanceMetricsSampleExecutesQuicklyWithNonInvasiveBoundaries()
    {
        using Win32PerformanceMetricsService service = new();
        Stopwatch sw = Stopwatch.StartNew();
        _ = service.SampleMetrics(false, "notepad", false, 2000, false);
        GamingMetricsViewPayload second = service.SampleMetrics(false, "notepad", false, 2000, false);
        sw.Stop();

        Assert.True(second.MemoryTotalGb > 0);
        Assert.True(second.IslaWorkingSetMb > 0);
        Assert.Contains("anti-cheat", second.FpsBoundaryNote, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(sw.ElapsedMilliseconds, 0, 2000);
    }

    [Fact]
    public void FullscreenDetectorSafelyInspectsCurrentProcessAndNeverEscalatesForPidZeroOrProtected()
    {
        uint currentPid = (uint)Environment.ProcessId;
        (string? name, bool isProtected) = FullscreenDetector.InspectForegroundProcess(currentPid);
        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.False(isProtected);

        (string? pidZeroName, bool pidZeroProtected) = FullscreenDetector.InspectForegroundProcess(0);
        Assert.Null(pidZeroName);
        Assert.False(pidZeroProtected);

        Assert.Equal(0, Win32SystemControlService.NormalizePercent(-20));
        Assert.Equal(100, Win32SystemControlService.NormalizePercent(250));
    }

    [Fact]
    public async Task SystemControlServiceReadsHardwareSafelyWithoutThrowing()
    {
        Win32SystemControlService controls = new();
        SystemControlsViewPayload payload = await controls.ReadStatusAsync();

        Assert.False(string.IsNullOrWhiteSpace(payload.OutputDeviceName));
        Assert.False(string.IsNullOrWhiteSpace(payload.BrightnessStatusText));
        Assert.False(string.IsNullOrWhiteSpace(payload.RadioAccessStatusText));
        Assert.False(controls.TryOpenWindowsSettings("https://example.com", out _));
    }
}
