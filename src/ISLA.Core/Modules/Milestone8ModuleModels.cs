namespace ISLA.Core.Modules;

/// <summary>
/// Persisted paired phone / companion device metadata and capability permissions.
/// Note: <c>deviceSecret</c> is never placed into UI view models or logs; only protected at rest via DPAPI.
/// </summary>
public sealed record PairedCompanionDevice(
    string DeviceId,
    string DeviceName,
    bool AllowMedia,
    bool AllowInput,
    bool AllowFiles,
    bool IsConnected,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? LastSeenUtc,
    string? LastRemoteEndpoint = null);

/// <summary>
/// Live or recently completed file transfer initiated by a paired phone companion.
/// </summary>
public sealed record CompanionFileTransferSummary(
    string TransferId,
    string DeviceId,
    string DeviceName,
    string FileName,
    long ByteSize,
    long BytesReceived,
    string Sha256Hex,
    CompanionTransferState State,
    string? SavedPath,
    string? StatusMessage,
    DateTimeOffset CreatedUtc);

public enum CompanionTransferState
{
    Receiving,
    PendingConfirmation,
    Completed,
    Rejected,
    Canceled,
    Failed,
}

/// <summary>
/// Represents an active single-use 6-digit pairing window.
/// </summary>
public sealed record ActivePairingSession(
    string PairingCode,
    string PairingUrl,
    DateTimeOffset ExpiresUtc,
    int RemainingAttempts);

/// <summary>
/// Complete UI view model published by <c>PhoneDeckModule</c> for Island &amp; Settings rendering.
/// </summary>
public sealed record PhoneDeckViewPayload(
    bool IsServerEnabled,
    bool IsServerRunning,
    int ListenPort,
    bool IsTlsEnabled,
    string PreferredScheme,
    IReadOnlyList<string> LanEndpoints,
    string? SelectedLanEndpoint,
    ActivePairingSession? ActivePairing,
    bool[,]? QrModules,
    IReadOnlyList<PairedCompanionDevice> PairedDevices,
    IReadOnlyList<CompanionFileTransferSummary> Transfers,
    string? ServerError,
    string? StatusMessage);
