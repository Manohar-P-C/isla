using System.Text.Json;
using ISLA.Core.Diagnostics;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class JsonLinesFileLoggerTests
{
    [Fact]
    public void LoggerWritesRedactedJsonLinesAndPrunesOldLogs()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-logs-{Guid.NewGuid():N}");
        try
        {
            AppPaths paths = new(tempRoot);
            paths.EnsureDirectoriesExist();

            File.WriteAllText(Path.Combine(paths.LogsDirectory, "isla-20260101.jsonl"), "{}\n");
            File.WriteAllText(Path.Combine(paths.LogsDirectory, "isla-20260102.jsonl"), "{}\n");

            FakeTimeProvider fakeTime = new(new DateTimeOffset(2026, 12, 14, 15, 0, 0, TimeSpan.Zero));
            using JsonLinesFileLoggerProvider provider = new(paths, maxRetainedFiles: 2, timeProvider: fakeTime);
            ILogger logger = provider.CreateLogger("ISLA.Test");

            logger.Log(
                LogLevel.Information,
                new EventId(1, "Sync"),
                "Sync completed with token=topsecret99",
                exception: null,
                static (state, _) => state);

            string[] files = Directory.GetFiles(paths.LogsDirectory, "isla-*.jsonl");
            Assert.Equal(2, files.Length);

            string todayFile = Path.Combine(paths.LogsDirectory, "isla-20261214.jsonl");
            Assert.True(File.Exists(todayFile));

            string line = File.ReadLines(todayFile).Single();
            using JsonDocument doc = JsonDocument.Parse(line);
            string msg = doc.RootElement.GetProperty("Message").GetString()!;
            Assert.DoesNotContain("topsecret99", msg, StringComparison.Ordinal);
            Assert.Contains("token=[REDACTED]", msg, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
