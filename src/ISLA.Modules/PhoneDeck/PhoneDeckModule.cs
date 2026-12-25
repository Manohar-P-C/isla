using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ISLA.Core;
using ISLA.Core.Modules;
using ISLA.Modules.Media;
using ISLA.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ISLA.Modules.PhoneDeck;

/// <summary>
/// ISLA Phone Companion / PC Deck module coordinating authenticated QR/code pairing,
/// E2EE WebSocket sessions, remote media/input authorization, device revocation,
/// and user-confirmed chunked file transfers.
/// </summary>
public sealed partial class PhoneDeckModule : IIslaModule, ICompanionServerHandler, IDisposable
{
    public const string ModuleId = "isla.phonedeck";

    public const string RefreshActionId = "refresh";
    public const string ToggleServerActionId = "toggle-server";
    public const string StartPairingActionId = "start-pairing";
    public const string CancelPairingActionId = "cancel-pairing";
    public const string ToggleTlsLinksActionId = "toggle-tls-links";

    public const string SelectLanIpPrefix = "select-ip:";
    public const string RevokeDevicePrefix = "revoke:";
    public const string ToggleMediaPermPrefix = "toggle-media:";
    public const string ToggleInputPermPrefix = "toggle-input:";
    public const string ToggleFilesPermPrefix = "toggle-files:";
    public const string AcceptTransferPrefix = "accept-transfer:";
    public const string RejectTransferPrefix = "reject-transfer:";

    public const long MaxIncomingFileBytes = 100L * 1024L * 1024L; // 100 MB cap
    private static readonly TimeSpan PairingCodeTtl = TimeSpan.FromSeconds(120);
    private const int MaxPairingFailures = 5;

    private readonly IPhoneCompanionStore _store;
    private readonly ISecretProtector _protector;
    private readonly INetworkDiscoveryService _networkDiscovery;
    private readonly IRemoteInputService _remoteInput;
    private readonly IWindowsMediaBackend _mediaBackend;
    private readonly ISystemControlService _systemControl;
    private readonly AppPaths _paths;
    private readonly TimeProvider _timeProvider;
    private readonly string _incomingStagingDir;
    private readonly string _downloadsDir;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly Dictionary<string, PairedDeviceStoredRecord> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CompanionFileTransferSummary> _transfers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StagedIncomingTransfer> _inFlightTransfers = new(StringComparer.Ordinal);

    private IModuleContext? _context;
    private CompanionServer? _server;
    private PhoneDeckSettingsModel _settings = new PhoneDeckSettingsModel().Normalize();
    private ActivePairingRuntime? _pairing;
    private string? _lastServerError;
    private string? _statusMessage;
    private ModulePresentationSnapshot _snapshot;
    private bool _mediaSubscribed;
    private bool _networkSubscribed;
    private bool _disposed;

    [ActivatorUtilitiesConstructor]
    public PhoneDeckModule(
        IPhoneCompanionStore store,
        ISecretProtector protector,
        INetworkDiscoveryService networkDiscovery,
        IRemoteInputService remoteInput,
        IWindowsMediaBackend mediaBackend,
        ISystemControlService systemControl,
        AppPaths? appPaths = null,
        TimeProvider? timeProvider = null)
        : this(
            store,
            protector,
            networkDiscovery,
            remoteInput,
            mediaBackend,
            systemControl,
            appPaths ?? new AppPaths(),
            timeProvider ?? TimeProvider.System,
            downloadsDirectoryOverride: null)
    {
    }

    internal PhoneDeckModule(
        IPhoneCompanionStore store,
        ISecretProtector protector,
        INetworkDiscoveryService networkDiscovery,
        IRemoteInputService remoteInput,
        IWindowsMediaBackend mediaBackend,
        ISystemControlService systemControl,
        AppPaths appPaths,
        TimeProvider timeProvider,
        string? downloadsDirectoryOverride)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(networkDiscovery);
        ArgumentNullException.ThrowIfNull(remoteInput);
        ArgumentNullException.ThrowIfNull(mediaBackend);
        ArgumentNullException.ThrowIfNull(systemControl);
        ArgumentNullException.ThrowIfNull(appPaths);

        _store = store;
        _protector = protector;
        _networkDiscovery = networkDiscovery;
        _remoteInput = remoteInput;
        _mediaBackend = mediaBackend;
        _systemControl = systemControl;
        _paths = appPaths;
        _timeProvider = timeProvider;

        _incomingStagingDir = Path.Combine(_paths.DataDirectory, "incoming");
        _downloadsDir = !string.IsNullOrWhiteSpace(downloadsDirectoryOverride)
            ? downloadsDirectoryOverride
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        Descriptor = new ModuleDescriptor(
            Id: ModuleId,
            DisplayName: "Deck",
            Description: "Encrypted phone companion for remote media, authorized touchpad/keyboard, and confirmed file drops.",
            Glyph: "PhoneDeck",
            DefaultOrder: 80,
            EnabledByDefault: false);

        _snapshot = BuildSnapshot();
    }

    public ModuleDescriptor Descriptor { get; }

    internal int ActiveListenPort => _server?.ListenPort ?? 0;

    internal bool IsServerRunning => _server?.IsRunning ?? false;

    public async Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _context = context;
            _paths.EnsureDirectoriesExist();
            Directory.CreateDirectory(_incomingStagingDir);

            ModuleSettingsRecord rec = await context.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
            _settings = PhoneDeckSettingsModel.Parse(rec.SettingsJson);

            _devices.Clear();
            foreach (PairedDeviceStoredRecord d in await _store.LoadDevicesAsync(cancellationToken).ConfigureAwait(false))
            {
                _devices[d.DeviceId] = d;
            }

            _transfers.Clear();
            foreach (CompanionTransferStoredRecord t in await _store.LoadTransfersAsync(20, cancellationToken).ConfigureAwait(false))
            {
                // Any interrupted Receiving transfer from prior crash becomes Failed cleanly.
                CompanionTransferState effectiveState = t.State == CompanionTransferState.Receiving
                    ? CompanionTransferState.Failed
                    : t.State;
                _transfers[t.TransferId] = new CompanionFileTransferSummary(
                    t.TransferId, t.DeviceId, t.DeviceName, t.FileName, t.ByteSize, t.BytesReceived,
                    t.Sha256Hex, effectiveState, t.SavedPath, t.StatusMessage, t.CreatedUtc);
            }

            if (!_mediaSubscribed)
            {
                _mediaBackend.SessionChanged += OnMediaBackendChanged;
                _mediaSubscribed = true;
            }

            if (!_networkSubscribed)
            {
                _networkDiscovery.NetworkChanged += OnNetworkChanged;
                _networkSubscribed = true;
            }

            _server ??= new CompanionServer(
                this,
                _protector,
                _networkDiscovery,
                Path.Combine(_paths.DataDirectory, "companion-tls.pfx.dpapi"),
                context.Logger);

            if (_settings.IsServerEnabled)
            {
                await StartServerLockedAsync(cancellationToken).ConfigureAwait(false);
            }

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
            ExpirePairingIfStaleLocked();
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
                ExpirePairingIfStaleLocked();
                _server?.RefreshCertificateIfNetworkChanged();
            }
            else if (string.Equals(actionId, ToggleServerActionId, StringComparison.OrdinalIgnoreCase))
            {
                bool nextEnabled = !_settings.IsServerEnabled;
                _settings = (_settings with { IsServerEnabled = nextEnabled }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);

                if (nextEnabled)
                {
                    await StartServerLockedAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    ClearPairingLocked();
                    await CleanupAllInFlightTransfersLockedAsync(CompanionTransferState.Canceled, "Server turned off.").ConfigureAwait(false);
                    if (_server is not null)
                    {
                        await _server.StopAsync().ConfigureAwait(false);
                    }

                    _statusMessage = "Phone companion server stopped.";
                }
            }
            else if (string.Equals(actionId, StartPairingActionId, StringComparison.OrdinalIgnoreCase))
            {
                if (!_settings.IsServerEnabled)
                {
                    _settings = (_settings with { IsServerEnabled = true }).Normalize();
                    await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                    await StartServerLockedAsync(cancellationToken).ConfigureAwait(false);
                }

                StartNewPairingSessionLocked();
            }
            else if (string.Equals(actionId, CancelPairingActionId, StringComparison.OrdinalIgnoreCase))
            {
                ClearPairingLocked();
                _statusMessage = "Pairing window closed.";
            }
            else if (string.Equals(actionId, ToggleTlsLinksActionId, StringComparison.OrdinalIgnoreCase))
            {
                _settings = (_settings with { PreferTlsLinks = !_settings.PreferTlsLinks }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                if (_pairing is not null)
                {
                    _pairing.CachedQr = null;
                }
            }
            else if (actionId.StartsWith(SelectLanIpPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string ip = actionId[SelectLanIpPrefix.Length..].Trim();
                _settings = (_settings with { SelectedLanIp = string.IsNullOrEmpty(ip) ? null : ip }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                if (_pairing is not null)
                {
                    _pairing.CachedQr = null;
                }
            }
            else if (actionId.StartsWith(RevokeDevicePrefix, StringComparison.OrdinalIgnoreCase))
            {
                await RevokeDeviceLockedAsync(actionId[RevokeDevicePrefix.Length..].Trim(), cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(ToggleMediaPermPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await TogglePermissionLockedAsync(actionId[ToggleMediaPermPrefix.Length..].Trim(), PermissionKind.Media, cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(ToggleInputPermPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await TogglePermissionLockedAsync(actionId[ToggleInputPermPrefix.Length..].Trim(), PermissionKind.Input, cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(ToggleFilesPermPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await TogglePermissionLockedAsync(actionId[ToggleFilesPermPrefix.Length..].Trim(), PermissionKind.Files, cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(AcceptTransferPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await AcceptPendingTransferLockedAsync(actionId[AcceptTransferPrefix.Length..].Trim(), cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(RejectTransferPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await RejectPendingTransferLockedAsync(actionId[RejectTransferPrefix.Length..].Trim(), cancellationToken).ConfigureAwait(false);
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
        if (_mediaSubscribed)
        {
            _mediaBackend.SessionChanged -= OnMediaBackendChanged;
            _mediaSubscribed = false;
        }

        if (_networkSubscribed)
        {
            _networkDiscovery.NetworkChanged -= OnNetworkChanged;
            _networkSubscribed = false;
        }

        foreach (StagedIncomingTransfer staged in _inFlightTransfers.Values)
        {
            staged.DisposeAndDeleteTempFile();
        }

        _inFlightTransfers.Clear();

        if (_server is not null)
        {
            try
            {
                _server.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            catch
            {
            }

            _server = null;
        }

        _gate.Dispose();
    }

    // --- ICompanionServerHandler ---

    async Task<(int StatusCode, object Body)> ICompanionServerHandler.HandlePairInfoAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ExpirePairingIfStaleLocked();
            if (_pairing is null)
            {
                return (404, new ErrorResponseDto("Pairing window is not active."));
            }

            return (200, new PairInfoResponseDto(
                Active: true,
                ExpiresUtc: _pairing.ExpiresUtc.ToString("O", CultureInfo.InvariantCulture),
                ServerEphemeralPub: Convert.ToBase64String(_pairing.ServerPublicKey)));
        }
        finally
        {
            _gate.Release();
        }
    }

    async Task<(int StatusCode, object Body)> ICompanionServerHandler.HandlePairExchangeAsync(PairRequestDto request, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ExpirePairingIfStaleLocked();
            if (_pairing is null)
            {
                return (403, new ErrorResponseDto("No active pairing window. Generate a pairing code on the desktop."));
            }

            if (string.IsNullOrWhiteSpace(request.PairingCode) || string.IsNullOrWhiteSpace(request.ClientEphemeralPub))
            {
                return (400, new ErrorResponseDto("Missing pairing code or ephemeral key."));
            }

            byte[] clientPub;
            try
            {
                clientPub = Convert.FromBase64String(request.ClientEphemeralPub.Trim());
            }
            catch (FormatException)
            {
                return (400, new ErrorResponseDto("Invalid ephemeral public key encoding."));
            }

            if (clientPub.Length != CompanionSessionCrypto.KeyByteLength)
            {
                return (400, new ErrorResponseDto("Invalid ephemeral public key length."));
            }

            byte[] candidateCodeBytes = Encoding.UTF8.GetBytes(request.PairingCode.Trim());
            byte[] expectedCodeBytes = Encoding.UTF8.GetBytes(_pairing.Code);
            bool codeMatches = candidateCodeBytes.Length == expectedCodeBytes.Length &&
                               CryptographicOperations.FixedTimeEquals(candidateCodeBytes, expectedCodeBytes);

            if (!codeMatches)
            {
                _pairing.RemainingAttempts--;
                if (_pairing.RemainingAttempts <= 0)
                {
                    ClearPairingLocked();
                    _statusMessage = "Pairing locked and closed after 5 invalid code attempts.";
                    PublishSnapshotLocked();
                    return (429, new ErrorResponseDto("Too many failed pairing attempts. Generate a new code on PC."));
                }

                PublishSnapshotLocked();
                return (401, new ErrorResponseDto("Incorrect pairing code."));
            }

            byte[] shared = CompanionSessionCrypto.ComputeX25519SharedSecret(_pairing.ServerPrivateKey, clientPub);
            if (CompanionSessionCrypto.IsAllZero(shared))
            {
                return (400, new ErrorResponseDto("Weak client ephemeral key rejected."));
            }

            string pairingCode = _pairing.Code;
            string deviceId = Convert.ToHexString(CompanionSessionCrypto.GenerateRandomBytes(16)).ToLowerInvariant();
            byte[] deviceSecret = CompanionSessionCrypto.GenerateRandomBytes(CompanionSessionCrypto.KeyByteLength);
            string safeName = SanitizeDeviceName(request.DeviceName);

            byte[] wrappedBytes;
            try
            {
                byte[] wrapKey = CompanionSessionCrypto.DerivePairingWrapKey(shared, pairingCode);
                PairSecretInnerDto inner = new(Convert.ToBase64String(deviceSecret));
                byte[] innerJson = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(inner, PhoneDeckJsonContext.Default.PairSecretInnerDto);
                wrappedBytes = CompanionSessionCrypto.EncryptFrame(wrapKey, "PAIR", 1, deviceId, innerJson);
                CryptographicOperations.ZeroMemory(wrapKey);
                CryptographicOperations.ZeroMemory(innerJson);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(shared);
            }

            byte[] dpapiBlob = _protector.Protect(deviceSecret, "phone-device-secret");
            CryptographicOperations.ZeroMemory(deviceSecret);

            // Least-privilege default: AllowInput defaults to false until user authorizes on PC.
            PairedDeviceStoredRecord record = new(
                DeviceId: deviceId,
                DeviceName: safeName,
                ProtectedSecretBase64: Convert.ToBase64String(dpapiBlob),
                AllowMedia: true,
                AllowInput: false,
                AllowFiles: true,
                CreatedUtc: _timeProvider.GetUtcNow(),
                LastSeenUtc: _timeProvider.GetUtcNow(),
                LastRemoteEndpoint: null);

            await _store.SaveDeviceAsync(record, cancellationToken).ConfigureAwait(false);
            _devices[deviceId] = record;

            ClearPairingLocked();
            _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Paired {safeName} (Media + Files enabled; Input off by default).");
            PublishSnapshotLocked();

            return (200, new PairResponseDto(deviceId, Convert.ToBase64String(wrappedBytes)));
        }
        finally
        {
            _gate.Release();
        }
    }

    async Task<(AuthenticatedDeviceContext? Device, WsAuthResultDto? InitialState, bool IsRevoked)> ICompanionServerHandler.AuthenticateSessionAsync(
        string deviceId,
        byte[] serverNonce,
        byte[] clientNonce,
        byte[] clientEphemeralPub,
        byte[] serverEphemeralPub,
        byte[] candidateMac,
        string? remoteEndpoint,
        CancellationToken cancellationToken)
    {
        PairedDeviceStoredRecord? record;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_devices.TryGetValue(deviceId, out record))
            {
                return (null, null, true);
            }
        }
        finally
        {
            _gate.Release();
        }

        byte[] deviceSecret;
        try
        {
            deviceSecret = _protector.Unprotect(Convert.FromBase64String(record.ProtectedSecretBase64), "phone-device-secret");
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return (null, null, true);
        }

        if (!CompanionSessionCrypto.VerifyAuthMac(
            deviceSecret,
            deviceId,
            serverNonce,
            clientNonce,
            clientEphemeralPub,
            serverEphemeralPub,
            candidateMac))
        {
            CryptographicOperations.ZeroMemory(deviceSecret);
            return (null, null, false);
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        await _store.UpdateDeviceLastSeenAsync(deviceId, now, remoteEndpoint, cancellationToken).ConfigureAwait(false);

        WsStatePushDto push = await BuildDeviceStatePushAsync(record, cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_devices.TryGetValue(deviceId, out PairedDeviceStoredRecord? latest))
            {
                _devices[deviceId] = latest with { LastSeenUtc = now, LastRemoteEndpoint = remoteEndpoint };
                PublishSnapshotLocked();
            }
        }
        finally
        {
            _gate.Release();
        }

        WsAuthResultDto result = new(
            T: "auth.ok",
            Message: null,
            Permissions: push.Permissions,
            Media: push.Media,
            VolumePercent: push.VolumePercent,
            IsMuted: push.IsMuted,
            VitalsSummary: push.VitalsSummary);
        return (new AuthenticatedDeviceContext(record.DeviceId, record.DeviceName, deviceSecret), result, false);
    }

    async Task ICompanionServerHandler.HandleClientCommandAsync(
        string deviceId,
        WsClientCommandDto command,
        Func<object, Task> sendEncryptedAsync,
        CancellationToken cancellationToken)
    {
        PairedDeviceStoredRecord? device;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _devices.TryGetValue(deviceId, out device);
        }
        finally
        {
            _gate.Release();
        }

        if (device is null)
        {
            await sendEncryptedAsync(new WsErrorDto("error", "Device authorization revoked.")).ConfigureAwait(false);
            return;
        }

        switch (command.T)
        {
            case "media.command":
                await HandleRemoteMediaCommandAsync(device, command, sendEncryptedAsync, cancellationToken).ConfigureAwait(false);
                break;

            case "input.pointer":
                HandleRemotePointerCommand(device, command, sendEncryptedAsync);
                break;

            case "input.key":
                HandleRemoteKeyCommand(device, command, sendEncryptedAsync);
                break;

            case "file.offer":
                await HandleIncomingFileOfferAsync(device, command, sendEncryptedAsync, cancellationToken).ConfigureAwait(false);
                break;

            case "file.chunk":
                await HandleIncomingFileChunkAsync(device, command, sendEncryptedAsync, cancellationToken).ConfigureAwait(false);
                break;

            case "file.cancel":
                await HandleIncomingFileCancelAsync(device, command, sendEncryptedAsync, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    async Task ICompanionServerHandler.OnSessionDisconnectedAsync(string deviceId, bool anyRemainingForDevice)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!anyRemainingForDevice)
            {
                List<string> staleIds = [.. _inFlightTransfers.Values
                    .Where(t => string.Equals(t.DeviceId, deviceId, StringComparison.Ordinal) && t.State == CompanionTransferState.Receiving)
                    .Select(t => t.TransferId)];

                foreach (string tid in staleIds)
                {
                    if (_inFlightTransfers.Remove(tid, out StagedIncomingTransfer? staged))
                    {
                        staged.DisposeAndDeleteTempFile();
                        _transfers[tid] = staged.ToSummary(CompanionTransferState.Failed, null, "Phone disconnected during upload.");
                        await _store.SaveTransferAsync(ToStoredRecord(_transfers[tid]), CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    // --- Remote Action Handlers ---

    private async Task HandleRemoteMediaCommandAsync(
        PairedDeviceStoredRecord device,
        WsClientCommandDto command,
        Func<object, Task> sendEncryptedAsync,
        CancellationToken cancellationToken)
    {
        if (!device.AllowMedia)
        {
            await sendEncryptedAsync(new WsErrorDto("error", "Media control is not authorized for this device.")).ConfigureAwait(false);
            return;
        }

        string action = command.Action ?? string.Empty;
        switch (action)
        {
            case "play-pause":
                await _mediaBackend.TogglePlayPauseAsync(cancellationToken).ConfigureAwait(false);
                break;
            case "previous":
                await _mediaBackend.SkipPreviousAsync(cancellationToken).ConfigureAwait(false);
                break;
            case "next":
                await _mediaBackend.SkipNextAsync(cancellationToken).ConfigureAwait(false);
                break;
            case "toggle-mute":
            {
                SystemControlsViewPayload cur = await _systemControl.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
                if (cur.HasOutputAudio)
                {
                    await _systemControl.SetOutputMutedAsync(!cur.IsOutputMuted, cancellationToken).ConfigureAwait(false);
                }

                break;
            }
            case "set-volume":
            {
                int pct = Math.Clamp((int)Math.Round(command.Value ?? 0), 0, 100);
                await _systemControl.SetMasterVolumeAsync(pct, cancellationToken).ConfigureAwait(false);
                break;
            }
            default:
                await sendEncryptedAsync(new WsErrorDto("error", "Unsupported media action.")).ConfigureAwait(false);
                return;
        }

        WsStatePushDto push = await BuildDeviceStatePushAsync(device, cancellationToken).ConfigureAwait(false);
        await sendEncryptedAsync(push).ConfigureAwait(false);
    }

    private void HandleRemotePointerCommand(
        PairedDeviceStoredRecord device,
        WsClientCommandDto command,
        Func<object, Task> sendEncryptedAsync)
    {
        if (!device.AllowInput)
        {
            _ = sendEncryptedAsync(new WsErrorDto("error", "Pointer/keyboard access is disabled. Authorize Allow Input on desktop."));
            return;
        }

        switch (command.Kind)
        {
            case "move":
                _remoteInput.MovePointerRelative(command.Dx ?? 0, command.Dy ?? 0);
                break;
            case "click":
            {
                RemotePointerButton btn = (command.Button ?? string.Empty).ToLowerInvariant() switch
                {
                    "right" => RemotePointerButton.Right,
                    "middle" => RemotePointerButton.Middle,
                    _ => RemotePointerButton.Left,
                };
                _remoteInput.ClickPointer(btn);
                break;
            }
            case "scroll":
                _remoteInput.ScrollWheel(command.DeltaY ?? 0);
                break;
        }
    }

    private void HandleRemoteKeyCommand(
        PairedDeviceStoredRecord device,
        WsClientCommandDto command,
        Func<object, Task> sendEncryptedAsync)
    {
        if (!device.AllowInput)
        {
            _ = sendEncryptedAsync(new WsErrorDto("error", "Pointer/keyboard access is disabled. Authorize Allow Input on desktop."));
            return;
        }

        if (!string.IsNullOrEmpty(command.Text))
        {
            _remoteInput.SendUnicodeText(command.Text);
            return;
        }

        if (!string.IsNullOrWhiteSpace(command.Key) && !_remoteInput.SendAllowlistedKey(command.Key))
        {
            _ = sendEncryptedAsync(new WsErrorDto("error", "Key is not on the remote safety allowlist."));
        }
    }

    // --- File Transfer Staging & User Confirmation ---

    private async Task HandleIncomingFileOfferAsync(
        PairedDeviceStoredRecord device,
        WsClientCommandDto command,
        Func<object, Task> sendEncryptedAsync,
        CancellationToken cancellationToken)
    {
        if (!device.AllowFiles)
        {
            await sendEncryptedAsync(new WsErrorDto("error", "File transfers are disabled for this device.")).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(command.TransferId) ||
            !command.ByteSize.HasValue ||
            command.ByteSize.Value < 0 ||
            command.ByteSize.Value > MaxIncomingFileBytes ||
            string.IsNullOrWhiteSpace(command.Sha256Hex))
        {
            await sendEncryptedAsync(new WsErrorDto("error", "Invalid file offer metadata or exceeds 100 MB limit.")).ConfigureAwait(false);
            return;
        }

        string safeId = SanitizeIdentifier(command.TransferId);
        string safeFileName = SanitizeIncomingFileName(command.FileName);
        string partPath = Path.Combine(_incomingStagingDir, $"{safeId}.part");

        StagedIncomingTransfer staged = new(
            safeId,
            device.DeviceId,
            device.DeviceName,
            safeFileName,
            command.ByteSize.Value,
            command.Sha256Hex.Trim().ToLowerInvariant(),
            partPath,
            _timeProvider.GetUtcNow());

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_inFlightTransfers.Remove(safeId, out StagedIncomingTransfer? existing))
            {
                existing.DisposeAndDeleteTempFile();
            }

            Directory.CreateDirectory(_incomingStagingDir);
            staged.OpenWriter();
            _inFlightTransfers[safeId] = staged;

            CompanionFileTransferSummary summary = staged.ToSummary(CompanionTransferState.Receiving, null, "Receiving encrypted chunks...");
            _transfers[safeId] = summary;
            await _store.SaveTransferAsync(ToStoredRecord(summary), cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }

        await sendEncryptedAsync(new WsTransferStatusDto("transfer.status", safeId, safeFileName, staged.DeclaredByteSize, 0, "Receiving", "Staging incoming transfer...")).ConfigureAwait(false);
    }

    private async Task HandleIncomingFileChunkAsync(
        PairedDeviceStoredRecord device,
        WsClientCommandDto command,
        Func<object, Task> sendEncryptedAsync,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.TransferId))
        {
            return;
        }

        string safeId = SanitizeIdentifier(command.TransferId);
        byte[] chunkBytes;
        try
        {
            chunkBytes = string.IsNullOrEmpty(command.DataB64) ? [] : Convert.FromBase64String(command.DataB64);
        }
        catch (FormatException)
        {
            await FailInFlightTransferAsync(safeId, "Malformed chunk data.", sendEncryptedAsync, cancellationToken).ConfigureAwait(false);
            return;
        }

        CompanionFileTransferSummary? updatedSummary = null;
        string? errorMsg = null;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_inFlightTransfers.TryGetValue(safeId, out StagedIncomingTransfer? staged) ||
                !string.Equals(staged.DeviceId, device.DeviceId, StringComparison.Ordinal))
            {
                errorMsg = "Unknown or expired transfer session.";
            }
            else if (staged.State != CompanionTransferState.Receiving)
            {
                errorMsg = "Transfer is no longer accepting chunks.";
            }
            else if ((command.Index ?? -1) != staged.NextChunkIndex)
            {
                errorMsg = "Out-of-order transfer chunk detected.";
            }
            else if (staged.BytesReceived + chunkBytes.Length > staged.DeclaredByteSize ||
                     staged.BytesReceived + chunkBytes.Length > MaxIncomingFileBytes)
            {
                errorMsg = "Received bytes exceeded declared transfer size.";
            }
            else
            {
                staged.WriteChunk(chunkBytes);
                bool completedUpload = command.IsLast == true;
                if (completedUpload)
                {
                    staged.CloseWriter();
                    string actualSha = staged.FinalizeSha256Hex();
                    if (staged.BytesReceived != staged.DeclaredByteSize ||
                        !string.Equals(actualSha, staged.DeclaredSha256Hex, StringComparison.OrdinalIgnoreCase))
                    {
                        _inFlightTransfers.Remove(safeId);
                        staged.DisposeAndDeleteTempFile();
                        updatedSummary = staged.ToSummary(CompanionTransferState.Failed, null, "SHA-256 verification failed.");
                        _transfers[safeId] = updatedSummary;
                        await _store.SaveTransferAsync(ToStoredRecord(updatedSummary), cancellationToken).ConfigureAwait(false);
                        PublishSnapshotLocked();
                        errorMsg = "File integrity verification failed.";
                    }
                    else
                    {
                        staged.State = CompanionTransferState.PendingConfirmation;
                        updatedSummary = staged.ToSummary(CompanionTransferState.PendingConfirmation, null, "Awaiting desktop confirmation.");
                        _transfers[safeId] = updatedSummary;
                        await _store.SaveTransferAsync(ToStoredRecord(updatedSummary), cancellationToken).ConfigureAwait(false);
                        PublishSnapshotLocked();

                        if (_context is not null)
                        {
                            await _context.EventBus.PublishAsync(
                                new AppNotificationEvent(
                                    ModuleId,
                                    "Phone Companion",
                                    "Phone Transfer Ready",
                                    string.Create(CultureInfo.InvariantCulture, $"Accept '{staged.FileName}' from {staged.DeviceName} in Deck."),
                                    Category: "Transfers",
                                    ExternalId: staged.TransferId),
                                cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
                else
                {
                    updatedSummary = staged.ToSummary(CompanionTransferState.Receiving, null, "Receiving...");
                    _transfers[safeId] = updatedSummary;
                    if (staged.NextChunkIndex % 8 == 0)
                    {
                        PublishSnapshotLocked();
                    }
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        if (errorMsg is not null)
        {
            if (_inFlightTransfers.ContainsKey(safeId))
            {
                await FailInFlightTransferAsync(safeId, errorMsg, sendEncryptedAsync, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await sendEncryptedAsync(new WsErrorDto("error", errorMsg)).ConfigureAwait(false);
            }

            return;
        }

        if (updatedSummary is not null)
        {
            await sendEncryptedAsync(new WsTransferStatusDto(
                "transfer.status",
                updatedSummary.TransferId,
                updatedSummary.FileName,
                updatedSummary.ByteSize,
                updatedSummary.BytesReceived,
                updatedSummary.State.ToString(),
                updatedSummary.StatusMessage)).ConfigureAwait(false);
        }
    }

    private async Task HandleIncomingFileCancelAsync(
        PairedDeviceStoredRecord device,
        WsClientCommandDto command,
        Func<object, Task> sendEncryptedAsync,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.TransferId))
        {
            return;
        }

        string safeId = SanitizeIdentifier(command.TransferId);
        CompanionFileTransferSummary? canceledSummary = null;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_inFlightTransfers.TryGetValue(safeId, out StagedIncomingTransfer? staged) &&
                string.Equals(staged.DeviceId, device.DeviceId, StringComparison.Ordinal))
            {
                _inFlightTransfers.Remove(safeId);
                staged.DisposeAndDeleteTempFile();
                canceledSummary = staged.ToSummary(CompanionTransferState.Canceled, null, "Canceled by phone.");
                _transfers[safeId] = canceledSummary;
                await _store.SaveTransferAsync(ToStoredRecord(canceledSummary), cancellationToken).ConfigureAwait(false);
                PublishSnapshotLocked();
            }
        }
        finally
        {
            _gate.Release();
        }

        if (canceledSummary is not null)
        {
            await sendEncryptedAsync(new WsTransferStatusDto(
                "transfer.status",
                canceledSummary.TransferId,
                canceledSummary.FileName,
                canceledSummary.ByteSize,
                canceledSummary.BytesReceived,
                "Canceled",
                "Canceled by phone.")).ConfigureAwait(false);
        }
    }

    private async Task FailInFlightTransferAsync(
        string transferId,
        string reason,
        Func<object, Task> sendEncryptedAsync,
        CancellationToken cancellationToken)
    {
        CompanionFileTransferSummary? summary = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_inFlightTransfers.Remove(transferId, out StagedIncomingTransfer? staged))
            {
                staged.DisposeAndDeleteTempFile();
                summary = staged.ToSummary(CompanionTransferState.Failed, null, reason);
                _transfers[transferId] = summary;
                await _store.SaveTransferAsync(ToStoredRecord(summary), cancellationToken).ConfigureAwait(false);
                PublishSnapshotLocked();
            }
        }
        finally
        {
            _gate.Release();
        }

        if (summary is not null)
        {
            await sendEncryptedAsync(new WsTransferStatusDto(
                "transfer.status",
                summary.TransferId,
                summary.FileName,
                summary.ByteSize,
                summary.BytesReceived,
                "Failed",
                reason)).ConfigureAwait(false);
        }
    }

    private async Task AcceptPendingTransferLockedAsync(string transferId, CancellationToken cancellationToken)
    {
        if (!_inFlightTransfers.TryGetValue(transferId, out StagedIncomingTransfer? staged) ||
            staged.State != CompanionTransferState.PendingConfirmation)
        {
            return;
        }

        _inFlightTransfers.Remove(transferId);
        try
        {
            Directory.CreateDirectory(_downloadsDir);
            string destPath = EnsureUniqueDestinationPath(_downloadsDir, staged.FileName);
            staged.CloseWriter();
            File.Move(staged.StagedTempPath, destPath);

            CompanionFileTransferSummary done = staged.ToSummary(CompanionTransferState.Completed, destPath, "Saved to Downloads.");
            _transfers[transferId] = done;
            await _store.SaveTransferAsync(ToStoredRecord(done), cancellationToken).ConfigureAwait(false);
            _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Saved '{staged.FileName}' cleanly.");

            if (_server is not null)
            {
                await _server.SendToDeviceAsync(
                    staged.DeviceId,
                    new WsTransferStatusDto("transfer.status", done.TransferId, done.FileName, done.ByteSize, done.BytesReceived, "Completed", $"Saved on PC: {Path.GetFileName(destPath)}")).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            staged.DisposeAndDeleteTempFile();
            CompanionFileTransferSummary fail = staged.ToSummary(CompanionTransferState.Failed, null, ex.Message);
            _transfers[transferId] = fail;
            await _store.SaveTransferAsync(ToStoredRecord(fail), cancellationToken).ConfigureAwait(false);
            _statusMessage = $"Failed saving '{staged.FileName}': {ex.Message}";
        }
    }

    private async Task RejectPendingTransferLockedAsync(string transferId, CancellationToken cancellationToken)
    {
        if (!_inFlightTransfers.Remove(transferId, out StagedIncomingTransfer? staged))
        {
            return;
        }

        staged.DisposeAndDeleteTempFile();
        CompanionFileTransferSummary rejected = staged.ToSummary(CompanionTransferState.Rejected, null, "Rejected by desktop user.");
        _transfers[transferId] = rejected;
        await _store.SaveTransferAsync(ToStoredRecord(rejected), cancellationToken).ConfigureAwait(false);
        _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Rejected '{staged.FileName}'. Staged file deleted.");

        if (_server is not null)
        {
            await _server.SendToDeviceAsync(
                staged.DeviceId,
                new WsTransferStatusDto("transfer.status", rejected.TransferId, rejected.FileName, rejected.ByteSize, rejected.BytesReceived, "Rejected", "Rejected on desktop.")).ConfigureAwait(false);
        }
    }

    // --- Internal Server/Device Helpers ---

    private async Task StartServerLockedAsync(CancellationToken cancellationToken)
    {
        if (_server is null || _server.IsRunning)
        {
            return;
        }

        try
        {
            await _server.StartAsync(_settings.ListenPort, cancellationToken).ConfigureAwait(false);
            _lastServerError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            _lastServerError = $"Could not start local companion listener: {ex.Message}";
            if (_context is not null)
            {
                LogCompanionLifecycleError(_context.Logger, ex);
            }
        }
    }

    private void StartNewPairingSessionLocked()
    {
        (byte[] priv, byte[] pub) = CompanionSessionCrypto.GenerateX25519KeyPair();
        int codeNum = RandomNumberGenerator.GetInt32(0, 1_000_000);
        string code = codeNum.ToString("D6", CultureInfo.InvariantCulture);

        _pairing?.Dispose();
        _pairing = new ActivePairingRuntime(
            code,
            priv,
            pub,
            _timeProvider.GetUtcNow().Add(PairingCodeTtl),
            MaxPairingFailures);

        _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Pairing code {code} active for 2 minutes.");
    }

    private void ClearPairingLocked()
    {
        _pairing?.Dispose();
        _pairing = null;
    }

    private void ExpirePairingIfStaleLocked()
    {
        if (_pairing is not null && _timeProvider.GetUtcNow() > _pairing.ExpiresUtc)
        {
            ClearPairingLocked();
        }
    }

    private async Task RevokeDeviceLockedAsync(string deviceId, CancellationToken cancellationToken)
    {
        if (!_devices.Remove(deviceId, out PairedDeviceStoredRecord? removed))
        {
            return;
        }

        await _store.DeleteDeviceAsync(deviceId, cancellationToken).ConfigureAwait(false);

        List<string> staleTransfers = [.. _inFlightTransfers.Values
            .Where(t => string.Equals(t.DeviceId, deviceId, StringComparison.Ordinal))
            .Select(t => t.TransferId)];

        foreach (string tid in staleTransfers)
        {
            if (_inFlightTransfers.Remove(tid, out StagedIncomingTransfer? staged))
            {
                staged.DisposeAndDeleteTempFile();
                CompanionFileTransferSummary canceled = staged.ToSummary(CompanionTransferState.Canceled, null, "Device revoked.");
                _transfers[tid] = canceled;
                await _store.SaveTransferAsync(ToStoredRecord(canceled), cancellationToken).ConfigureAwait(false);
            }
        }

        if (_server is not null)
        {
            await _server.RevokeDeviceSessionsAsync(deviceId).ConfigureAwait(false);
        }

        _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Revoked '{removed.DeviceName}' and terminated its sessions.");
    }

    private async Task TogglePermissionLockedAsync(string deviceId, PermissionKind kind, CancellationToken cancellationToken)
    {
        if (!_devices.TryGetValue(deviceId, out PairedDeviceStoredRecord? current))
        {
            return;
        }

        PairedDeviceStoredRecord updated = kind switch
        {
            PermissionKind.Media => current with { AllowMedia = !current.AllowMedia },
            PermissionKind.Input => current with { AllowInput = !current.AllowInput },
            PermissionKind.Files => current with { AllowFiles = !current.AllowFiles },
            _ => current,
        };

        _devices[deviceId] = updated;
        await _store.UpdateDevicePermissionsAsync(deviceId, updated.AllowMedia, updated.AllowInput, updated.AllowFiles, cancellationToken).ConfigureAwait(false);

        if (_server is not null)
        {
            WsStatePushDto push = await BuildDeviceStatePushAsync(updated, cancellationToken).ConfigureAwait(false);
            await _server.SendToDeviceAsync(deviceId, push).ConfigureAwait(false);
        }
    }

    private async Task CleanupAllInFlightTransfersLockedAsync(CompanionTransferState nextState, string message)
    {
        foreach (KeyValuePair<string, StagedIncomingTransfer> kvp in _inFlightTransfers.ToList())
        {
            _inFlightTransfers.Remove(kvp.Key);
            kvp.Value.DisposeAndDeleteTempFile();
            CompanionFileTransferSummary sum = kvp.Value.ToSummary(nextState, null, message);
            _transfers[kvp.Key] = sum;
            await _store.SaveTransferAsync(ToStoredRecord(sum), CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<WsStatePushDto> BuildDeviceStatePushAsync(PairedDeviceStoredRecord device, CancellationToken cancellationToken)
    {
        MediaBackendSessionState? media = null;
        try
        {
            media = await _mediaBackend.ReadCurrentStateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
        }

        int vol = 50;
        bool muted = false;
        string vitals = "Connected";
        try
        {
            SystemControlsViewPayload sys = await _systemControl.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
            vol = sys.VolumePercent;
            muted = sys.IsOutputMuted;
            vitals = sys.CanAdjustBrightness && sys.BrightnessPercent.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"Audio {sys.VolumePercent}% · Brightness {sys.BrightnessPercent.Value}%")
                : string.Create(CultureInfo.InvariantCulture, $"Audio {sys.VolumePercent}%");
        }
        catch
        {
        }

        WsMediaStateDto mediaDto = media is { HasSession: true }
            ? new WsMediaStateDto(
                string.IsNullOrWhiteSpace(media.Title) ? "Active Media" : media.Title,
                string.IsNullOrWhiteSpace(media.Artist) ? (media.SourceApp ?? "Windows Media") : $"{media.Artist} · {media.SourceApp ?? "Media"}",
                media.IsPlaying)
            : new WsMediaStateDto("No active media", "Start playback on PC to control here", false);

        return new WsStatePushDto(
            "state",
            new WsPermissionsDto(device.AllowMedia, device.AllowInput, device.AllowFiles),
            mediaDto,
            vol,
            muted,
            vitals);
    }

    private async Task SaveSettingsLockedAsync(CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            await _context.SaveSettingsJsonAsync(_settings.ToJson(), cancellationToken).ConfigureAwait(false);
        }
    }

    private void OnMediaBackendChanged(object? sender, EventArgs e)
    {
        if (_disposed || _server is null || !_server.IsRunning)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            if (_disposed || _server is null)
            {
                return;
            }

            await _server.BroadcastStateAsync(async deviceId =>
            {
                PairedDeviceStoredRecord? dev;
                await _gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    _devices.TryGetValue(deviceId, out dev);
                }
                finally
                {
                    _gate.Release();
                }

                return dev is null ? null : await BuildDeviceStatePushAsync(dev, CancellationToken.None).ConfigureAwait(false);
            }).ConfigureAwait(false);
        });
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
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
                    _server?.RefreshCertificateIfNetworkChanged();
                    if (_pairing is not null)
                    {
                        _pairing.CachedQr = null;
                    }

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

    private void PublishSnapshotLocked()
    {
        _snapshot = BuildSnapshot();
        _context?.PublishState(_snapshot);
    }

    private ModulePresentationSnapshot BuildSnapshot()
    {
        IReadOnlyList<string> lanIps = _networkDiscovery.GetActiveLanIPv4Addresses();
        string? selectedIp = !string.IsNullOrWhiteSpace(_settings.SelectedLanIp) && lanIps.Contains(_settings.SelectedLanIp, StringComparer.Ordinal)
            ? _settings.SelectedLanIp
            : (lanIps.Count > 0 ? lanIps[0] : null);

        bool tlsAvailable = _server?.IsTlsReady ?? false;
        string scheme = (_settings.PreferTlsLinks && tlsAvailable) ? "https" : "http";
        int port = _server?.ListenPort ?? _settings.ListenPort;
        bool isRunning = _server?.IsRunning ?? false;

        ActivePairingSession? pairingView = null;
        bool[,]? qr = null;
        if (_pairing is not null && isRunning && !string.IsNullOrWhiteSpace(selectedIp))
        {
            string url = string.Create(CultureInfo.InvariantCulture, $"{scheme}://{selectedIp}:{port}/?pair={_pairing.Code}");
            if (_pairing.CachedQr is null || !string.Equals(_pairing.CachedUrl, url, StringComparison.Ordinal))
            {
                try
                {
                    _pairing.CachedQr = QrMatrixEncoder.Encode(url);
                    _pairing.CachedUrl = url;
                }
                catch (ArgumentException)
                {
                    _pairing.CachedQr = null;
                }
            }

            pairingView = new ActivePairingSession(_pairing.Code, url, _pairing.ExpiresUtc, _pairing.RemainingAttempts);
            qr = _pairing.CachedQr;
        }

        List<PairedCompanionDevice> deviceViews = [.. _devices.Values
            .OrderByDescending(d => _server?.IsDeviceConnected(d.DeviceId) ?? false)
            .ThenByDescending(d => d.CreatedUtc)
            .Select(d => new PairedCompanionDevice(
                d.DeviceId,
                d.DeviceName,
                d.AllowMedia,
                d.AllowInput,
                d.AllowFiles,
                IsConnected: _server?.IsDeviceConnected(d.DeviceId) ?? false,
                d.CreatedUtc,
                d.LastSeenUtc,
                d.LastRemoteEndpoint))];

        List<CompanionFileTransferSummary> transferViews = [.. _transfers.Values
            .OrderByDescending(t => t.State == CompanionTransferState.PendingConfirmation)
            .ThenByDescending(t => t.CreatedUtc)
            .Take(8)];

        PhoneDeckViewPayload payload = new(
            IsServerEnabled: _settings.IsServerEnabled,
            IsServerRunning: isRunning,
            ListenPort: port,
            IsTlsEnabled: tlsAvailable,
            PreferredScheme: scheme,
            LanEndpoints: lanIps,
            SelectedLanEndpoint: selectedIp,
            ActivePairing: pairingView,
            QrModules: qr,
            PairedDevices: deviceViews,
            Transfers: transferViews,
            ServerError: _lastServerError,
            StatusMessage: _statusMessage);

        int connectedCount = deviceViews.Count(d => d.IsConnected);
        int pendingCount = transferViews.Count(t => t.State == CompanionTransferState.PendingConfirmation);

        string compactLabel = pendingCount > 0
            ? string.Create(CultureInfo.InvariantCulture, $"File ({pendingCount})")
            : pairingView is not null
                ? string.Create(CultureInfo.InvariantCulture, $"Pair {pairingView.PairingCode}")
                : connectedCount > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"Deck ({connectedCount})")
                    : "Deck";

        string headline = !isRunning
            ? "Phone companion paused"
            : pairingView is not null
                ? string.Create(CultureInfo.InvariantCulture, $"Pairing Code: {pairingView.PairingCode}")
                : connectedCount > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{connectedCount} companion connected")
                    : string.Create(CultureInfo.InvariantCulture, $"{deviceViews.Count} paired device(s)");

        string detail = pendingCount > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{pendingCount} incoming file transfer(s) awaiting confirmation")
            : isRunning && selectedIp is not null
                ? string.Create(CultureInfo.InvariantCulture, $"Listening on {selectedIp}:{port} (E2EE AES-256-GCM)")
                : _lastServerError ?? "Enable server to pair phones over local Wi-Fi";

        return ModulePresentationSnapshot.CreateReady(
            ModuleId,
            Descriptor.DisplayName,
            compactLabel,
            headline,
            detail,
            primaryActionId: pairingView is null ? StartPairingActionId : CancelPairingActionId,
            primaryActionLabel: pairingView is null ? "Pair Phone" : "Cancel Pair",
            secondaryActionId: ToggleServerActionId,
            secondaryActionLabel: _settings.IsServerEnabled ? "Stop Server" : "Start Server") with
        {
            DetailModel = payload,
        };
    }

    private static string SanitizeDeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Mobile Companion";
        }

        StringBuilder sb = new();
        foreach (char ch in name.Trim())
        {
            if (!char.IsControl(ch) && sb.Length < 40)
            {
                sb.Append(ch);
            }
        }

        return sb.Length > 0 ? sb.ToString() : "Mobile Companion";
    }

    private static string SanitizeIdentifier(string raw)
    {
        StringBuilder sb = new();
        foreach (char ch in raw)
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_')
            {
                sb.Append(ch);
            }
        }

        return sb.Length > 0 ? sb.ToString() : Guid.NewGuid().ToString("N");
    }

    internal static string SanitizeIncomingFileName(string? rawName)
    {
        string baseName = string.IsNullOrWhiteSpace(rawName) ? "upload.bin" : Path.GetFileName(rawName.Trim().Replace('\\', '/'));
        char[] invalid = Path.GetInvalidFileNameChars();
        StringBuilder sb = new();
        foreach (char ch in baseName)
        {
            sb.Append(invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch);
        }

        string cleaned = sb.ToString().Trim(' ', '.');
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            return "upload.bin";
        }

        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }

    private static string EnsureUniqueDestinationPath(string folder, string fileName)
    {
        string target = Path.Combine(folder, fileName);
        if (!File.Exists(target))
        {
            return target;
        }

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 1; i <= 500; i++)
        {
            string candidate = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{stem} ({i}){ext}"));
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{stem}-{Guid.NewGuid():N}{ext}"));
    }

    private static CompanionTransferStoredRecord ToStoredRecord(CompanionFileTransferSummary summary) =>
        new(
            summary.TransferId,
            summary.DeviceId,
            summary.DeviceName,
            summary.FileName,
            summary.ByteSize,
            summary.BytesReceived,
            summary.Sha256Hex,
            summary.State,
            summary.SavedPath,
            summary.StatusMessage,
            summary.CreatedUtc);

    private enum PermissionKind
    {
        Media,
        Input,
        Files,
    }

    private sealed class ActivePairingRuntime(
        string code,
        byte[] serverPriv,
        byte[] serverPub,
        DateTimeOffset expiresUtc,
        int remainingAttempts) : IDisposable
    {
        public string Code { get; } = code;
        public byte[] ServerPrivateKey { get; } = serverPriv;
        public byte[] ServerPublicKey { get; } = serverPub;
        public DateTimeOffset ExpiresUtc { get; } = expiresUtc;
        public int RemainingAttempts { get; set; } = remainingAttempts;
        public string? CachedUrl { get; set; }
        public bool[,]? CachedQr { get; set; }

        public void Dispose() => CryptographicOperations.ZeroMemory(ServerPrivateKey);
    }

    private sealed class StagedIncomingTransfer(
        string transferId,
        string deviceId,
        string deviceName,
        string fileName,
        long declaredByteSize,
        string declaredSha256Hex,
        string stagedTempPath,
        DateTimeOffset createdUtc) : IDisposable
    {
        private FileStream? _stream;
        private IncrementalHash? _hasher;

        public string TransferId { get; } = transferId;
        public string DeviceId { get; } = deviceId;
        public string DeviceName { get; } = deviceName;
        public string FileName { get; } = fileName;
        public long DeclaredByteSize { get; } = declaredByteSize;
        public string DeclaredSha256Hex { get; } = declaredSha256Hex;
        public string StagedTempPath { get; } = stagedTempPath;
        public DateTimeOffset CreatedUtc { get; } = createdUtc;
        public long BytesReceived { get; private set; }
        public int NextChunkIndex { get; private set; }
        public CompanionTransferState State { get; set; } = CompanionTransferState.Receiving;

        public void OpenWriter()
        {
            _stream = new FileStream(StagedTempPath, FileMode.Create, FileAccess.Write, FileShare.None);
            _hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        }

        public void WriteChunk(byte[] bytes)
        {
            if (bytes.Length > 0)
            {
                _stream?.Write(bytes, 0, bytes.Length);
                _hasher?.AppendData(bytes);
                BytesReceived += bytes.Length;
            }

            NextChunkIndex++;
        }

        public void CloseWriter()
        {
            _stream?.Flush();
            _stream?.Dispose();
            _stream = null;
        }

        public string FinalizeSha256Hex()
        {
            if (_hasher is null)
            {
                return string.Empty;
            }

            byte[] hash = _hasher.GetHashAndReset();
            _hasher.Dispose();
            _hasher = null;
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public void Dispose()
        {
            CloseWriter();
            _hasher?.Dispose();
            _hasher = null;
        }

        public void DisposeAndDeleteTempFile()
        {
            CloseWriter();
            _hasher?.Dispose();
            _hasher = null;
            try
            {
                if (File.Exists(StagedTempPath))
                {
                    File.Delete(StagedTempPath);
                }
            }
            catch
            {
            }
        }

        public CompanionFileTransferSummary ToSummary(CompanionTransferState state, string? savedPath, string? statusMessage) =>
            new(
                TransferId,
                DeviceId,
                DeviceName,
                FileName,
                DeclaredByteSize,
                BytesReceived,
                DeclaredSha256Hex,
                state,
                savedPath,
                statusMessage,
                CreatedUtc);
    }

    [LoggerMessage(EventId = 5910, Level = LogLevel.Warning, Message = "Phone companion server failed cleanly.")]
    private static partial void LogCompanionLifecycleError(ILogger logger, Exception exception);
}
