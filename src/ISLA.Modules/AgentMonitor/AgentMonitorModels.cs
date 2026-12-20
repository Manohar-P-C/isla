using System.Text.Json;
using System.Text.Json.Serialization;

namespace ISLA.Modules.AgentMonitor;

public sealed record AgentMonitorSettingsModel(
    bool IsWebhookEnabled = false,
    int WebhookPort = 58430,
    bool EnableProcessHints = false,
    int StaleThresholdSeconds = 300)
{
    public const int DefaultWebhookPort = 58430;

    public AgentMonitorSettingsModel Normalize() =>
        this with
        {
            WebhookPort = WebhookPort is >= 0 and <= 65535 ? WebhookPort : DefaultWebhookPort,
            StaleThresholdSeconds = Math.Clamp(StaleThresholdSeconds, 30, 86400),
        };

    public static AgentMonitorSettingsModel Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AgentMonitorSettingsModel().Normalize();
        }

        try
        {
            AgentMonitorSettingsModel? parsed = JsonSerializer.Deserialize(json, AgentMonitorJsonContext.Default.AgentMonitorSettingsModel);
            return (parsed ?? new AgentMonitorSettingsModel()).Normalize();
        }
        catch (JsonException)
        {
            return new AgentMonitorSettingsModel().Normalize();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(Normalize(), AgentMonitorJsonContext.Default.AgentMonitorSettingsModel);
}

internal sealed record WebhookErrorDto(string Error);

internal sealed record WebhookAckDto(bool Accepted, string SourceId, string AgentName, string RunState, string HealthKind);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AgentMonitorSettingsModel))]
[JsonSerializable(typeof(WebhookErrorDto))]
[JsonSerializable(typeof(WebhookAckDto))]
internal sealed partial class AgentMonitorJsonContext : JsonSerializerContext;
