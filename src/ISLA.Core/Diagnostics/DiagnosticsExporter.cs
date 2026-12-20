using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ISLA.Core.Settings;

namespace ISLA.Core.Diagnostics;

/// <summary>
/// Summary row read from the SQLite <c>schema_migrations</c> table without touching user tables.
/// </summary>
public sealed record SchemaMigrationSummary(int Version, string Name, string AppliedUtc);

/// <summary>
/// Result metadata returned after generating a privacy-safe diagnostic archive.
/// </summary>
public sealed record DiagnosticsExportSummary(
    string ArchivePath,
    int RedactedLogFilesCount,
    int SchemaMigrationCount,
    DateTimeOffset ExportedUtc);

/// <summary>
/// Exports a privacy-redacted ZIP archive containing logs, schema migration state, and sanitized settings
/// while intentionally excluding SQLite user tables, clipboard history, DPAPI secrets, and companion certificates.
/// </summary>
public static class DiagnosticsExporter
{
    private const int MaxLogFiles = 10;
    private const long MaxBytesPerLogFile = 2 * 1024 * 1024;

    public static async Task<DiagnosticsExportSummary> ExportPrivacySafeBundleAsync(
        AppPaths paths,
        AppInfo appInfo,
        IslandShellSettings settings,
        string outputZipPath,
        IReadOnlyList<SchemaMigrationSummary>? migrations = null,
        string? windowsEnvironmentSummary = null,
        DateTimeOffset? exportedUtc = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(appInfo);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputZipPath);

        DateTimeOffset timestamp = exportedUtc ?? DateTimeOffset.UtcNow;
        IReadOnlyList<SchemaMigrationSummary> migrationList = migrations ?? [];
        string? parentDir = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        string tempPath = $"{outputZipPath}.part";
        TryDeleteFile(tempPath);

        int logFilesExported = 0;
        try
        {
            using (FileStream zipStream = new(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (ZipArchive archive = new(zipStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                DiagnosticsManifest manifest = new(
                    appInfo.ProductName,
                    appInfo.VersionText,
                    appInfo.UpgradeCode,
                    timestamp.ToString("O"),
                    RuntimeInformation.OSDescription,
                    RuntimeInformation.OSArchitecture.ToString(),
                    RuntimeInformation.FrameworkDescription,
                    string.IsNullOrWhiteSpace(windowsEnvironmentSummary) ? "Unspecified" : PrivacySafeLogRedactor.Redact(windowsEnvironmentSummary),
                    "Sensitive content excluded by default: raw SQLite databases (clipboard history, file shelf, notifications), DPAPI secrets, webhook tokens, and phone TLS certificates are never exported. All log lines and paths are passed through PrivacySafeLogRedactor.");

                await WriteTextEntryAsync(
                    archive,
                    "manifest.json",
                    JsonSerializer.Serialize(manifest, DiagnosticsJsonContext.Default.DiagnosticsManifest),
                    cancellationToken).ConfigureAwait(false);

                string settingsRaw = JsonSerializer.Serialize(settings, SettingsJsonContext.Default.IslandShellSettings);
                await WriteTextEntryAsync(
                    archive,
                    "settings-redacted.json",
                    PrivacySafeLogRedactor.Redact(settingsRaw),
                    cancellationToken).ConfigureAwait(false);

                await WriteTextEntryAsync(
                    archive,
                    "database-migrations.json",
                    JsonSerializer.Serialize([.. migrationList], DiagnosticsJsonContext.Default.SchemaMigrationSummaryArray),
                    cancellationToken).ConfigureAwait(false);

                if (Directory.Exists(paths.LogsDirectory))
                {
                    IEnumerable<FileInfo> logFiles = new DirectoryInfo(paths.LogsDirectory)
                        .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                        .Where(f => f.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase)
                            || f.Extension.Equals(".jsonl", StringComparison.OrdinalIgnoreCase)
                            || f.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .Take(MaxLogFiles);

                    foreach (FileInfo file in logFiles)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string redactedLog = await ReadAndRedactLogFileAsync(file.FullName, cancellationToken).ConfigureAwait(false);
                        await WriteTextEntryAsync(archive, $"logs/{file.Name}", redactedLog, cancellationToken).ConfigureAwait(false);
                        logFilesExported++;
                    }
                }
            }

            File.Move(tempPath, outputZipPath, overwrite: true);
            return new DiagnosticsExportSummary(outputZipPath, logFilesExported, migrationList.Count, timestamp);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static async Task<string> ReadAndRedactLogFileAsync(string filePath, CancellationToken cancellationToken)
    {
        await using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxBytesPerLogFile)
        {
            _ = stream.Seek(-MaxBytesPerLogFile, SeekOrigin.End);
        }

        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        StringBuilder sb = new();
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is string line)
        {
            _ = sb.AppendLine(PrivacySafeLogRedactor.Redact(line));
        }

        return sb.ToString();
    }

    private static async Task WriteTextEntryAsync(
        ZipArchive archive,
        string entryName,
        string content,
        CancellationToken cancellationToken)
    {
        ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        await using Stream stream = entry.Open();
        byte[] utf8 = Encoding.UTF8.GetBytes(content);
        await stream.WriteAsync(utf8, cancellationToken).ConfigureAwait(false);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed record DiagnosticsManifest(
    string ProductName,
    string Version,
    string UpgradeCode,
    string ExportedUtc,
    string OsDescription,
    string Architecture,
    string Framework,
    string DisplayAndSystemSummary,
    string PrivacyNotice);

[JsonSerializable(typeof(DiagnosticsManifest))]
[JsonSerializable(typeof(SchemaMigrationSummary[]))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal sealed partial class DiagnosticsJsonContext : JsonSerializerContext;
