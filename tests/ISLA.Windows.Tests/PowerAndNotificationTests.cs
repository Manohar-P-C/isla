using ISLA.Core.Modules;
using Xunit;

namespace ISLA.Windows.Tests;

public sealed class PowerAndNotificationTests
{
    [Fact]
    public void BuildSummaryHandlesDesktopWithoutBatteryExplicitly()
    {
        DevicePowerSummary summary = Win32PowerBatteryService.BuildSummary(
            acLineStatus: 1,
            batteryFlag: 128,
            batteryLifePercent: 255,
            systemStatusFlag: 0,
            batteryLifeTimeSeconds: uint.MaxValue,
            peripherals: []);

        Assert.False(summary.HasBattery);
        Assert.True(summary.IsOnAcPower);
        Assert.Null(summary.ChargePercent);
        Assert.Contains("No system battery", summary.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSummaryFormatsLaptopDischargingChargingAndSaverStates()
    {
        DevicePowerSummary discharging = Win32PowerBatteryService.BuildSummary(
            acLineStatus: 0,
            batteryFlag: 2,
            batteryLifePercent: 42,
            systemStatusFlag: 1,
            batteryLifeTimeSeconds: 5100, // 1h 25m
            peripherals: [new PeripheralPowerSummary("WH-1000XM5", "Bluetooth / AEP", 85, "85%")]);

        Assert.True(discharging.HasBattery);
        Assert.False(discharging.IsOnAcPower);
        Assert.Equal(42, discharging.ChargePercent);
        Assert.True(discharging.IsBatterySaverOn);
        Assert.Equal("1h 25m left", discharging.TimeRemainingText);
        Assert.Contains("On battery", discharging.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Saver On", discharging.StatusText, StringComparison.OrdinalIgnoreCase);
        PeripheralPowerSummary phone = Assert.Single(discharging.Peripherals);
        Assert.Equal(85, phone.BatteryPercent);

        DevicePowerSummary charging = Win32PowerBatteryService.BuildSummary(
            acLineStatus: 1,
            batteryFlag: 9,
            batteryLifePercent: 78,
            systemStatusFlag: 0,
            batteryLifeTimeSeconds: uint.MaxValue,
            peripherals: []);

        Assert.True(charging.IsOnAcPower);
        Assert.Null(charging.TimeRemainingText);
        Assert.Contains("Charging", charging.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NotificationListenerBridgeProbesCleanlyWithoutThrowing()
    {
        using WindowsNotificationListenerBridge bridge = new();
        WindowsNotificationListenerState state = await bridge.InitializeAsync();
        Assert.False(string.IsNullOrWhiteSpace(state.StatusMessage));

        IReadOnlyList<WindowsNotificationData> notes = await bridge.ReadCurrentNotificationsAsync();
        Assert.NotNull(notes);
    }
}
