using System.Globalization;
using ISLA.Core.Modules;
using ISLA.Windows;
using Microsoft.Extensions.Logging;

namespace ISLA.Modules.Clipboard;

/// <summary>
/// Consent-gated Clipboard history module supporting text, links, and images with SQLite persistence,
/// pinning, search, retention bounds, sensitive app exclusion, and self-copy loop prevention.
/// </summary>
public sealed partial class ClipboardModule : IIslaModule, IDisposable
{
    public const string ModuleId = "isla.clipboard";
    public const string GrantConsentActionId = "grant-consent";
    public const string RevokeConsentActionId = "revoke-consent";
    public const string RefreshActionId = "refresh";
    public const string ClearUnpinnedActionId = "clear-unpinned";
    public const string ClearAllActionId = "clear-all";

    public const string SearchActionPrefix = "search:";
    public const string CopyActionPrefix = "copy:";
    public const string PinActionPrefix = "pin:";
    public const string DeleteActionPrefix = "delete:";
    public const string SetRetentionHoursPrefix = "set-retention:";
    public const string SetMaxItemsPrefix = "set-max-items:";
    public const string AddExcludedAppPrefix = "add-excluded-app:";
    public const string RemoveExcludedAppPrefix = "remove-excluded-app:";

    private static readonly TimeSpan SelfCopySuppressionWindow = TimeSpan.FromSeconds(5);

    private readonly IClipboardHistoryStore _store;
    private readonly IClipboardBackend _backend;
    private readonly IClipboardMonitorBridge _monitorBridge;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IModuleContext? _context;
    private ClipboardSettingsModel _settings = new ClipboardSettingsModel().Normalize();
    private List<ClipboardStoredItem> _items = [];
    private string _searchQuery = string.Empty;
    private string? _lastErrorMessage;
    private bool _lastErrorIsPermission;
    private string? _statusBanner;
    private string? _suppressedSelfCopyHash;
    private DateTimeOffset _suppressedSelfCopyUntilUtc;
    private ModulePresentationSnapshot _snapshot;
    private bool _disposed;

    public ClipboardModule(
        IClipboardHistoryStore store,
        IClipboardBackend backend,
        IClipboardMonitorBridge monitorBridge,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(monitorBridge);

        _store = store;
        _backend = backend;
        _monitorBridge = monitorBridge;
        _timeProvider = timeProvider ?? TimeProvider.System;

        Descriptor = new ModuleDescriptor(
            Id: ModuleId,
            DisplayName: "Clipboard",
            Description: "Consent-gated clipboard history with search, pinned items, retention limits, and excluded sensitive apps.",
            Glyph: "Clipboard",
            DefaultOrder: 20,
            EnabledByDefault: true);

        _snapshot = BuildSnapshot();
    }

    public ModuleDescriptor Descriptor { get; }

    public async Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _context = context;
            await _backend.InitializeAsync(cancellationToken).ConfigureAwait(false);

            ModuleSettingsRecord settingsRecord = await context.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
            _settings = ClipboardSettingsModel.Parse(settingsRecord.SettingsJson);

            _monitorBridge.ClipboardUpdated -= OnMonitorBridgeClipboardUpdated;
            _monitorBridge.ClipboardUpdated += OnMonitorBridgeClipboardUpdated;

            if (_settings.HasConsent)
            {
                _monitorBridge.EnableMonitoring();
                await ReloadAndPruneLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _monitorBridge.DisableMonitoring();
                _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
            }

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
            if (_settings.HasConsent)
            {
                await ReloadAndPruneLockedAsync(cancellationToken).ConfigureAwait(false);
            }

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

        if (actionId.StartsWith(SearchActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _searchQuery = actionId[SearchActionPrefix.Length..].Trim();
                PublishSnapshotLocked();
            }
            finally
            {
                _gate.Release();
            }

            return;
        }

        if (string.Equals(actionId, GrantConsentActionId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(actionId, "request-permission", StringComparison.OrdinalIgnoreCase))
        {
            await GrantConsentAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(actionId, RevokeConsentActionId, StringComparison.OrdinalIgnoreCase))
        {
            await RevokeConsentAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(actionId, RefreshActionId, StringComparison.OrdinalIgnoreCase))
        {
            await CaptureCurrentClipboardAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(actionId, ClearUnpinnedActionId, StringComparison.OrdinalIgnoreCase))
        {
            await ClearHistoryAsync(clearPinned: false, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(actionId, ClearAllActionId, StringComparison.OrdinalIgnoreCase))
        {
            await ClearHistoryAsync(clearPinned: true, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(CopyActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string id = actionId[CopyActionPrefix.Length..].Trim();
            await CopyItemToSystemClipboardAsync(id, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(PinActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string id = actionId[PinActionPrefix.Length..].Trim();
            await TogglePinAsync(id, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(DeleteActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string id = actionId[DeleteActionPrefix.Length..].Trim();
            await DeleteItemAsync(id, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(SetRetentionHoursPrefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(actionId[SetRetentionHoursPrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hours))
        {
            await UpdatePolicyAsync(settings => settings with { RetentionHours = hours }, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(SetMaxItemsPrefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(actionId[SetMaxItemsPrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxItems))
        {
            await UpdatePolicyAsync(settings => settings with { MaxItems = maxItems }, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(AddExcludedAppPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string? app = ClipboardContentHelper.NormalizeProcessName(actionId[AddExcludedAppPrefix.Length..]);
            if (!string.IsNullOrEmpty(app))
            {
                await UpdatePolicyAsync(settings => settings with
                {
                    ExcludedApps = [.. settings.ExcludedApps, app],
                }, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        if (actionId.StartsWith(RemoveExcludedAppPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string? app = ClipboardContentHelper.NormalizeProcessName(actionId[RemoveExcludedAppPrefix.Length..]);
            if (!string.IsNullOrEmpty(app))
            {
                await UpdatePolicyAsync(settings => settings with
                {
                    ExcludedApps = [.. settings.ExcludedApps.Where(existing => !string.Equals(existing, app, StringComparison.OrdinalIgnoreCase))],
                }, cancellationToken).ConfigureAwait(false);
            }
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
        _monitorBridge.ClipboardUpdated -= OnMonitorBridgeClipboardUpdated;
        _monitorBridge.DisableMonitoring();
        _gate.Dispose();
    }

    private async void OnMonitorBridgeClipboardUpdated(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await CaptureCurrentClipboardAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_context is not null)
            {
                LogClipboardCaptureFailed(_context.Logger, ex);
            }
        }
    }

    private async Task GrantConsentAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _settings = (_settings with { HasConsent = true }).Normalize();
            _lastErrorMessage = null;
            _lastErrorIsPermission = false;
            _statusBanner = "Clipboard history enabled.";
            if (_context is not null)
            {
                await _context.SaveSettingsJsonAsync(_settings.ToJson(), cancellationToken).ConfigureAwait(false);
                LogClipboardConsentChanged(_context.Logger, enabled: true);
            }

            _monitorBridge.EnableMonitoring();
            await ReloadAndPruneLockedAsync(cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }

        await CaptureCurrentClipboardAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RevokeConsentAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _settings = (_settings with { HasConsent = false }).Normalize();
            _lastErrorMessage = null;
            _lastErrorIsPermission = false;
            _statusBanner = null;
            _monitorBridge.DisableMonitoring();
            if (_context is not null)
            {
                await _context.SaveSettingsJsonAsync(_settings.ToJson(), cancellationToken).ConfigureAwait(false);
                LogClipboardConsentChanged(_context.Logger, enabled: false);
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CaptureCurrentClipboardAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_settings.HasConsent || _disposed)
            {
                PublishSnapshotLocked();
                return;
            }

            string? foregroundProcess = _monitorBridge.TryGetForegroundProcessName();
            string? normalizedApp = ClipboardContentHelper.NormalizeProcessName(foregroundProcess);
            if (!string.IsNullOrEmpty(normalizedApp) &&
                _settings.ExcludedApps.Any(excluded => string.Equals(excluded, normalizedApp, StringComparison.OrdinalIgnoreCase)))
            {
                if (_context is not null)
                {
                    LogExcludedClipboardSkipped(_context.Logger, normalizedApp);
                }

                return;
            }

            ClipboardReadOutcome outcome = await _backend.TryReadAsync(foregroundProcess, cancellationToken).ConfigureAwait(false);
            if (outcome.IsPermissionDenied)
            {
                _lastErrorIsPermission = true;
                _lastErrorMessage = outcome.ErrorMessage ?? "Windows denied access to clipboard contents.";
                PublishSnapshotLocked();
                return;
            }

            if (outcome.IsTemporarilyLocked)
            {
                // Transient clipboard contention should preserve existing history and settle on next update.
                return;
            }

            if (outcome.IsOversized)
            {
                _lastErrorIsPermission = false;
                _lastErrorMessage = null;
                _statusBanner = outcome.ErrorMessage;
                PublishSnapshotLocked();
                return;
            }

            if (!string.IsNullOrEmpty(outcome.ErrorMessage))
            {
                _lastErrorIsPermission = false;
                _lastErrorMessage = outcome.ErrorMessage;
                PublishSnapshotLocked();
                return;
            }

            _lastErrorMessage = null;
            _lastErrorIsPermission = false;
            _statusBanner = null;

            if (!outcome.HasContent || outcome.Data is null)
            {
                await ReloadAndPruneLockedAsync(cancellationToken).ConfigureAwait(false);
                PublishSnapshotLocked();
                return;
            }

            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            ClipboardCapturedData data = outcome.Data;
            if (_suppressedSelfCopyHash is not null &&
                nowUtc <= _suppressedSelfCopyUntilUtc &&
                string.Equals(data.ContentHash, _suppressedSelfCopyHash, StringComparison.Ordinal))
            {
                _suppressedSelfCopyHash = null;
                PublishSnapshotLocked();
                return;
            }

            ClipboardStoredItem? existingMatch = _items.FirstOrDefault(item =>
                string.Equals(item.ContentHash, data.ContentHash, StringComparison.Ordinal));

            ClipboardStoredItem itemToPersist = existingMatch is not null
                ? existingMatch with
                {
                    PreviewText = data.PreviewText,
                    FullText = data.FullText,
                    ImageBytes = data.ImageBytes,
                    ImageWidth = data.ImageWidth,
                    ImageHeight = data.ImageHeight,
                    SourceApp = data.SourceApp ?? existingMatch.SourceApp,
                    ByteSize = data.ByteSize,
                    CreatedUtc = nowUtc,
                }
                : new ClipboardStoredItem(
                    Id: Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
                    ContentKind: data.ContentKind,
                    PreviewText: data.PreviewText,
                    FullText: data.FullText,
                    ImageBytes: data.ImageBytes,
                    ImageWidth: data.ImageWidth,
                    ImageHeight: data.ImageHeight,
                    SourceApp: data.SourceApp,
                    ContentHash: data.ContentHash,
                    ByteSize: data.ByteSize,
                    IsPinned: false,
                    CreatedUtc: nowUtc);

            await _store.UpsertAsync(itemToPersist, cancellationToken).ConfigureAwait(false);
            await ReloadAndPruneLockedAsync(cancellationToken).ConfigureAwait(false);

            if (_context is not null)
            {
                LogClipboardCaptured(_context.Logger, itemToPersist.ContentKind, itemToPersist.ByteSize);
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CopyItemToSystemClipboardAsync(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ClipboardStoredItem? match = _items.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
            if (match is null)
            {
                return;
            }

            _suppressedSelfCopyHash = match.ContentHash;
            _suppressedSelfCopyUntilUtc = _timeProvider.GetUtcNow().Add(SelfCopySuppressionWindow);

            bool wrote;
            if (string.Equals(match.ContentKind, "Image", StringComparison.OrdinalIgnoreCase) &&
                match.ImageBytes is { Length: > 0 })
            {
                wrote = await _backend.TryWriteImageAsync(match.ImageBytes, cancellationToken).ConfigureAwait(false);
            }
            else if (match.FullText is not null)
            {
                wrote = await _backend.TryWriteTextAsync(match.FullText, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                wrote = false;
            }

            if (!wrote)
            {
                _suppressedSelfCopyHash = null;
                _lastErrorIsPermission = false;
                _lastErrorMessage = "Failed to write selected entry back to Windows clipboard.";
            }
            else
            {
                _lastErrorMessage = null;
                _statusBanner = $"Copied {match.ContentKind.ToLowerInvariant()} entry to clipboard.";
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task TogglePinAsync(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ClipboardStoredItem? match = _items.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
            if (match is null)
            {
                return;
            }

            ClipboardStoredItem updated = match with { IsPinned = !match.IsPinned };
            await _store.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
            await ReloadAndPruneLockedAsync(cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DeleteItemAsync(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
            await ReloadAndPruneLockedAsync(cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ClearHistoryAsync(bool clearPinned, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.ClearUnpinnedOrAllAsync(clearPinned, cancellationToken).ConfigureAwait(false);
            _statusBanner = clearPinned ? "Cleared all clipboard history." : "Cleared unpinned clipboard entries.";
            await ReloadAndPruneLockedAsync(cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task UpdatePolicyAsync(Func<ClipboardSettingsModel, ClipboardSettingsModel> updater, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _settings = updater(_settings).Normalize();
            if (_context is not null)
            {
                await _context.SaveSettingsJsonAsync(_settings.ToJson(), cancellationToken).ConfigureAwait(false);
            }

            await ReloadAndPruneLockedAsync(cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReloadAndPruneLockedAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset cutoffUtc = _timeProvider.GetUtcNow().AddHours(-_settings.RetentionHours);
        await _store.PruneRetentionAsync(_settings.MaxItems, cutoffUtc, cancellationToken).ConfigureAwait(false);
        _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
    }

    private void PublishSnapshotLocked()
    {
        _snapshot = BuildSnapshot();
        _context?.PublishState(_snapshot);
    }

    private ModulePresentationSnapshot BuildSnapshot()
    {
        List<ClipboardEntrySummary> visibleItems = [];
        bool hasQuery = !string.IsNullOrWhiteSpace(_searchQuery);

        foreach (ClipboardStoredItem item in _items)
        {
            if (hasQuery && !MatchesQuery(item, _searchQuery))
            {
                continue;
            }

            visibleItems.Add(new ClipboardEntrySummary(
                Id: item.Id,
                ContentKind: item.ContentKind,
                PreviewText: item.PreviewText,
                LinkUrl: string.Equals(item.ContentKind, "Link", StringComparison.OrdinalIgnoreCase) ? item.FullText : null,
                ImageBytes: item.ImageBytes,
                ImageWidth: item.ImageWidth,
                ImageHeight: item.ImageHeight,
                SourceApp: item.SourceApp,
                IsPinned: item.IsPinned,
                CreatedUtc: item.CreatedUtc,
                ByteSize: item.ByteSize));
        }

        ClipboardViewPayload payload = new(
            HasConsent: _settings.HasConsent,
            SearchQuery: _searchQuery,
            TotalCount: _items.Count,
            MaxItems: _settings.MaxItems,
            RetentionHours: _settings.RetentionHours,
            ExcludedApps: _settings.ExcludedApps,
            Items: visibleItems);

        if (!_settings.HasConsent)
        {
            return ModulePresentationSnapshot.CreatePermissionRequired(
                ModuleId,
                Descriptor.DisplayName,
                "Enable Clipboard History to monitor copied text, links, and images locally on this device.",
                actionId: GrantConsentActionId,
                actionLabel: "Enable History",
                remediationHint: "Password managers are excluded by default; you can revoke access or clear history anytime.") with
            {
                DetailModel = payload,
            };
        }

        if (_lastErrorMessage is not null && _lastErrorIsPermission)
        {
            return ModulePresentationSnapshot.CreatePermissionRequired(
                ModuleId,
                Descriptor.DisplayName,
                _lastErrorMessage,
                actionId: RefreshActionId,
                actionLabel: "Retry",
                remediationHint: "Saved entries stay preserved locally.") with
            {
                DetailModel = payload,
            };
        }

        if (_lastErrorMessage is not null && _items.Count == 0)
        {
            return ModulePresentationSnapshot.CreateError(
                ModuleId,
                Descriptor.DisplayName,
                "Clipboard read failed",
                _lastErrorMessage,
                retryActionId: RefreshActionId) with
            {
                DetailModel = payload,
            };
        }

        if (_items.Count == 0)
        {
            return ModulePresentationSnapshot.CreateEmpty(
                ModuleId,
                Descriptor.DisplayName,
                "Clipboard history is empty",
                _statusBanner ?? "Copy text, links, or images in any Windows app to capture them here.",
                actionId: RefreshActionId,
                actionLabel: "Capture Now") with
            {
                DetailModel = payload,
            };
        }

        string headline = visibleItems.Count == _items.Count
            ? string.Create(CultureInfo.InvariantCulture, $"{_items.Count} saved {(_items.Count == 1 ? "entry" : "entries")}")
            : string.Create(CultureInfo.InvariantCulture, $"{visibleItems.Count} of {_items.Count} matching");

        string detail = _statusBanner
            ?? string.Create(CultureInfo.InvariantCulture, $"Retention {_settings.RetentionHours}h · Max {_settings.MaxItems}");

        return ModulePresentationSnapshot.CreateReady(
            ModuleId,
            Descriptor.DisplayName,
            string.Create(CultureInfo.InvariantCulture, $"Clipboard ({_items.Count})"),
            headline,
            detail,
            primaryActionId: ClearUnpinnedActionId,
            primaryActionLabel: "Clear Unpinned",
            secondaryActionId: RevokeConsentActionId,
            secondaryActionLabel: "Pause") with
        {
            RemediationHint = _lastErrorMessage,
            DetailModel = payload,
        };
    }

    private static bool MatchesQuery(ClipboardStoredItem item, string query) =>
        item.PreviewText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        (item.FullText?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
        item.ContentKind.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        (item.SourceApp?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);

    [LoggerMessage(EventId = 5301, Level = LogLevel.Information, Message = "Clipboard history consent changed: enabled={Enabled}.")]
    private static partial void LogClipboardConsentChanged(ILogger logger, bool enabled);

    [LoggerMessage(EventId = 5302, Level = LogLevel.Debug, Message = "Skipped clipboard capture for excluded app '{AppName}'.")]
    private static partial void LogExcludedClipboardSkipped(ILogger logger, string appName);

    [LoggerMessage(EventId = 5303, Level = LogLevel.Debug, Message = "Captured clipboard item kind={ContentKind} size={ByteSize} bytes.")]
    private static partial void LogClipboardCaptured(ILogger logger, string contentKind, long byteSize);

    [LoggerMessage(EventId = 5304, Level = LogLevel.Warning, Message = "Clipboard capture raised an unexpected error.")]
    private static partial void LogClipboardCaptureFailed(ILogger logger, Exception exception);
}
