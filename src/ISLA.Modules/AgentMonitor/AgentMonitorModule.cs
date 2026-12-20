using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ISLA.Core;
using ISLA.Core.Modules;
using ISLA.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace ISLA.Modules.AgentMonitor;

/// <summary>
/// ISLA AI-Agent Monitor displaying only verifiable, user-authorized status sources
/// (drop folder, explicitly registered JSON files, loopback Bearer-token webhook, and opt-in process hints).
/// Degrades missing, malformed, and stale data honestly without claiming unverified activity.
/// </summary>
public sealed partial class AgentMonitorModule : IIslaModule, IDisposable
{
    public const string ModuleId = "isla.agentmonitor";

    public const string RefreshActionId = "refresh";
    public const string ToggleWebhookActionId = "toggle-webhook";
    public const string ToggleProcessHintsActionId = "toggle-process-hints";
    public const string WriteSampleActionId = "write-sample";

    public const string AddFilePrefix = "add-file:";
    public const string AddProcessPrefix = "add-process:";
    public const string RemoveSourcePrefix = "remove-source:";
    public const string StaleThresholdPrefix = "stale:";

    private readonly IAgentMonitorStore _store;
    private readonly ISecretProtector _protector;
    private readonly IAppLauncherService _launcher;
    private readonly AppPaths _paths;
    private readonly TimeProvider _timeProvider;
    private readonly string _agentsDropDir;
    private readonly string _webhookTokenPath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly Dictionary<string, AgentSourceConfigItem> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentStatusEntry> _webhookEntries = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notifiedCompletions = new(StringComparer.Ordinal);

    private IModuleContext? _context;
    private AgentMonitorSettingsModel _settings = new AgentMonitorSettingsModel().Normalize();
    private string? _webhookToken;
    private LocalAgentWebhookServer? _webhookServer;
    private FileSystemWatcher? _watcher;
    private List<AgentStatusEntry> _entries = [];
    private string? _statusMessage;
    private ModulePresentationSnapshot _snapshot;
    private bool _disposed;

    [ActivatorUtilitiesConstructor]
    public AgentMonitorModule(
        IAgentMonitorStore store,
        ISecretProtector protector,
        IAppLauncherService launcher,
        AppPaths? appPaths = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(launcher);

        _store = store;
        _protector = protector;
        _launcher = launcher;
        _paths = appPaths ?? new AppPaths();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _agentsDropDir = Path.Combine(_paths.DataDirectory, "agents");
        _webhookTokenPath = Path.Combine(_paths.DataDirectory, "agent-webhook-token.dpapi");

        Descriptor = new ModuleDescriptor(
            Id: ModuleId,
            DisplayName: "Agents",
            Description: "Monitors authorized local agent JSON files, loopback webhook reports, and opt-in process hints.",
            Glyph: "Agents",
            DefaultOrder: 90,
            EnabledByDefault: true);

        _snapshot = BuildSnapshot();
    }

    public ModuleDescriptor Descriptor { get; }

    public string AgentsDropDirectory => _agentsDropDir;

    internal int ActiveWebhookPort => _webhookServer?.ListenPort ?? 0;

    internal bool IsWebhookRunning => _webhookServer?.IsRunning ?? false;

    internal string? CurrentWebhookToken => _webhookToken;

    public async Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _context = context;
            _paths.EnsureDirectoriesExist();
            Directory.CreateDirectory(_agentsDropDir);

            ModuleSettingsRecord rec = await context.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
            _settings = AgentMonitorSettingsModel.Parse(rec.SettingsJson);

            _sources.Clear();
            foreach (AgentSourceConfigItem item in await _store.LoadSourcesAsync(cancellationToken).ConfigureAwait(false))
            {
                _sources[item.SourceId] = item;
            }

            StartDropFolderWatcherLocked();

            if (_settings.IsWebhookEnabled)
            {
                await StartWebhookLockedAsync(cancellationToken).ConfigureAwait(false);
            }

            await EvaluateAllSourcesLockedAsync(emitNotifications: false, cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EvaluateAllSourcesLockedAsync(emitNotifications: true, cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task DeactivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task HandleActionAsync(string actionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.Equals(actionId, RefreshActionId, StringComparison.OrdinalIgnoreCase))
            {
                _statusMessage = null;
                await EvaluateAllSourcesLockedAsync(emitNotifications: true, cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, ToggleWebhookActionId, StringComparison.OrdinalIgnoreCase))
            {
                bool next = !_settings.IsWebhookEnabled;
                _settings = (_settings with { IsWebhookEnabled = next }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);

                if (next)
                {
                    await StartWebhookLockedAsync(cancellationToken).ConfigureAwait(false);
                    _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Loopback script webhook listening on 127.0.0.1:{ActiveWebhookPort}.");
                }
                else
                {
                    if (_webhookServer is not null)
                    {
                        await _webhookServer.StopAsync().ConfigureAwait(false);
                    }

                    _statusMessage = "Loopback script webhook stopped.";
                }

                await EvaluateAllSourcesLockedAsync(emitNotifications: false, cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, ToggleProcessHintsActionId, StringComparison.OrdinalIgnoreCase))
            {
                _settings = (_settings with { EnableProcessHints = !_settings.EnableProcessHints }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                _statusMessage = _settings.EnableProcessHints
                    ? "Opt-in local process presence hints enabled."
                    : "Local process presence hints disabled.";
                await EvaluateAllSourcesLockedAsync(emitNotifications: false, cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, WriteSampleActionId, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(_agentsDropDir);
                string samplePath = Path.Combine(_agentsDropDir, "sample-build-agent.json");
                string sampleJson = string.Create(
                    CultureInfo.InvariantCulture,
                    $$"""
                    {
                      "agent": "ISLA Demo Agent",
                      "state": "completed",
                      "summary": "Verified build & unit tests completed cleanly.",
                      "updatedUtc": "{{_timeProvider.GetUtcNow():O}}"
                    }
                    """);
                await File.WriteAllTextAsync(samplePath, sampleJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
                _statusMessage = "Wrote verified sample status to agents/sample-build-agent.json.";
                await EvaluateAllSourcesLockedAsync(emitNotifications: true, cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(AddFilePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string rawPath = actionId[AddFilePrefix.Length..].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(rawPath))
                {
                    string fullPath = Path.GetFullPath(rawPath);
                    string label = Path.GetFileName(fullPath);
                    string sourceId = "file-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant())))[..12].ToLowerInvariant();
                    AgentSourceConfigItem item = new(sourceId, label, fullPath, AgentSourceKind.AuthorizedFile, true);
                    _sources[sourceId] = item;
                    await _store.SaveSourceAsync(item, cancellationToken).ConfigureAwait(false);
                    _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Authorized status file '{label}'.");
                    await EvaluateAllSourcesLockedAsync(emitNotifications: true, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(AddProcessPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string rawStem = Path.GetFileNameWithoutExtension(actionId[AddProcessPrefix.Length..].Trim());
                if (!string.IsNullOrWhiteSpace(rawStem))
                {
                    string sourceId = $"proc-{rawStem.ToLowerInvariant()}";
                    AgentSourceConfigItem item = new(sourceId, rawStem, rawStem, AgentSourceKind.ProcessHint, true);
                    _sources[sourceId] = item;
                    await _store.SaveSourceAsync(item, cancellationToken).ConfigureAwait(false);
                    _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Added opt-in process hint '{rawStem}'.");
                    await EvaluateAllSourcesLockedAsync(emitNotifications: false, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(RemoveSourcePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[RemoveSourcePrefix.Length..].Trim();
                if (_sources.Remove(id))
                {
                    await _store.DeleteSourceAsync(id, cancellationToken).ConfigureAwait(false);
                    _statusMessage = "Removed authorized source.";
                    await EvaluateAllSourcesLockedAsync(emitNotifications: false, cancellationToken).ConfigureAwait(false);
                }
                else if (_webhookEntries.Remove(id))
                {
                    await EvaluateAllSourcesLockedAsync(emitNotifications: false, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(StaleThresholdPrefix, StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(actionId[StaleThresholdPrefix.Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int secs))
            {
                _settings = (_settings with { StaleThresholdSeconds = secs }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                await EvaluateAllSourcesLockedAsync(emitNotifications: false, cancellationToken).ConfigureAwait(false);
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public ModulePresentationSnapshot GetSnapshot() => _snapshot;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watcher?.Dispose();
        _watcher = null;

        if (_webhookServer is not null)
        {
            try
            {
                _webhookServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            catch
            {
            }

            _webhookServer = null;
        }

        _gate.Dispose();
    }

    private async Task<AgentStatusEntry> HandleWebhookPayloadAsync(byte[] utf8Body, DateTimeOffset nowUtc)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            TimeSpan threshold = TimeSpan.FromSeconds(_settings.StaleThresholdSeconds);
            AgentStatusEntry parsed = AgentStatusJsonParser.ParseUntrustedJson(
                "webhook-pending",
                AgentSourceKind.LocalWebhook,
                "127.0.0.1 Webhook",
                utf8Body,
                nowUtc,
                threshold,
                fallbackTimestampUtc: nowUtc);

            if (parsed.HealthKind == AgentHealthKind.Malformed)
            {
                return parsed;
            }

            string key = "webhook:" + parsed.AgentName.ToLowerInvariant();
            AgentStatusEntry finalEntry = parsed with { SourceId = key };
            _webhookEntries[key] = finalEntry;

            await EvaluateAllSourcesLockedAsync(emitNotifications: true, CancellationToken.None).ConfigureAwait(false);
            PublishSnapshotLocked();
            return finalEntry;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EvaluateAllSourcesLockedAsync(bool emitNotifications, CancellationToken cancellationToken)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        TimeSpan staleThreshold = TimeSpan.FromSeconds(_settings.StaleThresholdSeconds);
        List<AgentStatusEntry> results = [];

        // 1. Dedicated ISLA drop directory (%LocalAppData%\ISLA\agents\*.json)
        if (Directory.Exists(_agentsDropDir))
        {
            string[] files = Directory.GetFiles(_agentsDropDir, "*.json", SearchOption.TopDirectoryOnly)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .ToArray();

            foreach (string file in files)
            {
                results.Add(await ReadAuthorizedFileEntryAsync(
                    $"drop:{Path.GetFileName(file)}",
                    AgentSourceKind.DropDirectory,
                    Path.GetFileName(file),
                    file,
                    nowUtc,
                    staleThreshold,
                    cancellationToken).ConfigureAwait(false));
            }
        }

        // 2. Explicitly user-authorized external .json files
        foreach (AgentSourceConfigItem source in _sources.Values.Where(s => s.Kind == AgentSourceKind.AuthorizedFile && s.IsEnabled))
        {
            results.Add(await ReadAuthorizedFileEntryAsync(
                source.SourceId,
                AgentSourceKind.AuthorizedFile,
                source.Label,
                source.TargetPathOrStem,
                nowUtc,
                staleThreshold,
                cancellationToken).ConfigureAwait(false));
        }

        // 3. Re-evaluate freshness on received loopback webhook events
        foreach (KeyValuePair<string, AgentStatusEntry> kvp in _webhookEntries.ToList())
        {
            AgentStatusEntry e = kvp.Value;
            if (e.UpdatedUtc.HasValue)
            {
                TimeSpan age = nowUtc - e.UpdatedUtc.Value;
                bool isStale = age > staleThreshold;
                AgentRunState effectiveState = isStale && e.RunState == AgentRunState.Running ? AgentRunState.Unknown : e.RunState;
                string freshness = isStale
                    ? string.Create(CultureInfo.InvariantCulture, $"Stale ({Math.Max(1, (int)age.TotalMinutes)}m ago)")
                    : age.TotalSeconds < 45 ? "Just now" : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)age.TotalMinutes)}m ago");
                AgentStatusEntry refreshed = e with
                {
                    HealthKind = isStale ? AgentHealthKind.Stale : AgentHealthKind.Live,
                    RunState = effectiveState,
                    FreshnessText = freshness,
                };
                _webhookEntries[kvp.Key] = refreshed;
                results.Add(refreshed);
            }
            else
            {
                results.Add(e);
            }
        }

        // 4. Opt-in local process presence hints (OFF by default; never claims task progress)
        if (_settings.EnableProcessHints)
        {
            List<string> stems = [.. _sources.Values
                .Where(s => s.Kind == AgentSourceKind.ProcessHint && s.IsEnabled)
                .Select(s => s.TargetPathOrStem)];

            if (stems.Count == 0)
            {
                stems.AddRange(["claude", "codex", "gemini", "copilot"]);
            }

            IReadOnlyList<string> running = _launcher.QueryRunningProcessStems(stems);
            foreach (string procStem in running)
            {
                results.Add(new AgentStatusEntry(
                    SourceId: $"proc:{procStem.ToLowerInvariant()}",
                    AgentName: procStem,
                    SourceKind: AgentSourceKind.ProcessHint,
                    SourceLabel: "Local Process Hint",
                    RunState: AgentRunState.Unknown,
                    HealthKind: AgentHealthKind.PresenceOnly,
                    Summary: "Process detected (presence only — configure JSON or webhook for task state).",
                    DetailUrl: null,
                    UpdatedUtc: nowUtc,
                    FreshnessText: "Process Active",
                    ErrorDetail: null));
            }
        }

        _entries = [.. results
            .OrderByDescending(e => e.HealthKind == AgentHealthKind.Live)
            .ThenByDescending(e => e.UpdatedUtc ?? DateTimeOffset.MinValue)];

        if (emitNotifications && _context is not null)
        {
            foreach (AgentStatusEntry entry in _entries)
            {
                if (entry.HealthKind == AgentHealthKind.Live &&
                    entry.RunState is AgentRunState.Completed or AgentRunState.Error)
                {
                    string dedupKey = $"{entry.SourceId}|{entry.RunState}|{entry.UpdatedUtc?.ToUnixTimeSeconds() ?? 0}";
                    if (_notifiedCompletions.Add(dedupKey))
                    {
                        await _context.EventBus.PublishAsync(
                            new AppNotificationEvent(
                                ModuleId,
                                entry.SourceLabel,
                                string.Create(CultureInfo.InvariantCulture, $"{entry.AgentName}: {entry.RunState}"),
                                entry.Summary,
                                Category: "Agents",
                                ExternalId: dedupKey),
                            cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
    }

    private static async Task<AgentStatusEntry> ReadAuthorizedFileEntryAsync(
        string sourceId,
        AgentSourceKind kind,
        string label,
        string filePath,
        DateTimeOffset nowUtc,
        TimeSpan staleThreshold,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return new AgentStatusEntry(
                    sourceId,
                    label,
                    kind,
                    label,
                    AgentRunState.Unknown,
                    AgentHealthKind.Missing,
                    "Authorized file not found on disk.",
                    null,
                    null,
                    "Missing",
                    filePath);
            }

            FileInfo fi = new(filePath);
            if (fi.Length > AgentStatusJsonParser.MaxPayloadBytes)
            {
                return AgentStatusJsonParser.CreateMalformed(sourceId, kind, label, "File exceeds 64 KB limit.");
            }

            byte[] bytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
            return AgentStatusJsonParser.ParseUntrustedJson(
                sourceId,
                kind,
                label,
                bytes,
                nowUtc,
                staleThreshold,
                fallbackTimestampUtc: null); // Requires explicit timestamp for strict freshness attribution
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return AgentStatusJsonParser.CreateMalformed(sourceId, kind, label, ex.Message);
        }
    }

    private void StartDropFolderWatcherLocked()
    {
        if (_watcher is not null)
        {
            return;
        }

        try
        {
            _watcher = new FileSystemWatcher(_agentsDropDir, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _watcher.Created += OnWatcherEvent;
            _watcher.Changed += OnWatcherEvent;
            _watcher.Deleted += OnWatcherEvent;
            _watcher.Renamed += OnWatcherEvent;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void OnWatcherEvent(object sender, FileSystemEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(120).ConfigureAwait(false);
            if (_disposed)
            {
                return;
            }

            try
            {
                await _gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    await EvaluateAllSourcesLockedAsync(emitNotifications: true, CancellationToken.None).ConfigureAwait(false);
                    PublishSnapshotLocked();
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (ObjectDisposedException)
            {
            }
        });
    }

    private async Task StartWebhookLockedAsync(CancellationToken cancellationToken)
    {
        _webhookToken ??= LoadOrCreateWebhookToken();
        if (_webhookServer is null)
        {
            _webhookServer = new LocalAgentWebhookServer(
                _webhookToken,
                HandleWebhookPayloadAsync,
                _timeProvider,
                _context?.Logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        }

        if (!_webhookServer.IsRunning)
        {
            await _webhookServer.StartAsync(_settings.WebhookPort, cancellationToken).ConfigureAwait(false);
        }
    }

    private string LoadOrCreateWebhookToken()
    {
        try
        {
            if (File.Exists(_webhookTokenPath))
            {
                byte[] dpapi = File.ReadAllBytes(_webhookTokenPath);
                byte[] plain = _protector.Unprotect(dpapi, "agent-webhook-token");
                string existing = Encoding.UTF8.GetString(plain);
                if (!string.IsNullOrWhiteSpace(existing))
                {
                    return existing;
                }
            }
        }
        catch
        {
        }

        string generated = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_webhookTokenPath)!);
            byte[] protectedBytes = _protector.Protect(Encoding.UTF8.GetBytes(generated), "agent-webhook-token");
            File.WriteAllBytes(_webhookTokenPath, protectedBytes);
        }
        catch
        {
        }

        return generated;
    }

    private async Task SaveSettingsLockedAsync(CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            await _context.SaveSettingsJsonAsync(_settings.ToJson(), cancellationToken).ConfigureAwait(false);
        }
    }

    private void PublishSnapshotLocked()
    {
        _snapshot = BuildSnapshot();
        _context?.PublishState(_snapshot);
    }

    private ModulePresentationSnapshot BuildSnapshot()
    {
        AgentMonitorViewPayload payload = new(
            Sources: [.. _sources.Values.OrderBy(s => s.Label, StringComparer.OrdinalIgnoreCase)],
            Entries: _entries,
            IsWebhookEnabled: _settings.IsWebhookEnabled,
            WebhookEndpoint: _webhookServer?.IsRunning == true ? _webhookServer.EndpointUrl : null,
            WebhookToken: _settings.IsWebhookEnabled ? _webhookToken : null,
            EnableProcessHints: _settings.EnableProcessHints,
            StaleThresholdSeconds: _settings.StaleThresholdSeconds,
            StatusMessage: _statusMessage);

        int liveCount = _entries.Count(e => e.HealthKind == AgentHealthKind.Live && e.RunState == AgentRunState.Running);
        int doneOrErr = _entries.Count(e => e.HealthKind == AgentHealthKind.Live && e.RunState is AgentRunState.Completed or AgentRunState.Error);

        string compactLabel = liveCount > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Agents ({liveCount})")
            : doneOrErr > 0 ? string.Create(CultureInfo.InvariantCulture, $"Agents · {doneOrErr}") : "Agents";

        if (_entries.Count == 0)
        {
            return ModulePresentationSnapshot.CreateEmpty(
                ModuleId,
                Descriptor.DisplayName,
                "No authorized agent updates yet",
                "Drop JSON files in ISLA\\agents, enable loopback webhook, or click Sample.",
                actionId: WriteSampleActionId,
                actionLabel: "Write Sample") with
            {
                CompactText = compactLabel,
                DetailModel = payload,
            };
        }

        AgentStatusEntry top = _entries[0];
        return ModulePresentationSnapshot.CreateReady(
            ModuleId,
            Descriptor.DisplayName,
            compactLabel,
            string.Create(CultureInfo.InvariantCulture, $"{top.AgentName} · {top.RunState}"),
            string.Create(CultureInfo.InvariantCulture, $"{top.SourceLabel} · {top.FreshnessText}"),
            primaryActionId: RefreshActionId,
            primaryActionLabel: "Refresh",
            secondaryActionId: WriteSampleActionId,
            secondaryActionLabel: "Write Sample") with
        {
            DetailModel = payload,
        };
    }
}
