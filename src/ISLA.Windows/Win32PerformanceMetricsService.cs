using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using ISLA.Core.Modules;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.System.SystemInformation;

namespace ISLA.Windows;

/// <summary>
/// Samples verified user-mode Windows CPU, RAM, GPU, thermal zone, DWM cadence, and self-overhead metrics.
/// </summary>
public interface IPerformanceMetricsService
{
    GamingMetricsViewPayload SampleMetrics(
        bool isOverlaySuppressed,
        string? foregroundProcessName,
        bool isForegroundProtected,
        int sampleIntervalMs,
        bool isPaused);
}

/// <summary>
/// Zero-injection Windows performance telemetry reader combining <c>GetSystemTimes</c>,
/// <c>GlobalMemoryStatusEx</c>, DXGI adapter/VRAM queries, PDH GPU/Thermal counters, and DWM timing.
/// </summary>
public sealed unsafe class Win32PerformanceMetricsService : IPerformanceMetricsService, IDisposable
{
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhFmtNoCap100 = 0x00008000;
    private const uint PdhCstatusValid = 0x00000000;
    private const uint PdhCstatusNewData = 0x00000001;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    private readonly object _sync = new();
    private bool _hasPrevCpuSample;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;

    private nint _pdhQuery;
    private nint _gpuCounter;
    private nint _thermalCounter;
    private bool _pdhInitialized;
    private bool _disposed;

    public GamingMetricsViewPayload SampleMetrics(
        bool isOverlaySuppressed,
        string? foregroundProcessName,
        bool isForegroundProtected,
        int sampleIntervalMs,
        bool isPaused)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new GamingMetricsViewPayload(
                isPaused, sampleIntervalMs, 0, 0, 0, 0,
                "Non-Windows Host", null, null, null, "N/A", "Metrics require Windows",
                null, "Unavailable", null, "Non-Windows", 0,
                foregroundProcessName, isForegroundProtected, isOverlaySuppressed);
        }

        lock (_sync)
        {
            double cpuPercent = ReadCpuPercent();
            (double memPercent, double usedGb, double totalGb) = ReadMemoryMetrics();
            (string gpuName, double? dedicatedTotalMb, double? currentUsageMb, string memKind) = ReadDxgiGpuInfo();
            (double? gpuPercent, double? thermalCelsius, string thermalSource, string gpuNote) = ReadPdhGpuAndThermal();
            double? dwmHz = ReadDwmRefreshRateHz();
            double processMb = Math.Round(Environment.WorkingSet / (1024.0 * 1024.0), 1);

            string gpuStatusText = gpuPercent.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"{gpuPercent.Value:F0}% 3D · PDH WDDM")
                : gpuNote;

            return new GamingMetricsViewPayload(
                IsPaused: isPaused,
                SampleIntervalMs: sampleIntervalMs,
                CpuUsagePercent: cpuPercent,
                MemoryUsagePercent: memPercent,
                MemoryUsedGb: usedGb,
                MemoryTotalGb: totalGb,
                GpuName: gpuName,
                GpuUsagePercent: gpuPercent,
                GpuMemoryUsedMb: currentUsageMb,
                GpuMemoryTotalMb: dedicatedTotalMb,
                GpuMemoryKind: memKind,
                GpuStatusText: gpuStatusText,
                ThermalCelsius: thermalCelsius,
                ThermalSourceText: thermalSource,
                DwmRefreshHz: dwmHz,
                FpsBoundaryNote: "Per-app game FPS omitted (non-invasive mode avoids DLL injection & anti-cheat conflicts).",
                IslaWorkingSetMb: processMb,
                ForegroundProcessName: foregroundProcessName,
                IsForegroundProtected: isForegroundProtected,
                IsOverlaySuppressed: isOverlaySuppressed);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_pdhQuery != 0)
            {
                _ = PdhInterop.PdhCloseQuery(_pdhQuery);
                _pdhQuery = 0;
                _gpuCounter = 0;
                _thermalCounter = 0;
            }
        }
    }

    internal static double ComputeCpuPercent(
        ulong prevIdle,
        ulong prevKernel,
        ulong prevUser,
        ulong curIdle,
        ulong curKernel,
        ulong curUser)
    {
        if (curIdle < prevIdle || curKernel < prevKernel || curUser < prevUser)
        {
            return 0.0;
        }

        ulong idleDelta = curIdle - prevIdle;
        ulong kernelDelta = curKernel - prevKernel;
        ulong userDelta = curUser - prevUser;
        ulong totalDelta = kernelDelta + userDelta;
        if (totalDelta == 0 || totalDelta < idleDelta)
        {
            return 0.0;
        }

        double busy = totalDelta - idleDelta;
        return Math.Round(Math.Clamp((busy / totalDelta) * 100.0, 0.0, 100.0), 1);
    }

    internal static double? ConvertKelvinToCelsius(double rawKelvin)
    {
        if (double.IsNaN(rawKelvin) || double.IsInfinity(rawKelvin) || rawKelvin < 200.0 || rawKelvin > 450.0)
        {
            return null;
        }

        return Math.Round(rawKelvin - 273.15, 1);
    }

    private double ReadCpuPercent()
    {
        if (!PInvoke.GetSystemTimes(out FILETIME idleFt, out FILETIME kernelFt, out FILETIME userFt))
        {
            return 0.0;
        }

        ulong curIdle = FileTimeToUInt64(idleFt);
        ulong curKernel = FileTimeToUInt64(kernelFt);
        ulong curUser = FileTimeToUInt64(userFt);

        if (!_hasPrevCpuSample)
        {
            _hasPrevCpuSample = true;
            _prevIdle = curIdle;
            _prevKernel = curKernel;
            _prevUser = curUser;
            return 0.0;
        }

        double pct = ComputeCpuPercent(_prevIdle, _prevKernel, _prevUser, curIdle, curKernel, curUser);
        _prevIdle = curIdle;
        _prevKernel = curKernel;
        _prevUser = curUser;
        return pct;
    }

    private static (double Percent, double UsedGb, double TotalGb) ReadMemoryMetrics()
    {
        MEMORYSTATUSEX status = new()
        {
            dwLength = (uint)sizeof(MEMORYSTATUSEX),
        };
        if (!PInvoke.GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
        {
            return (0, 0, 0);
        }

        double totalGb = status.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        double availGb = status.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
        double usedGb = Math.Max(0, totalGb - availGb);
        double pct = Math.Clamp(status.dwMemoryLoad, 0, 100);
        return (pct, Math.Round(usedGb, 1), Math.Round(totalGb, 1));
    }

    private static (string Name, double? TotalMb, double? UsedMb, string Kind) ReadDxgiGpuInfo()
    {
        IDXGIFactory1? factory = null;
        IDXGIAdapter1? adapter1 = null;

        try
        {
            HRESULT hr = PInvoke.CreateDXGIFactory1(out factory);
            if (hr.Failed || factory is null)
            {
                return ("GPU unavailable", null, null, "DXGI");
            }

            factory.EnumAdapters1(0, out adapter1);
            if (adapter1 is null)
            {
                return ("GPU unavailable", null, null, "DXGI");
            }

            DXGI_ADAPTER_DESC1 desc = adapter1.GetDesc1();
            string name = desc.Description.ToString().Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "Primary GPU";
            }

            double dedicatedTotalMb = desc.DedicatedVideoMemory / (1024.0 * 1024.0);
            double sharedTotalMb = desc.SharedSystemMemory / (1024.0 * 1024.0);
            bool useSharedAsPrimary = dedicatedTotalMb <= 256.0 && sharedTotalMb > dedicatedTotalMb;

            double? totalMb = useSharedAsPrimary ? Math.Round(sharedTotalMb, 0) : Math.Round(dedicatedTotalMb, 0);
            string kind = useSharedAsPrimary ? "Shared GPU Memory" : "Dedicated VRAM";
            double? usedMb = null;

            if (adapter1 is IDXGIAdapter3 adapter3)
            {
                DXGI_MEMORY_SEGMENT_GROUP segment = useSharedAsPrimary
                    ? DXGI_MEMORY_SEGMENT_GROUP.DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL
                    : DXGI_MEMORY_SEGMENT_GROUP.DXGI_MEMORY_SEGMENT_GROUP_LOCAL;
                adapter3.QueryVideoMemoryInfo(0, segment, out DXGI_QUERY_VIDEO_MEMORY_INFO memInfo);
                usedMb = Math.Round(memInfo.CurrentUsage / (1024.0 * 1024.0), 0);
            }

            return (name, totalMb, usedMb, kind);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or DllNotFoundException)
        {
            return ("GPU unavailable", null, null, "DXGI");
        }
        finally
        {
            if (adapter1 is not null && Marshal.IsComObject(adapter1))
            {
                Marshal.ReleaseComObject(adapter1);
            }

            if (factory is not null && Marshal.IsComObject(factory))
            {
                Marshal.ReleaseComObject(factory);
            }
        }
    }

    private (double? GpuPercent, double? ThermalCelsius, string ThermalSource, string GpuNote) ReadPdhGpuAndThermal()
    {
        if (_disposed)
        {
            return (null, null, "Unavailable", "Disposed");
        }

        if (!_pdhInitialized)
        {
            _pdhInitialized = true;
            if (PdhInterop.PdhOpenQueryW(null, 0, out _pdhQuery) == 0 && _pdhQuery != 0)
            {
                if (PdhInterop.PdhAddEnglishCounterW(_pdhQuery, @"\GPU Engine(*engtype_3D)\Utilization Percentage", 0, out _gpuCounter) != 0)
                {
                    _gpuCounter = 0;
                }

                if (PdhInterop.PdhAddEnglishCounterW(_pdhQuery, @"\Thermal Zone Information(*)\Temperature", 0, out _thermalCounter) != 0)
                {
                    _thermalCounter = 0;
                }

                _ = PdhInterop.PdhCollectQueryData(_pdhQuery);
            }
        }

        if (_pdhQuery == 0 || PdhInterop.PdhCollectQueryData(_pdhQuery) != 0)
        {
            return (null, null, "Unavailable (No ACPI thermal counter)", "PDH GPU counter unavailable");
        }

        double? gpuUtil = null;
        if (_gpuCounter != 0 && TryReadCounterArraySum(_gpuCounter, out double gpuSum))
        {
            gpuUtil = Math.Round(Math.Clamp(gpuSum, 0.0, 100.0), 1);
        }

        double? tempC = null;
        string thermalSource = "Unavailable (No non-admin sensor)";
        if (_thermalCounter != 0 && TryReadCounterArrayMax(_thermalCounter, out double maxKelvin))
        {
            tempC = ConvertKelvinToCelsius(maxKelvin);
            if (tempC.HasValue)
            {
                thermalSource = "ACPI Thermal Zone";
            }
        }

        string gpuNote = gpuUtil.HasValue ? "PDH 3D Engine" : "GPU load unavailable cleanly";
        return (gpuUtil, tempC, thermalSource, gpuNote);
    }

    private static bool TryReadCounterArraySum(nint counterHandle, out double sum)
    {
        sum = 0;
        if (!TryReadFormattedArray(counterHandle, out PdhInterop.PDH_FMT_COUNTERVALUE_ITEM[] items))
        {
            return false;
        }

        bool anyValid = false;
        foreach (PdhInterop.PDH_FMT_COUNTERVALUE_ITEM item in items)
        {
            if (item.FmtValue.CStatus is PdhCstatusValid or PdhCstatusNewData)
            {
                sum += Math.Max(0, item.FmtValue.doubleValue);
                anyValid = true;
            }
        }

        return anyValid;
    }

    private static bool TryReadCounterArrayMax(nint counterHandle, out double maxVal)
    {
        maxVal = double.MinValue;
        if (!TryReadFormattedArray(counterHandle, out PdhInterop.PDH_FMT_COUNTERVALUE_ITEM[] items))
        {
            return false;
        }

        bool anyValid = false;
        foreach (PdhInterop.PDH_FMT_COUNTERVALUE_ITEM item in items)
        {
            if (item.FmtValue.CStatus is PdhCstatusValid or PdhCstatusNewData)
            {
                if (item.FmtValue.doubleValue > maxVal)
                {
                    maxVal = item.FmtValue.doubleValue;
                }

                anyValid = true;
            }
        }

        return anyValid;
    }

    private static bool TryReadFormattedArray(nint counterHandle, out PdhInterop.PDH_FMT_COUNTERVALUE_ITEM[] items)
    {
        items = [];
        uint bufferSize = 0;
        uint itemCount = 0;

        int status = PdhInterop.PdhGetFormattedCounterArrayW(
            counterHandle,
            PdhFmtDouble | PdhFmtNoCap100,
            ref bufferSize,
            ref itemCount,
            0);

        if (status != PdhMoreData || bufferSize == 0 || bufferSize > 1024 * 1024)
        {
            return false;
        }

        nint buffer = Marshal.AllocHGlobal((int)bufferSize);
        try
        {
            status = PdhInterop.PdhGetFormattedCounterArrayW(
                counterHandle,
                PdhFmtDouble | PdhFmtNoCap100,
                ref bufferSize,
                ref itemCount,
                buffer);

            if (status != 0 || itemCount == 0)
            {
                return false;
            }

            int stride = Marshal.SizeOf<PdhInterop.PDH_FMT_COUNTERVALUE_ITEM>();
            items = new PdhInterop.PDH_FMT_COUNTERVALUE_ITEM[itemCount];
            for (int i = 0; i < itemCount; i++)
            {
                nint ptr = nint.Add(buffer, i * stride);
                items[i] = Marshal.PtrToStructure<PdhInterop.PDH_FMT_COUNTERVALUE_ITEM>(ptr);
            }

            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static double? ReadDwmRefreshRateHz()
    {
        DWM_TIMING_INFO timing = new()
        {
            cbSize = (uint)sizeof(DWM_TIMING_INFO),
        };
        HRESULT hr = PInvoke.DwmGetCompositionTimingInfo(HWND.Null, &timing);
        if (hr.Failed || timing.rateRefresh.uiDenominator == 0)
        {
            return null;
        }

        return Math.Round((double)timing.rateRefresh.uiNumerator / timing.rateRefresh.uiDenominator, 1);
    }

    private static ulong FileTimeToUInt64(FILETIME ft) =>
        ((ulong)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    private static class PdhInterop
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct PDH_FMT_COUNTERVALUE
        {
            public uint CStatus;
            public int Padding;
            public double doubleValue;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PDH_FMT_COUNTERVALUE_ITEM
        {
            public nint szName;
            public PDH_FMT_COUNTERVALUE FmtValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int PdhOpenQueryW(string? szDataSource, nuint dwUserData, out nint phQuery);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int PdhAddEnglishCounterW(nint hQuery, string szFullCounterPath, nuint dwUserData, out nint phCounter);

        [DllImport("pdh.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int PdhCollectQueryData(nint hQuery);

        [DllImport("pdh.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int PdhGetFormattedCounterArrayW(nint hCounter, uint dwFormat, ref uint lpdwBufferSize, ref uint lpdwItemCount, nint itemBuffer);

        [DllImport("pdh.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int PdhCloseQuery(nint hQuery);
    }
}
