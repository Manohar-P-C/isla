using System.Text;
using ISLA.Core.Modules;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class Milestone9ContractsTests
{
    [Fact]
    public void AgentParserDegradesStaleMissingTimestampMalformedAndOversizedPayloadsSafely()
    {
        DateTimeOffset now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        TimeSpan staleWindow = TimeSpan.FromMinutes(5);

        // Fresh valid Running payload
        byte[] freshJson = Encoding.UTF8.GetBytes("""
            {"agent":"Build\u0007Runner","state":"running","summary":"Compiling release targets\n\r","updatedUtc":"2026-12-20T11:58:00Z","url":"https://github.com/Manohar-P-C/isla"}
            """);
        AgentStatusEntry fresh = AgentStatusJsonParser.ParseUntrustedJson("src-1", AgentSourceKind.DropDirectory, "build.json", freshJson, now, staleWindow);
        Assert.Equal("BuildRunner", fresh.AgentName);
        Assert.Equal(AgentRunState.Running, fresh.RunState);
        Assert.Equal(AgentHealthKind.Live, fresh.HealthKind);
        Assert.Equal("https://github.com/Manohar-P-C/isla", fresh.DetailUrl);
        Assert.Equal("2m ago", fresh.FreshnessText);

        // Stale Running payload -> must NEVER claim Running once stale
        byte[] staleJson = Encoding.UTF8.GetBytes("""
            {"agent":"BuildRunner","state":"running","summary":"Old build","updatedUtc":"2026-12-20T11:40:00Z","url":"javascript:alert(1)"}
            """);
        AgentStatusEntry stale = AgentStatusJsonParser.ParseUntrustedJson("src-1", AgentSourceKind.DropDirectory, "build.json", staleJson, now, staleWindow);
        Assert.Equal(AgentHealthKind.Stale, stale.HealthKind);
        Assert.Equal(AgentRunState.Unknown, stale.RunState);
        Assert.Null(stale.DetailUrl);

        // Missing timestamp without file mtime fallback -> degrades Running -> Unknown + Stale
        byte[] missingTsJson = Encoding.UTF8.GetBytes("""{"agent":"Cli","state":"running","summary":"Working"}""");
        AgentStatusEntry missingTs = AgentStatusJsonParser.ParseUntrustedJson("src-2", AgentSourceKind.LocalWebhook, "webhook", missingTsJson, now, staleWindow);
        Assert.Equal(AgentHealthKind.Stale, missingTs.HealthKind);
        Assert.Equal(AgentRunState.Unknown, missingTs.RunState);

        // Malformed JSON and oversized payload fail gracefully
        AgentStatusEntry malformed = AgentStatusJsonParser.ParseUntrustedJson("src-3", AgentSourceKind.AuthorizedFile, "bad.json", "{bad"u8, now, staleWindow);
        Assert.Equal(AgentHealthKind.Malformed, malformed.HealthKind);

        byte[] huge = new byte[AgentStatusJsonParser.MaxPayloadBytes + 1];
        Array.Fill(huge, (byte)'a');
        AgentStatusEntry oversized = AgentStatusJsonParser.ParseUntrustedJson("src-4", AgentSourceKind.AuthorizedFile, "huge.json", huge, now, staleWindow);
        Assert.Equal(AgentHealthKind.Malformed, oversized.HealthKind);
    }

    [Fact]
    public void WebDestinationValidatorAllowsOnlyHttpAndHttpsAndRejectsUnsafeSchemes()
    {
        Assert.True(WebDestinationValidator.TryValidateWebUrl("https://chatgpt.com", out string cleanHttps, out _));
        Assert.StartsWith("https://chatgpt.com", cleanHttps, StringComparison.Ordinal);

        Assert.True(WebDestinationValidator.TryValidateWebUrl("http://localhost:8080/dashboard", out _, out _));

        Assert.False(WebDestinationValidator.TryValidateWebUrl("javascript:alert(1)", out _, out string? errJs));
        Assert.Contains("Blocked unsupported URL scheme", errJs, StringComparison.Ordinal);

        Assert.False(WebDestinationValidator.TryValidateWebUrl("file:///C:/Windows/System32/cmd.exe", out _, out _));
        Assert.False(WebDestinationValidator.TryValidateWebUrl("ms-msdt:/id", out _, out _));
        Assert.False(WebDestinationValidator.TryValidateWebUrl("not a url", out _, out _));
    }
}
