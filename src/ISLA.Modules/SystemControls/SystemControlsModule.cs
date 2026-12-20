using System.Globalization;
using ISLA.Core.Modules;
using ISLA.Windows;
using Microsoft.Extensions.Logging;

namespace ISLA.Modules.SystemControls;

/// <summary>
/// ISLA System Controls module surfacing verified Windows volume, microphone mute, display brightness,
/// radio toggles, and honest Settings URI shortcuts (Night Light, Focus, Snip).
/// </summary>
public sealed partial class SystemControlsModule : IIslaModule, IDisposable
{
    public const string ModuleId = "isla.systemcontrols";

    public const string RefreshActionId = "refresh";
    public const string ToggleMuteActionId = "toggle-mute";
    public const string ToggleMicMuteActionId = "toggle-mic-mute";
    public const string ToggleWifiActionId = "toggle-wifi";
    public const string ToggleBluetoothActionId = "toggle-bluetooth";
    public const string OpenNightLightActionId = "open-nightlight";
    public const string OpenFocusActionId = "open-focus";
    public const string OpenSnipActionId = "open-snip";
    public const string OpenSoundActionId = "open-sound";

    public const string SetVolumePrefix = "set-volume:";
    public const string SetBrightnessPrefix = "set-brightness:";

    private readonly ISystemControlService _service;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IModuleContext? _context;
    private SystemControlsViewPayload _payload = new(
        HasOutputAudio: false,
        OutputDeviceName: "Checking speakers...",
        VolumePercent: 0,
        IsOutputMuted: false,
        HasMicrophone: false,
        MicrophoneName: "Checking microphone...",
        IsMicrophoneMuted: false,
        IsMicrophoneInUse: false,
        CanAdjustBrightness: false,
        BrightnessPercent: null,
        BrightnessStatusText: "Checking display brightness support...",
        IsRadiosAllowed: false,
        HasWifiRadio: false,
        IsWifiOn: false,
        HasBluetoothRadio: false,
        IsBluetoothOn: false,
        RadioAccessStatusText: "Checking radio capabilities...",
        StatusMessage: null);
    private string? _statusOverride;
    private ModulePresentationSnapshot _snapshot;
    private bool _disposed;

    public SystemControlsModule(ISystemControlService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;

        Descriptor = new ModuleDescriptor(
            Id: ModuleId,
            DisplayName: "Controls",
            Description: "Verified system volume, microphone mute, display brightness, radios, and Windows Settings launchers.",
            Glyph: "SystemControls",
            DefaultOrder: 60,
            EnabledByDefault: true);

        _snapshot = BuildSnapshot();
    }

    public ModuleDescriptor Descriptor { get; }

    public async Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _context = context;
            await RefreshStatusLockedAsync(clearOverride: true, cancellationToken).ConfigureAwait(false);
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
            await RefreshStatusLockedAsync(clearOverride: false, cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task DeactivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task HandleActionAsync(string actionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.Equals(actionId, RefreshActionId, StringComparison.OrdinalIgnoreCase))
            {
                await RefreshStatusLockedAsync(clearOverride: true, cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, ToggleMuteActionId, StringComparison.OrdinalIgnoreCase))
            {
                await HandleToggleOutputMuteLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, ToggleMicMuteActionId, StringComparison.OrdinalIgnoreCase))
            {
                await HandleToggleMicMuteLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, ToggleWifiActionId, StringComparison.OrdinalIgnoreCase))
            {
                await HandleToggleRadioLockedAsync(isWifi: true, cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, ToggleBluetoothActionId, StringComparison.OrdinalIgnoreCase))
            {
                await HandleToggleRadioLockedAsync(isWifi: false, cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(SetVolumePrefix, StringComparison.OrdinalIgnoreCase))
            {
                await HandleSetVolumeLockedAsync(actionId[SetVolumePrefix.Length..], cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(SetBrightnessPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await HandleSetBrightnessLockedAsync(actionId[SetBrightnessPrefix.Length..], cancellationToken).ConfigureAwait(false);
            }
            else if (TryMapSettingsAction(actionId, out string? targetUri, out string? displayTitle))
            {
                if (_service.TryOpenWindowsSettings(targetUri!, out string? error))
                {
                    _statusOverride = string.Create(CultureInfo.InvariantCulture, $"Opened {displayTitle} in Windows.");
                }
                else
                {
                    _statusOverride = string.Create(CultureInfo.InvariantCulture, $"Could not launch {displayTitle}: {error ?? "unavailable"}");
                }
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
        _gate.Dispose();
    }

    private async Task RefreshStatusLockedAsync(bool clearOverride, CancellationToken cancellationToken)
    {
        try
        {
            _payload = await _service.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
            if (clearOverride)
            {
                _statusOverride = _payload.StatusMessage;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            if (_context is not null)
            {
                LogSystemControlOperationFailed(_context.Logger, "refresh-status", ex);
            }

            _statusOverride = "Could not query Windows system control state.";
        }
    }

    private async Task HandleToggleOutputMuteLockedAsync(CancellationToken cancellationToken)
    {
        await RefreshStatusLockedAsync(clearOverride: false, cancellationToken).ConfigureAwait(false);
        if (!_payload.HasOutputAudio)
        {
            _statusOverride = "No active speaker/output endpoint detected.";
            return;
        }

        bool ok = await _service.SetOutputMutedAsync(!_payload.IsOutputMuted, cancellationToken).ConfigureAwait(false);
        await RefreshStatusLockedAsync(clearOverride: ok, cancellationToken).ConfigureAwait(false);
        if (!ok)
        {
            _statusOverride = "Windows audio endpoint rejected mute toggle.";
        }
    }

    private async Task HandleToggleMicMuteLockedAsync(CancellationToken cancellationToken)
    {
        await RefreshStatusLockedAsync(clearOverride: false, cancellationToken).ConfigureAwait(false);
        if (!_payload.HasMicrophone)
        {
            _statusOverride = "No microphone capture endpoint detected on this device.";
            return;
        }

        bool ok = await _service.SetMicrophoneMutedAsync(!_payload.IsMicrophoneMuted, cancellationToken).ConfigureAwait(false);
        await RefreshStatusLockedAsync(clearOverride: ok, cancellationToken).ConfigureAwait(false);
        if (!ok)
        {
            _statusOverride = "Microphone endpoint could not be muted (permission or driver limitation).";
        }
    }

    private async Task HandleSetVolumeLockedAsync(string rawPercent, CancellationToken cancellationToken)
    {
        if (!int.TryParse(rawPercent.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int requested))
        {
            _statusOverride = "Invalid volume value.";
            return;
        }

        if (!_payload.HasOutputAudio)
        {
            await RefreshStatusLockedAsync(clearOverride: false, cancellationToken).ConfigureAwait(false);
            if (!_payload.HasOutputAudio)
            {
                _statusOverride = "No active speaker/output endpoint detected.";
                return;
            }
        }

        int clamped = Math.Clamp(requested, 0, 100);
        bool ok = await _service.SetMasterVolumeAsync(clamped, cancellationToken).ConfigureAwait(false);
        await RefreshStatusLockedAsync(clearOverride: ok, cancellationToken).ConfigureAwait(false);
        if (!ok)
        {
            _statusOverride = "Volume change rejected by the default Windows audio device.";
        }
    }

    private async Task HandleSetBrightnessLockedAsync(string rawPercent, CancellationToken cancellationToken)
    {
        if (!int.TryParse(rawPercent.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int requested))
        {
            _statusOverride = "Invalid brightness value.";
            return;
        }

        if (!_payload.CanAdjustBrightness)
        {
            await RefreshStatusLockedAsync(clearOverride: false, cancellationToken).ConfigureAwait(false);
            if (!_payload.CanAdjustBrightness)
            {
                _statusOverride = _payload.BrightnessStatusText;
                return;
            }
        }

        int clamped = Math.Clamp(requested, 0, 100);
        bool ok = await _service.SetBrightnessAsync(clamped, cancellationToken).ConfigureAwait(false);
        await RefreshStatusLockedAsync(clearOverride: ok, cancellationToken).ConfigureAwait(false);
        if (!ok)
        {
            _statusOverride = _payload.BrightnessStatusText;
        }
    }

    private async Task HandleToggleRadioLockedAsync(bool isWifi, CancellationToken cancellationToken)
    {
        await RefreshStatusLockedAsync(clearOverride: false, cancellationToken).ConfigureAwait(false);
        string adapterName = isWifi ? "Wi-Fi" : "Bluetooth";

        bool hasAdapter = isWifi ? _payload.HasWifiRadio : _payload.HasBluetoothRadio;
        if (!hasAdapter)
        {
            _statusOverride = string.Create(CultureInfo.InvariantCulture, $"{adapterName} radio hardware not detected.");
            return;
        }

        if (!_payload.IsRadiosAllowed)
        {
            _statusOverride = _payload.RadioAccessStatusText;
            return;
        }

        bool currentOn = isWifi ? _payload.IsWifiOn : _payload.IsBluetoothOn;
        bool ok = await _service.SetRadioEnabledAsync(isWifi, !currentOn, cancellationToken).ConfigureAwait(false);
        await RefreshStatusLockedAsync(clearOverride: ok, cancellationToken).ConfigureAwait(false);
        if (!ok)
        {
            _statusOverride = _payload.IsRadiosAllowed
                ? string.Create(CultureInfo.InvariantCulture, $"Windows could not change {adapterName} state.")
                : _payload.RadioAccessStatusText;
        }
    }

    private static bool TryMapSettingsAction(string actionId, out string? targetUri, out string? displayTitle)
    {
        if (string.Equals(actionId, OpenNightLightActionId, StringComparison.OrdinalIgnoreCase))
        {
            targetUri = "ms-settings:nightlight";
            displayTitle = "Night Light Settings";
            return true;
        }

        if (string.Equals(actionId, OpenFocusActionId, StringComparison.OrdinalIgnoreCase))
        {
            targetUri = "ms-settings:quiethours";
            displayTitle = "Focus Settings";
            return true;
        }

        if (string.Equals(actionId, OpenSnipActionId, StringComparison.OrdinalIgnoreCase))
        {
            targetUri = "ms-screenclip:";
            displayTitle = "Snipping Tool";
            return true;
        }

        if (string.Equals(actionId, OpenSoundActionId, StringComparison.OrdinalIgnoreCase))
        {
            targetUri = "ms-settings:sound";
            displayTitle = "Sound Settings";
            return true;
        }

        targetUri = null;
        displayTitle = null;
        return false;
    }

    private void PublishSnapshotLocked()
    {
        _snapshot = BuildSnapshot();
        _context?.PublishState(_snapshot);
    }

    private ModulePresentationSnapshot BuildSnapshot()
    {
        SystemControlsViewPayload viewPayload = _statusOverride is null
            ? _payload
            : _payload with { StatusMessage = _statusOverride };

        string compactLabel;
        if (!viewPayload.HasOutputAudio)
        {
            compactLabel = "Controls";
        }
        else if (viewPayload.IsOutputMuted)
        {
            compactLabel = viewPayload.HasMicrophone && viewPayload.IsMicrophoneInUse
                ? (viewPayload.IsMicrophoneMuted ? "Muted · Mic Off" : "Muted · Mic LIVE")
                : "Muted";
        }
        else if (viewPayload.HasMicrophone && viewPayload.IsMicrophoneInUse)
        {
            compactLabel = viewPayload.IsMicrophoneMuted
                ? string.Create(CultureInfo.InvariantCulture, $"Vol {viewPayload.VolumePercent}% · Mic Off")
                : string.Create(CultureInfo.InvariantCulture, $"Vol {viewPayload.VolumePercent}% · Mic LIVE");
        }
        else
        {
            compactLabel = string.Create(CultureInfo.InvariantCulture, $"Vol {viewPayload.VolumePercent}%");
        }

        string headline = viewPayload.HasOutputAudio
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{(viewPayload.IsOutputMuted ? "Muted" : $"{viewPayload.VolumePercent}%")} · {viewPayload.OutputDeviceName}")
            : "System Controls";

        string brightPart = viewPayload.CanAdjustBrightness && viewPayload.BrightnessPercent.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"Bright {viewPayload.BrightnessPercent.Value}%")
            : "Bright N/A";
        string micPart = !viewPayload.HasMicrophone
            ? "No Mic"
            : viewPayload.IsMicrophoneMuted
                ? "Mic Muted"
                : viewPayload.IsMicrophoneInUse ? "Mic LIVE" : "Mic Ready";
        string detail = string.Create(CultureInfo.InvariantCulture, $"{brightPart} · {micPart}");

        if (!viewPayload.HasOutputAudio &&
            !viewPayload.HasMicrophone &&
            !viewPayload.CanAdjustBrightness &&
            !viewPayload.HasWifiRadio &&
            !viewPayload.HasBluetoothRadio)
        {
            return ModulePresentationSnapshot.CreateUnavailable(
                ModuleId,
                Descriptor.DisplayName,
                detail: viewPayload.StatusMessage ?? "Audio, LCD/DDC brightness, and radio adapters reported unavailable.") with
            {
                Headline = "No controllable hardware endpoints detected.",
                DetailModel = viewPayload,
            };
        }

        return ModulePresentationSnapshot.CreateReady(
            ModuleId,
            Descriptor.DisplayName,
            compactLabel,
            headline,
            detail,
            primaryActionId: viewPayload.HasOutputAudio ? ToggleMuteActionId : RefreshActionId,
            primaryActionLabel: viewPayload.HasOutputAudio ? (viewPayload.IsOutputMuted ? "Unmute" : "Mute") : "Refresh",
            secondaryActionId: viewPayload.HasMicrophone ? ToggleMicMuteActionId : OpenSoundActionId,
            secondaryActionLabel: viewPayload.HasMicrophone ? (viewPayload.IsMicrophoneMuted ? "Unmute Mic" : "Mute Mic") : "Sound Settings") with
        {
            DetailModel = viewPayload,
        };
    }

    [LoggerMessage(EventId = 5701, Level = LogLevel.Warning, Message = "System controls operation '{Operation}' failed cleanly.")]
    private static partial void LogSystemControlOperationFailed(ILogger logger, string operation, Exception exception);
}
