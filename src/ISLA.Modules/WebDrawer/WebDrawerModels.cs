using System.Text.Json;
using System.Text.Json.Serialization;

namespace ISLA.Modules.WebDrawer;

public sealed record WebDrawerSettingsModel(
    bool IsBottomDockEnabled = false)
{
    public static WebDrawerSettingsModel Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new WebDrawerSettingsModel();
        }

        try
        {
            return JsonSerializer.Deserialize(json, WebDrawerJsonContext.Default.WebDrawerSettingsModel)
                ?? new WebDrawerSettingsModel();
        }
        catch (JsonException)
        {
            return new WebDrawerSettingsModel();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, WebDrawerJsonContext.Default.WebDrawerSettingsModel);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WebDrawerSettingsModel))]
internal sealed partial class WebDrawerJsonContext : JsonSerializerContext;
