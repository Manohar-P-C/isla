using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ISLA.Core.Diagnostics;

/// <summary>
/// Writes privacy-redacted structured JSON Lines diagnostic logs to per-day files.
/// </summary>
[ProviderAlias("IslaJsonFile")]
public sealed class JsonLinesFileLoggerProvider : ILoggerProvider
{
    private readonly string _logsDirectory;
    private readonly int _maxRetainedFiles;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _writeLock = new();
    private bool _disposed;

    public JsonLinesFileLoggerProvider(
        AppPaths paths,
        int maxRetainedFiles = 14,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetainedFiles, 1);

        _logsDirectory = paths.LogsDirectory;
        _maxRetainedFiles = maxRetainedFiles;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public ILogger CreateLogger(string categoryName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryName);
        return new JsonLinesFileLogger(this, categoryName);
    }

    public void Dispose()
    {
        _disposed = true;
    }

    internal void WriteEntry(
        string category,
        LogLevel logLevel,
        EventId eventId,
        string message,
        Exception? exception)
    {
        if (_disposed || logLevel == LogLevel.None)
        {
            return;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        string fileName = $"isla-{now:yyyyMMdd}.jsonl";
        string targetPath = Path.Combine(_logsDirectory, fileName);

        var payload = new LogLineRecord(
            TimestampUtc: now.ToString("O", CultureInfo.InvariantCulture),
            Level: logLevel.ToString(),
            Category: category,
            EventId: eventId.Id,
            Message: PrivacySafeLogRedactor.Redact(message),
            ExceptionType: exception?.GetType().FullName,
            ExceptionMessage: exception is null ? null : PrivacySafeLogRedactor.Redact(exception.Message));

        string jsonLine = JsonSerializer.Serialize(payload, LogJsonContext.Default.LogLineRecord);

        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(_logsDirectory);
                File.AppendAllText(targetPath, jsonLine + Environment.NewLine);
                PruneOldLogFiles();
            }
            catch (IOException)
            {
                // Diagnostic logging must never crash the application.
            }
            catch (UnauthorizedAccessException)
            {
                // Diagnostic logging must never crash the application.
            }
        }
    }

    private void PruneOldLogFiles()
    {
        string[] files = Directory.GetFiles(_logsDirectory, "isla-*.jsonl");
        if (files.Length <= _maxRetainedFiles)
        {
            return;
        }

        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        int toDelete = files.Length - _maxRetainedFiles;
        for (int i = 0; i < toDelete; i++)
        {
            try
            {
                File.Delete(files[i]);
            }
            catch (IOException)
            {
                // Ignore files held open externally.
            }
            catch (UnauthorizedAccessException)
            {
                // Ignore protected log files.
            }
        }
    }

    private sealed class JsonLinesFileLogger(JsonLinesFileLoggerProvider provider, string categoryName) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            ArgumentNullException.ThrowIfNull(formatter);
            string message = formatter(state, exception);
            provider.WriteEntry(categoryName, logLevel, eventId, message, exception);
        }
    }
}

internal sealed record LogLineRecord(
    string TimestampUtc,
    string Level,
    string Category,
    int EventId,
    string Message,
    string? ExceptionType,
    string? ExceptionMessage);

[System.Text.Json.Serialization.JsonSerializable(typeof(LogLineRecord))]
[System.Text.Json.Serialization.JsonSourceGenerationOptions(
    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
internal partial class LogJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
