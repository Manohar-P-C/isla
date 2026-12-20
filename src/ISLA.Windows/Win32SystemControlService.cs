using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using ISLA.Core.Modules;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.Media.Audio.Endpoints;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Shell.PropertiesSystem;

namespace ISLA.Windows;

/// <summary>
/// Provides verified Windows volume, microphone mute, display brightness, radio toggles, and Windows Settings launchers.
/// </summary>
public interface ISystemControlService
{
    Task<SystemControlsViewPayload> ReadStatusAsync(CancellationToken cancellationToken = default);

    Task<bool> SetMasterVolumeAsync(int percent, CancellationToken cancellationToken = default);

    Task<bool> SetOutputMutedAsync(bool muted, CancellationToken cancellationToken = default);

    Task<bool> SetMicrophoneMutedAsync(bool muted, CancellationToken cancellationToken = default);

    Task<bool> SetBrightnessAsync(int percent, CancellationToken cancellationToken = default);

    Task<bool> SetRadioEnabledAsync(bool isWifi, bool enabled, CancellationToken cancellationToken = default);

    bool TryOpenWindowsSettings(string targetUri, out string? errorMessage);
}

/// <summary>
/// Documented Windows WASAPI, Win32 LCD/DXVA2 brightness, and WinRT Radio controller.
/// Reports unsupported controls honestly without misrepresenting permissions or hardware capabilities.
/// </summary>
public sealed class Win32SystemControlService : ISystemControlService
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint IoctlVideoQueryDisplayBrightness = 0x00230498;
    private const uint IoctlVideoSetDisplayBrightness = 0x0023049C;

    private static readonly Guid EmptyEventContext = Guid.Empty;

    public async Task<SystemControlsViewPayload> ReadStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new SystemControlsViewPayload(
                false, "No output device", 0, false,
                false, "No microphone", false, false,
                false, null, "Brightness unavailable on non-Windows host.",
                false, false, false, false, false, "Radios unavailable.", null);
        }

        (bool hasOut, string outName, int volPct, bool outMuted, _) = ReadAudioEndpoint(isCapture: false);
        (bool hasMic, string micName, _, bool micMuted, bool micInUse) = ReadAudioEndpoint(isCapture: true);
        (bool canBright, int? brightPct, string brightStatus) = ReadDisplayBrightness();
        (bool radioAllowed, bool hasWifi, bool wifiOn, bool hasBt, bool btOn, string radioStatus) =
            await ReadRadiosAsync(cancellationToken).ConfigureAwait(false);

        return new SystemControlsViewPayload(
            HasOutputAudio: hasOut,
            OutputDeviceName: outName,
            VolumePercent: volPct,
            IsOutputMuted: outMuted,
            HasMicrophone: hasMic,
            MicrophoneName: micName,
            IsMicrophoneMuted: micMuted,
            IsMicrophoneInUse: micInUse,
            CanAdjustBrightness: canBright,
            BrightnessPercent: brightPct,
            BrightnessStatusText: brightStatus,
            IsRadiosAllowed: radioAllowed,
            HasWifiRadio: hasWifi,
            IsWifiOn: wifiOn,
            HasBluetoothRadio: hasBt,
            IsBluetoothOn: btOn,
            RadioAccessStatusText: radioStatus,
            StatusMessage: null);
    }

    public Task<bool> SetMasterVolumeAsync(int percent, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(false);
        }

        float scalar = NormalizePercent(percent) / 100f;
        return Task.FromResult(WithAudioEndpointVolume(isCapture: false, vol =>
        {
            Guid ctx = EmptyEventContext;
            vol.SetMasterVolumeLevelScalar(scalar, in ctx);
            return true;
        }));
    }

    public Task<bool> SetOutputMutedAsync(bool muted, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(false);
        }

        return Task.FromResult(WithAudioEndpointVolume(isCapture: false, vol =>
        {
            Guid ctx = EmptyEventContext;
            vol.SetMute(muted, in ctx);
            return true;
        }));
    }

    public Task<bool> SetMicrophoneMutedAsync(bool muted, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(false);
        }

        return Task.FromResult(WithAudioEndpointVolume(isCapture: true, vol =>
        {
            Guid ctx = EmptyEventContext;
            vol.SetMute(muted, in ctx);
            return true;
        }));
    }

    public Task<bool> SetBrightnessAsync(int percent, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(false);
        }

        int clamped = NormalizePercent(percent);
        return Task.FromResult(WriteDisplayBrightness(clamped));
    }

    public async Task<bool> SetRadioEnabledAsync(bool isWifi, bool enabled, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            global::Windows.Devices.Radios.RadioAccessStatus access =
                await global::Windows.Devices.Radios.Radio.RequestAccessAsync().AsTask(cancellationToken).ConfigureAwait(false);
            if (access != global::Windows.Devices.Radios.RadioAccessStatus.Allowed)
            {
                return false;
            }

            IReadOnlyList<global::Windows.Devices.Radios.Radio> radios =
                await global::Windows.Devices.Radios.Radio.GetRadiosAsync().AsTask(cancellationToken).ConfigureAwait(false);

            global::Windows.Devices.Radios.RadioKind targetKind = isWifi
                ? global::Windows.Devices.Radios.RadioKind.WiFi
                : global::Windows.Devices.Radios.RadioKind.Bluetooth;

            global::Windows.Devices.Radios.Radio? radio = radios.FirstOrDefault(r => r.Kind == targetKind);
            if (radio is null)
            {
                return false;
            }

            global::Windows.Devices.Radios.RadioState nextState = enabled
                ? global::Windows.Devices.Radios.RadioState.On
                : global::Windows.Devices.Radios.RadioState.Off;
            global::Windows.Devices.Radios.RadioAccessStatus result =
                await radio.SetStateAsync(nextState).AsTask(cancellationToken).ConfigureAwait(false);
            return result == global::Windows.Devices.Radios.RadioAccessStatus.Allowed;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    public bool TryOpenWindowsSettings(string targetUri, out string? errorMessage)
    {
        errorMessage = null;
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(targetUri))
        {
            errorMessage = "Settings URI launcher unavailable.";
            return false;
        }

        if (!targetUri.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) &&
            !targetUri.StartsWith("ms-screenclip:", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Rejected non-Windows settings URI.";
            return false;
        }

        try
        {
            ProcessStartInfo startInfo = new(targetUri)
            {
                UseShellExecute = true,
            };
            Process.Start(startInfo)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    internal static int NormalizePercent(int percent) => Math.Clamp(percent, 0, 100);

    private static (bool HasDevice, string DeviceName, int VolumePercent, bool IsMuted, bool HasActiveSession) ReadAudioEndpoint(bool isCapture)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? endpointVolObj = null;
        object? sessionMgrObj = null;
        IPropertyStore? props = null;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            EDataFlow flow = isCapture ? EDataFlow.eCapture : EDataFlow.eRender;
            ERole role = isCapture ? ERole.eCommunications : ERole.eConsole;
            enumerator.GetDefaultAudioEndpoint(flow, role, out device);
            if (device is null)
            {
                return (false, isCapture ? "No microphone detected" : "No speaker detected", 0, false, false);
            }

            string friendlyName = isCapture ? "Default Microphone" : "Default Speakers";
            try
            {
                device.OpenPropertyStore(STGM.STGM_READ, out props);
                if (props is not null)
                {
                    props.GetValue(PInvoke.PKEY_Device_FriendlyName, out global::Windows.Win32.System.Com.StructuredStorage.PROPVARIANT pv);
                    try
                    {
                        string? extracted = TryReadPropVariantString(in pv);
                        if (!string.IsNullOrWhiteSpace(extracted))
                        {
                            friendlyName = extracted.Trim();
                        }
                    }
                    finally
                    {
                        _ = PInvoke.PropVariantClear(ref pv);
                    }
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
            }

            device.Activate(typeof(IAudioEndpointVolume).GUID, CLSCTX.CLSCTX_ALL, null, out endpointVolObj);
            if (endpointVolObj is not IAudioEndpointVolume endpointVolume)
            {
                return (false, friendlyName, 0, false, false);
            }

            endpointVolume.GetMasterVolumeLevelScalar(out float level);
            BOOL muteBool = false;
            endpointVolume.GetMute(out muteBool);
            int percent = NormalizePercent((int)Math.Round(level * 100f));

            bool activeSession = false;
            if (isCapture)
            {
                activeSession = HasActiveAudioSession(device, ref sessionMgrObj);
            }

            return (true, friendlyName, percent, muteBool, activeSession);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidCastException)
        {
            return (false, isCapture ? "No microphone detected" : "No speaker detected", 0, false, false);
        }
        finally
        {
            ReleaseCom(sessionMgrObj);
            ReleaseCom(endpointVolObj);
            ReleaseCom(props);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    private static bool HasActiveAudioSession(IMMDevice device, ref object? sessionMgrObj)
    {
        IAudioSessionEnumerator? enumerator = null;
        try
        {
            device.Activate(typeof(IAudioSessionManager2).GUID, CLSCTX.CLSCTX_ALL, null, out sessionMgrObj);
            if (sessionMgrObj is not IAudioSessionManager2 manager)
            {
                return false;
            }

            enumerator = manager.GetSessionEnumerator();
            if (enumerator is null)
            {
                return false;
            }

            enumerator.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? control = null;
                try
                {
                    enumerator.GetSession(i, out control);
                    if (control is not null)
                    {
                        control.GetState(out AudioSessionState state);
                        if (state == AudioSessionState.AudioSessionStateActive)
                        {
                            return true;
                        }
                    }
                }
                finally
                {
                    ReleaseCom(control);
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            ReleaseCom(enumerator);
        }
    }

    private static bool WithAudioEndpointVolume(bool isCapture, Func<IAudioEndpointVolume, bool> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? endpointVolObj = null;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            EDataFlow flow = isCapture ? EDataFlow.eCapture : EDataFlow.eRender;
            ERole role = isCapture ? ERole.eCommunications : ERole.eConsole;
            enumerator.GetDefaultAudioEndpoint(flow, role, out device);
            if (device is null)
            {
                return false;
            }

            device.Activate(typeof(IAudioEndpointVolume).GUID, CLSCTX.CLSCTX_ALL, null, out endpointVolObj);
            return endpointVolObj is IAudioEndpointVolume vol && action(vol);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidCastException)
        {
            return false;
        }
        finally
        {
            ReleaseCom(endpointVolObj);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    private static (bool Supported, int? Percent, string StatusText) ReadDisplayBrightness()
    {
        nint lcdHandle = NativeBrightnessInterop.CreateFileW(@"\\.\LCD", GenericRead, FileShareReadWrite, 0, OpenExisting, 0, 0);
        if (lcdHandle != 0 && lcdHandle != -1)
        {
            try
            {
                NativeBrightnessInterop.DISPLAY_BRIGHTNESS info = default;
                if (NativeBrightnessInterop.QueryBrightness(lcdHandle, IoctlVideoQueryDisplayBrightness, 0, 0, out info, (uint)Marshal.SizeOf<NativeBrightnessInterop.DISPLAY_BRIGHTNESS>(), out _, 0))
                {
                    bool onAc = PInvoke.GetSystemPowerStatus(out global::Windows.Win32.System.Power.SYSTEM_POWER_STATUS pwr) && pwr.ACLineStatus == 1;
                    int value = NormalizePercent(onAc ? info.ucACBrightness : info.ucDCBrightness);
                    return (true, value, string.Create(CultureInfo.InvariantCulture, $"Integrated LCD · {value}%"));
                }
            }
            finally
            {
                NativeBrightnessInterop.CloseHandle(lcdHandle);
            }
        }

        // External desktop monitor DDC/CI fallback
        if (TryWithPrimaryPhysicalMonitor((physHandle, _) =>
        {
            if (NativeBrightnessInterop.GetMonitorBrightness(physHandle, out uint min, out uint cur, out uint max) && max > min)
            {
                int pct = NormalizePercent((int)Math.Round(((cur - min) * 100.0) / (max - min)));
                return (true, pct);
            }

            return (false, 0);
        }, out int externalPct))
        {
            return (true, externalPct, string.Create(CultureInfo.InvariantCulture, $"External DDC/CI · {externalPct}%"));
        }

        return (false, null, "Display does not expose Win32 LCD or DDC/CI brightness control.");
    }

    private static bool WriteDisplayBrightness(int percent)
    {
        byte clamped = (byte)NormalizePercent(percent);
        nint lcdHandle = NativeBrightnessInterop.CreateFileW(@"\\.\LCD", GenericRead | GenericWrite, FileShareReadWrite, 0, OpenExisting, 0, 0);
        if (lcdHandle != 0 && lcdHandle != -1)
        {
            try
            {
                NativeBrightnessInterop.DISPLAY_BRIGHTNESS payload = new()
                {
                    ucDisplayPolicy = 3, // Apply consistently across AC & DC policy cleanly.
                    ucACBrightness = clamped,
                    ucDCBrightness = clamped,
                };
                if (NativeBrightnessInterop.SetBrightness(lcdHandle, IoctlVideoSetDisplayBrightness, ref payload, (uint)Marshal.SizeOf<NativeBrightnessInterop.DISPLAY_BRIGHTNESS>(), 0, 0, out _, 0))
                {
                    return true;
                }
            }
            finally
            {
                NativeBrightnessInterop.CloseHandle(lcdHandle);
            }
        }

        return TryWithPrimaryPhysicalMonitor((physHandle, unusedDesc) =>
        {
            if (!NativeBrightnessInterop.GetMonitorBrightness(physHandle, out uint min, out uint unusedCurrent, out uint max) || max <= min)
            {
                return (false, 0);
            }

            uint rawValue = (uint)Math.Round(min + ((max - min) * (percent / 100.0)));
            return (NativeBrightnessInterop.SetMonitorBrightness(physHandle, rawValue), percent);
        }, out _);
    }

    private static bool TryWithPrimaryPhysicalMonitor(Func<nint, string, (bool Success, int Value)> operation, out int resultValue)
    {
        resultValue = 0;
        nint hMonitor = NativeBrightnessInterop.MonitorFromPoint(default, 1);
        if (hMonitor == 0)
        {
            return false;
        }

        if (!NativeBrightnessInterop.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
        {
            return false;
        }

        NativeBrightnessInterop.PHYSICAL_MONITOR[] monitors = new NativeBrightnessInterop.PHYSICAL_MONITOR[count];
        if (!NativeBrightnessInterop.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
        {
            return false;
        }

        try
        {
            (bool ok, int val) = operation(monitors[0].hPhysicalMonitor, monitors[0].szPhysicalMonitorDescription);
            resultValue = val;
            return ok;
        }
        finally
        {
            _ = NativeBrightnessInterop.DestroyPhysicalMonitors(count, monitors);
        }
    }

    private static async Task<(bool Allowed, bool HasWifi, bool WifiOn, bool HasBt, bool BtOn, string StatusText)> ReadRadiosAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<global::Windows.Devices.Radios.Radio> radios =
                await global::Windows.Devices.Radios.Radio.GetRadiosAsync().AsTask(cancellationToken).ConfigureAwait(false);
            global::Windows.Devices.Radios.RadioAccessStatus access =
                await global::Windows.Devices.Radios.Radio.RequestAccessAsync().AsTask(cancellationToken).ConfigureAwait(false);

            global::Windows.Devices.Radios.Radio? wifi = radios.FirstOrDefault(r => r.Kind == global::Windows.Devices.Radios.RadioKind.WiFi);
            global::Windows.Devices.Radios.Radio? bt = radios.FirstOrDefault(r => r.Kind == global::Windows.Devices.Radios.RadioKind.Bluetooth);

            bool allowed = access == global::Windows.Devices.Radios.RadioAccessStatus.Allowed;
            string msg = allowed
                ? "Radio controls verified."
                : access switch
                {
                    global::Windows.Devices.Radios.RadioAccessStatus.DeniedByUser => "Radio toggle permission denied by user in Windows Privacy Settings.",
                    global::Windows.Devices.Radios.RadioAccessStatus.DeniedBySystem => "Radio control restricted by Windows policy or driver.",
                    _ => "Radio control requires Windows permission.",
                };

            return (
                allowed,
                wifi is not null,
                wifi?.State == global::Windows.Devices.Radios.RadioState.On,
                bt is not null,
                bt?.State == global::Windows.Devices.Radios.RadioState.On,
                msg);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException or NotSupportedException)
        {
            return (false, false, false, false, false, "Radio enumeration unavailable in this Windows environment.");
        }
    }

    private static unsafe string? TryReadPropVariantString(in global::Windows.Win32.System.Com.StructuredStorage.PROPVARIANT pv)
    {
        if (pv.Anonymous.Anonymous.vt == global::Windows.Win32.System.Variant.VARENUM.VT_LPWSTR &&
            pv.Anonymous.Anonymous.Anonymous.pwszVal.Value is not null)
        {
            return new string(pv.Anonymous.Anonymous.Anonymous.pwszVal.Value);
        }

        return null;
    }

    private static void ReleaseCom(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            Marshal.ReleaseComObject(comObj);
        }
    }

    private static class NativeBrightnessInterop
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct DISPLAY_BRIGHTNESS
        {
            public byte ucDisplayPolicy;
            public byte ucACBrightness;
            public byte ucDCBrightness;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PHYSICAL_MONITOR
        {
            public nint hPhysicalMonitor;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szPhysicalMonitorDescription;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern nint CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(nint hObject);

        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryBrightness(nint hDevice, uint dwIoControlCode, nint lpInBuffer, uint nInBufferSize, out DISPLAY_BRIGHTNESS lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, nint lpOverlapped);

        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetBrightness(nint hDevice, uint dwIoControlCode, ref DISPLAY_BRIGHTNESS lpInBuffer, uint nInBufferSize, nint lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, nint lpOverlapped);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("dxva2.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hMonitor, out uint pdwNumberOfPhysicalMonitors);

        [DllImport("dxva2.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetPhysicalMonitorsFromHMONITOR(nint hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetMonitorBrightness(nint hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetMonitorBrightness(nint hMonitor, uint dwNewBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, PHYSICAL_MONITOR[] pPhysicalMonitorArray);
    }
}
