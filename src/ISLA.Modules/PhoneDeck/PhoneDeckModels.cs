using System.Text.Json;
using System.Text.Json.Serialization;

namespace ISLA.Modules.PhoneDeck;

/// <summary>
/// Persisted user configuration for the Phone Companion / PC Deck module.
/// </summary>
public sealed record PhoneDeckSettingsModel(
    bool IsServerEnabled = false,
    int ListenPort = 58420,
    bool PreferTlsLinks = false,
    string? SelectedLanIp = null)
{
    public const int DefaultPort = 58420;

    public PhoneDeckSettingsModel Normalize()
    {
        int validPort = ListenPort is >= 0 and <= 65535 ? ListenPort : DefaultPort;
        return this with
        {
            ListenPort = validPort,
            SelectedLanIp = string.IsNullOrWhiteSpace(SelectedLanIp) ? null : SelectedLanIp.Trim(),
        };
    }

    public static PhoneDeckSettingsModel Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new PhoneDeckSettingsModel().Normalize();
        }

        try
        {
            PhoneDeckSettingsModel? parsed = JsonSerializer.Deserialize(json, PhoneDeckJsonContext.Default.PhoneDeckSettingsModel);
            return (parsed ?? new PhoneDeckSettingsModel()).Normalize();
        }
        catch (JsonException)
        {
            return new PhoneDeckSettingsModel().Normalize();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(Normalize(), PhoneDeckJsonContext.Default.PhoneDeckSettingsModel);
}

internal sealed record PairInfoResponseDto(
    bool Active,
    string ExpiresUtc,
    string ServerEphemeralPub);

internal sealed record PairRequestDto(
    string? PairingCode,
    string? DeviceName,
    string? ClientEphemeralPub);

internal sealed record PairResponseDto(
    string DeviceId,
    string WrappedSecret);

internal sealed record PairSecretInnerDto(
    string DeviceSecretB64);

internal sealed record ErrorResponseDto(
    string Error);

internal sealed record WsHelloDto(
    string T,
    string ServerNonce,
    string ServerEphemeralPub);

internal sealed record WsClientAuthDto(
    string? T,
    string? DeviceId,
    string? ClientNonce,
    string? ClientEphemeralPub,
    string? Mac);

internal sealed record WsAuthResultDto(
    string T,
    string? Message,
    WsPermissionsDto? Permissions,
    WsMediaStateDto? Media,
    int VolumePercent,
    bool IsMuted,
    string? VitalsSummary);

internal sealed record WsPermissionsDto(
    bool AllowMedia,
    bool AllowInput,
    bool AllowFiles);

internal sealed record WsMediaStateDto(
    string Headline,
    string Detail,
    bool IsPlaying);

internal sealed record WsStatePushDto(
    string T,
    WsPermissionsDto Permissions,
    WsMediaStateDto Media,
    int VolumePercent,
    bool IsMuted,
    string? VitalsSummary);

internal sealed record WsEncryptedEnvelopeDto(
    ulong Seq,
    string? Ct);

internal sealed record WsClientCommandDto(
    string? T,
    string? Action,
    double? Value,
    string? Kind,
    int? Dx,
    int? Dy,
    int? DeltaY,
    string? Button,
    string? Key,
    string? Text,
    string? TransferId,
    string? FileName,
    long? ByteSize,
    string? Sha256Hex,
    int? Index,
    string? DataB64,
    bool? IsLast);

internal sealed record WsTransferStatusDto(
    string T,
    string TransferId,
    string FileName,
    long ByteSize,
    long BytesReceived,
    string State,
    string? StatusMessage);

internal sealed record WsErrorDto(
    string T,
    string Message);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PhoneDeckSettingsModel))]
[JsonSerializable(typeof(PairInfoResponseDto))]
[JsonSerializable(typeof(PairRequestDto))]
[JsonSerializable(typeof(PairResponseDto))]
[JsonSerializable(typeof(PairSecretInnerDto))]
[JsonSerializable(typeof(ErrorResponseDto))]
[JsonSerializable(typeof(WsHelloDto))]
[JsonSerializable(typeof(WsClientAuthDto))]
[JsonSerializable(typeof(WsAuthResultDto))]
[JsonSerializable(typeof(WsStatePushDto))]
[JsonSerializable(typeof(WsEncryptedEnvelopeDto))]
[JsonSerializable(typeof(WsClientCommandDto))]
[JsonSerializable(typeof(WsTransferStatusDto))]
[JsonSerializable(typeof(WsErrorDto))]
internal sealed partial class PhoneDeckJsonContext : JsonSerializerContext;
