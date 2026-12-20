using System.IO.Compression;
using ISLA.Core.Diagnostics;
using ISLA.Core.Settings;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class DiagnosticsExporterTests
{
    [Fact]
    public async Task ExportPrivacySafeBundleAsyncRedactsSecretsAndExcludesDatabaseBlobs()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-diag-{Guid.NewGuid():N}");
        try
        {
            AppPaths paths = new(tempRoot);
            paths.EnsureDirectoriesExist();

            string sensitiveDbSentinel = "CLIPBOARD-SECRET-TEXT-98765";
            await File.WriteAllTextAsync(paths.DatabasePath, sensitiveDbSentinel);
            await File.WriteAllTextAsync(Path.Combine(paths.DataDirectory, "companion-tls.pfx.dpapi"), "DPAPI-PRIVATE-KEY-BLOB");

            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string logFile = Path.Combine(paths.LogsDirectory, "isla-20261220.jsonl");
            await File.WriteAllTextAsync(
                logFile,
                $"Authorization: Bearer super_secret_token_abc\napi_key=live_999888\nhttps://alice:hunter2@example.com/hook\npath={profile}\\secret-folder\n");

            string zipPath = Path.Combine(tempRoot, "out", "isla-diagnostics.zip");
            IslandShellSettings settings = IslandShellSettings.CreateDefault() with
            {
                SizePreset = IslandSizePreset.Large,
                UpdateChannel = UpdateChannel.Beta,
            };

            DiagnosticsExportSummary summary = await DiagnosticsExporter.ExportPrivacySafeBundleAsync(
                paths,
                new AppInfo("ISLA", "1.0.0", AppInfo.DefaultRepositorySlug, AppInfo.DefaultUpgradeCode),
                settings,
                zipPath,
                migrations: [new SchemaMigrationSummary(1, "001_create_app_settings", "2026-12-20T00:00:00Z")]);

            Assert.True(File.Exists(summary.ArchivePath));
            Assert.Equal(1, summary.RedactedLogFilesCount);
            Assert.Equal(1, summary.SchemaMigrationCount);

            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            List<string> entryNames = [.. archive.Entries.Select(e => e.FullName)];
            Assert.Contains("manifest.json", entryNames);
            Assert.Contains("settings-redacted.json", entryNames);
            Assert.Contains("database-migrations.json", entryNames);
            Assert.Contains("logs/isla-20261220.jsonl", entryNames);
            Assert.DoesNotContain(entryNames, n => n.Contains("isla.db", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase));

            using StreamReader logReader = new(archive.GetEntry("logs/isla-20261220.jsonl")!.Open());
            string exportedLog = await logReader.ReadToEndAsync();
            Assert.DoesNotContain("super_secret_token_abc", exportedLog, StringComparison.Ordinal);
            Assert.DoesNotContain("live_999888", exportedLog, StringComparison.Ordinal);
            Assert.DoesNotContain("hunter2", exportedLog, StringComparison.Ordinal);
            Assert.Contains("[REDACTED]", exportedLog, StringComparison.Ordinal);
            if (!string.IsNullOrWhiteSpace(profile))
            {
                Assert.DoesNotContain(profile, exportedLog, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("%USERPROFILE%", exportedLog, StringComparison.Ordinal);
            }

            using StreamReader settingsReader = new(archive.GetEntry("settings-redacted.json")!.Open());
            string exportedSettings = await settingsReader.ReadToEndAsync();
            Assert.Contains("\"UpdateChannel\":\"Beta\"", exportedSettings, StringComparison.Ordinal);
            Assert.DoesNotContain(sensitiveDbSentinel, exportedSettings, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
