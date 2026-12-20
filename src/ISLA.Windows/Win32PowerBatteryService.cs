using System.Globalization;
using ISLA.Core.Modules;
using Windows.Win32;
using Windows.Win32.System.Power;

namespace ISLA.Windows;

/// <summary>
/// Reads supported Windows battery, AC power, Battery Saver, and paired peripheral battery indicators.
/// </summary>
public interface ISystemPowerBatteryService
{
    Task<DevicePowerSummary> ReadPowerStatusAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Win32 <c>GetSystemPowerStatus</c> and Windows PnP/AEP battery reader with explicit unsupported-device messaging.
/// </summary>
public sealed class Win32PowerBatteryService : ISystemPowerBatteryService
{
    // Documented Windows PnP property for paired Bluetooth/HID battery percentage (DEVPKEY_Bluetooth_Battery).
    private const string DeviceBatteryPercentPropertyKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string DeviceConnectedPropertyKey = "System.Devices.Aep.IsConnected";

    public async Task<DevicePowerSummary> ReadPowerStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new DevicePowerSummary(
                HasBattery: false,
                IsOnAcPower: true,
                ChargePercent: null,
                StatusText: "Power indicators available on Windows hosts only.",
                TimeRemainingText: null,
                IsBatterySaverOn: false,
                Peripherals: []);
        }

        byte acLine = 255;
        byte batteryFlag = 128;
        byte lifePercent = 255;
        byte saverFlag = 0;
        uint lifeTimeSeconds = uint.MaxValue;

        if (PInvoke.GetSystemPowerStatus(out SYSTEM_POWER_STATUS status))
        {
            acLine = status.ACLineStatus;
            batteryFlag = status.BatteryFlag;
            lifePercent = status.BatteryLifePercent;
            saverFlag = status.SystemStatusFlag;
            lifeTimeSeconds = status.BatteryLifeTime;
        }

        IReadOnlyList<PeripheralPowerSummary> peripherals = await ReadConnectedPeripheralsAsync(cancellationToken).ConfigureAwait(false);
        return BuildSummary(acLine, batteryFlag, lifePercent, saverFlag, lifeTimeSeconds, peripherals);
    }

    internal static DevicePowerSummary BuildSummary(
        byte acLineStatus,
        byte batteryFlag,
        byte batteryLifePercent,
        byte systemStatusFlag,
        uint batteryLifeTimeSeconds,
        IReadOnlyList<PeripheralPowerSummary> peripherals)
    {
        bool noSystemBattery = (batteryFlag & 128) != 0;
        bool unknownBattery = batteryFlag == 255;
        bool hasBattery = !noSystemBattery && !unknownBattery;

        bool isOnAc = acLineStatus == 1;
        bool isCharging = hasBattery && (batteryFlag & 8) != 0;
        bool isSaverOn = (systemStatusFlag & 1) != 0;

        int? chargePercent = hasBattery && batteryLifePercent <= 100 ? batteryLifePercent : null;

        string? timeRemaining = null;
        if (hasBattery && !isOnAc && batteryLifeTimeSeconds != uint.MaxValue && batteryLifeTimeSeconds > 0)
        {
            TimeSpan span = TimeSpan.FromSeconds(batteryLifeTimeSeconds);
            timeRemaining = span.TotalHours >= 1.0
                ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}h {span.Minutes:D2}m left")
                : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)Math.Round(span.TotalMinutes))}m left");
        }

        string statusText;
        if (noSystemBattery)
        {
            statusText = isOnAc ? "AC Power · Desktop (No system battery)" : "No system battery reported";
        }
        else if (unknownBattery)
        {
            statusText = "System battery status unavailable";
        }
        else if (isCharging)
        {
            statusText = chargePercent.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"Charging · {chargePercent.Value}%")
                : "Charging on AC";
        }
        else if (isOnAc)
        {
            statusText = chargePercent.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"Plugged in · {chargePercent.Value}%")
                : "Plugged in";
        }
        else
        {
            statusText = chargePercent.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"On battery · {chargePercent.Value}%")
                : "On battery";
        }

        if (isSaverOn && hasBattery)
        {
            statusText += " · Saver On";
        }

        return new DevicePowerSummary(
            HasBattery: hasBattery,
            IsOnAcPower: isOnAc,
            ChargePercent: chargePercent,
            StatusText: statusText,
            TimeRemainingText: timeRemaining,
            IsBatterySaverOn: isSaverOn,
            Peripherals: peripherals);
    }

    private static async Task<IReadOnlyList<PeripheralPowerSummary>> ReadConnectedPeripheralsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1200));

            string[] requestedProperties = [DeviceBatteryPercentPropertyKey, DeviceConnectedPropertyKey];
            string aqs = "System.Devices.Aep.IsConnected:=System.StructuredQueryType.Boolean#True";

            global::Windows.Devices.Enumeration.DeviceInformationCollection devices =
                await global::Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(
                    aqs,
                    requestedProperties,
                    global::Windows.Devices.Enumeration.DeviceInformationKind.AssociationEndpoint)
                    .AsTask(timeoutCts.Token)
                    .ConfigureAwait(false);

            List<PeripheralPowerSummary> results = [];
            foreach (global::Windows.Devices.Enumeration.DeviceInformation dev in devices)
            {
                if (dev.Properties is null ||
                    !dev.Properties.TryGetValue(DeviceBatteryPercentPropertyKey, out object? rawBattery) ||
                    rawBattery is null)
                {
                    continue;
                }

                int percent;
                try
                {
                    percent = Math.Clamp(Convert.ToInt32(rawBattery, CultureInfo.InvariantCulture), 0, 100);
                }
                catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
                {
                    continue;
                }

                string name = string.IsNullOrWhiteSpace(dev.Name) ? "Connected Device" : dev.Name.Trim();
                results.Add(new PeripheralPowerSummary(
                    Name: name,
                    Kind: "Bluetooth / AEP",
                    BatteryPercent: percent,
                    StatusText: string.Create(CultureInfo.InvariantCulture, $"{percent}%")));
            }

            return results;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Peripheral battery queries vary across drivers/radios; never fault system power widget.
            return [];
        }
    }
}
