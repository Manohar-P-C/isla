using ISLA.Core.Modules;
using ISLA.Modules.SystemControls;
using ISLA.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class SystemControlsModuleTests
{
    [Fact]
    public async Task ControlsClampValuesUpdateAudioBrightnessRadiosAndReportLiveState()
    {
        FakeSystemControlService fake = new(new SystemControlsViewPayload(
            HasOutputAudio: true,
            OutputDeviceName: "Headphones (USB)",
            VolumePercent: 40,
            IsOutputMuted: false,
            HasMicrophone: true,
            MicrophoneName: "Array Mic",
            IsMicrophoneMuted: false,
            IsMicrophoneInUse: true,
            CanAdjustBrightness: true,
            BrightnessPercent: 60,
            BrightnessStatusText: "Integrated LCD · 60%",
            IsRadiosAllowed: true,
            HasWifiRadio: true,
            IsWifiOn: true,
            HasBluetoothRadio: true,
            IsBluetoothOn: false,
            RadioAccessStatusText: "Radio controls verified.",
            StatusMessage: null));
        StubModuleContext context = new(SystemControlsModule.ModuleId);

        using SystemControlsModule module = new(fake);
        await module.InitializeAsync(context);

        ModulePresentationSnapshot initial = module.GetSnapshot();
        Assert.Equal(ModuleStateKind.Ready, initial.StateKind);
        Assert.Equal("Vol 40% · Mic LIVE", initial.CompactText);

        await module.HandleActionAsync("set-volume:145");
        Assert.Equal(100, fake.State.VolumePercent);

        await module.HandleActionAsync("set-volume:-10");
        Assert.Equal(0, fake.State.VolumePercent);

        await module.HandleActionAsync("set-brightness:130");
        Assert.Equal(100, fake.State.BrightnessPercent);

        await module.HandleActionAsync(SystemControlsModule.ToggleMuteActionId);
        Assert.True(fake.State.IsOutputMuted);
        Assert.Equal("Muted · Mic LIVE", module.GetSnapshot().CompactText);

        await module.HandleActionAsync(SystemControlsModule.ToggleMicMuteActionId);
        Assert.True(fake.State.IsMicrophoneMuted);
        Assert.Equal("Muted · Mic Off", module.GetSnapshot().CompactText);

        await module.HandleActionAsync(SystemControlsModule.ToggleBluetoothActionId);
        Assert.True(fake.State.IsBluetoothOn);

        await module.HandleActionAsync(SystemControlsModule.ToggleWifiActionId);
        Assert.False(fake.State.IsWifiOn);
    }

    [Fact]
    public async Task UnsupportedOrPermissionDeniedControlsAreGatedHonestlyWithoutFalseSuccess()
    {
        FakeSystemControlService fake = new(new SystemControlsViewPayload(
            HasOutputAudio: true,
            OutputDeviceName: "HDMI Display Audio",
            VolumePercent: 50,
            IsOutputMuted: false,
            HasMicrophone: false,
            MicrophoneName: "No microphone detected",
            IsMicrophoneMuted: false,
            IsMicrophoneInUse: false,
            CanAdjustBrightness: false,
            BrightnessPercent: null,
            BrightnessStatusText: "External desktop panel blocked DDC/CI brightness.",
            IsRadiosAllowed: false,
            HasWifiRadio: true,
            IsWifiOn: true,
            HasBluetoothRadio: false,
            IsBluetoothOn: false,
            RadioAccessStatusText: "Radio toggle permission denied by user in Windows Privacy Settings.",
            StatusMessage: null));
        StubModuleContext context = new(SystemControlsModule.ModuleId);

        using SystemControlsModule module = new(fake);
        await module.InitializeAsync(context);

        await module.HandleActionAsync(SystemControlsModule.ToggleMicMuteActionId);
        Assert.Equal(0, fake.SetMicrophoneMutedCalls);
        Assert.Contains("No microphone", Assert.IsType<SystemControlsViewPayload>(module.GetSnapshot().DetailModel).StatusMessage, StringComparison.Ordinal);

        await module.HandleActionAsync("set-brightness:75");
        Assert.Equal(0, fake.SetBrightnessCalls);
        Assert.Equal("External desktop panel blocked DDC/CI brightness.", Assert.IsType<SystemControlsViewPayload>(module.GetSnapshot().DetailModel).StatusMessage);

        await module.HandleActionAsync(SystemControlsModule.ToggleWifiActionId);
        Assert.Equal(0, fake.SetRadioCalls);
        Assert.Contains("denied by user", Assert.IsType<SystemControlsViewPayload>(module.GetSnapshot().DetailModel).StatusMessage, StringComparison.OrdinalIgnoreCase);

        await module.HandleActionAsync(SystemControlsModule.ToggleBluetoothActionId);
        Assert.Equal(0, fake.SetRadioCalls);
        Assert.Contains("not detected", Assert.IsType<SystemControlsViewPayload>(module.GetSnapshot().DetailModel).StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AllMissingEndpointsPublishesUnsupportedSnapshotAndSettingsLaunchersForwardDocumentedUris()
    {
        FakeSystemControlService fake = new(new SystemControlsViewPayload(
            HasOutputAudio: false,
            OutputDeviceName: "None",
            VolumePercent: 0,
            IsOutputMuted: false,
            HasMicrophone: false,
            MicrophoneName: "None",
            IsMicrophoneMuted: false,
            IsMicrophoneInUse: false,
            CanAdjustBrightness: false,
            BrightnessPercent: null,
            BrightnessStatusText: "No brightness endpoint",
            IsRadiosAllowed: false,
            HasWifiRadio: false,
            IsWifiOn: false,
            HasBluetoothRadio: false,
            IsBluetoothOn: false,
            RadioAccessStatusText: "No radios",
            StatusMessage: null));
        StubModuleContext context = new(SystemControlsModule.ModuleId);

        using SystemControlsModule module = new(fake);
        await module.InitializeAsync(context);

        Assert.Equal(ModuleStateKind.Unavailable, module.GetSnapshot().StateKind);

        await module.HandleActionAsync(SystemControlsModule.OpenNightLightActionId);
        await module.HandleActionAsync(SystemControlsModule.OpenFocusActionId);
        await module.HandleActionAsync(SystemControlsModule.OpenSnipActionId);
        await module.HandleActionAsync(SystemControlsModule.OpenSoundActionId);

        Assert.Equal(
            ["ms-settings:nightlight", "ms-settings:quiethours", "ms-screenclip:", "ms-settings:sound"],
            fake.OpenedSettingsUris);

        fake.AllowOpenSettings = false;
        await module.HandleActionAsync(SystemControlsModule.OpenNightLightActionId);
        Assert.Contains("Could not launch Night Light Settings", Assert.IsType<SystemControlsViewPayload>(module.GetSnapshot().DetailModel).StatusMessage, StringComparison.Ordinal);
    }

    private sealed class FakeSystemControlService : ISystemControlService
    {
        public FakeSystemControlService(SystemControlsViewPayload initial) => State = initial;

        public SystemControlsViewPayload State { get; private set; }

        public int SetMicrophoneMutedCalls { get; private set; }

        public int SetBrightnessCalls { get; private set; }

        public int SetRadioCalls { get; private set; }

        public bool AllowOpenSettings { get; set; } = true;

        public List<string> OpenedSettingsUris { get; } = [];

        public Task<SystemControlsViewPayload> ReadStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(State);

        public Task<bool> SetMasterVolumeAsync(int percent, CancellationToken cancellationToken = default)
        {
            State = State with { VolumePercent = Math.Clamp(percent, 0, 100) };
            return Task.FromResult(true);
        }

        public Task<bool> SetOutputMutedAsync(bool muted, CancellationToken cancellationToken = default)
        {
            State = State with { IsOutputMuted = muted };
            return Task.FromResult(true);
        }

        public Task<bool> SetMicrophoneMutedAsync(bool muted, CancellationToken cancellationToken = default)
        {
            SetMicrophoneMutedCalls++;
            State = State with { IsMicrophoneMuted = muted };
            return Task.FromResult(true);
        }

        public Task<bool> SetBrightnessAsync(int percent, CancellationToken cancellationToken = default)
        {
            SetBrightnessCalls++;
            int clamped = Math.Clamp(percent, 0, 100);
            State = State with { BrightnessPercent = clamped, BrightnessStatusText = $"Integrated LCD · {clamped}%" };
            return Task.FromResult(true);
        }

        public Task<bool> SetRadioEnabledAsync(bool isWifi, bool enabled, CancellationToken cancellationToken = default)
        {
            SetRadioCalls++;
            State = isWifi ? State with { IsWifiOn = enabled } : State with { IsBluetoothOn = enabled };
            return Task.FromResult(true);
        }

        public bool TryOpenWindowsSettings(string targetUri, out string? errorMessage)
        {
            if (!AllowOpenSettings)
            {
                errorMessage = "blocked by test";
                return false;
            }

            errorMessage = null;
            OpenedSettingsUris.Add(targetUri);
            return true;
        }
    }

    private sealed class StubModuleContext(string moduleId) : IModuleContext
    {
        private string _settingsJson = "{}";

        public string ModuleId { get; } = moduleId;

        public IIslaEventBus EventBus { get; } = new InMemoryIslaEventBus(NullLogger<InMemoryIslaEventBus>.Instance);

        public IModuleSettingsStore SettingsStore { get; } = new InMemoryModuleSettingsStore();

        public ILogger Logger => NullLogger.Instance;

        public Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModuleSettingsRecord(ModuleId, true, 60, _settingsJson));

        public Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default)
        {
            _settingsJson = settingsJson;
            return Task.CompletedTask;
        }

        public void PublishState(ModulePresentationSnapshot snapshot)
        {
        }
    }
}
