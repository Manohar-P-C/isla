using System.Text.Json;
using System.Text.Json.Serialization;

namespace ISLA.Modules.Gaming;

/// <summary>
/// Persisted user preferences for the Gaming / Performance module.
/// </summary>
public sealed record GamingSettingsModel(
    bool IsPaused = false,
    int SampleIntervalMs = 2000)
{
    public const int DefaultSampleIntervalMs = 2000;

    public GamingSettingsModel Normalize()
    {
        int normalizedInterval = SampleIntervalMs switch
        {
            <= 1000 => 1000,
            <= 2500 => 2000,
            _ => 5000,
        };

        return this with
        {
            SampleIntervalMs = normalizedInterval,
        };
    }

    public static GamingSettingsModel Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new GamingSettingsModel().Normalize();
        }

        try
        {
            GamingSettingsModel? parsed = JsonSerializer.Deserialize(json, GamingJsonContext.Default.GamingSettingsModel);
            return (parsed ?? new GamingSettingsModel()).Normalize();
        }
        catch (JsonException)
        {
            return new GamingSettingsModel().Normalize();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(Normalize(), GamingJsonContext.Default.GamingSettingsModel);
}

[JsonSerializable(typeof(GamingSettingsModel))]
internal sealed partial class GamingJsonContext : JsonSerializerContext;
