using System.Globalization;
using ISLA.Core.Modules;
using ISLA.Windows;
using Microsoft.Extensions.Logging;

namespace ISLA.Modules.Notifications;

/// <summary>
/// ISLA Notifications module unifying Windows notifications (where permitted), EventBus alerts,
/// persistent history, Quiet Hours schedules, and per-app mute rules.
/// </summary>
public sealed partial class NotificationsModule : IIslaModule, IDisposable
{
    public const string ModuleId = "isla.notifications";

    public const string RefreshActionId = "refresh";
    public const string RequestPermissionActionId = "request-permission";
    public const string ToggleDoNotDisturbActionId = "toggle-dnd";
    public const string ToggleQuietScheduleActionId = "toggle-quiet-schedule";
    public const string MarkAllReadActionId = "mark-all-read";
    public const string DismissAllActionId = "dismiss-all";
    public const string ClearHistoryActionId = "clear-history";

    public const string FilterPrefix = "filter:";
    public const string SetQuietHoursPrefix = "set-quiet-hours:";
    public const string MuteAppPrefix = "mute-app:";
    public const string UnmuteAppPrefix = "unmute-app:";
    public const string ToggleMuteAppPrefix = "toggle-mute-app:";
    public const string DismissItemPrefix = "dismiss:";
    public const string DeleteItemPrefix = "delete:";

    private readonly INotificationsStore _store;
    private readonly IWindowsNotificationBridge _bridge;
    private readonly TimeProvider _timeProvider;
    private readonly TimeZoneInfo _localTimeZone;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IModuleContext? _context;
    private IDisposable? _eventSubscription;
    private NotificationSettingsModel _settings = new NotificationSettingsModel().Normalize();
    private WindowsNotificationListenerState _osState = new(false, false, false, "Initializing notification center...");
    private List<NotificationStoredItem> _items = [];
    private ModulePresentationSnapshot _snapshot;
    private bool _disposed;

    public NotificationsModule(
        INotificationsStore store,
        IWindowsNotificationBridge bridge,
        TimeProvider? timeProvider = null,
        TimeZoneInfo? localTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(bridge);

        _store = store;
        _bridge = bridge;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;

        Descriptor = new ModuleDescriptor(
            Id: ModuleId,
            DisplayName: "Notifications",
            Description: "Windows & ISLA notifications, persistent history, quiet hours, and per-app mute rules.",
            Glyph: "Notifications",
            DefaultOrder: 50,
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
            ModuleSettingsRecord settingsRecord = await context.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
            _settings = NotificationSettingsModel.Parse(settingsRecord.SettingsJson);

            _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];

            _osState = await _bridge.InitializeAsync(cancellationToken).ConfigureAwait(false);
            _bridge.NotificationsChanged -= OnBridgeNotificationsChanged;
            _bridge.NotificationsChanged += OnBridgeNotificationsChanged;

            _eventSubscription?.Dispose();
            _eventSubscription = context.EventBus.Subscribe<AppNotificationEvent>(OnAppNotificationEventAsync);

            if (_osState.IsAllowed)
            {
                await SyncWindowsNotificationsLockedAsync(cancellationToken).ConfigureAwait(false);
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
            if (_osState.IsAllowed)
            {
                await SyncWindowsNotificationsLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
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

        if (string.Equals(actionId, RequestPermissionActionId, StringComparison.OrdinalIgnoreCase))
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _osState = await _bridge.RequestAccessAsync(cancellationToken).ConfigureAwait(false);
                if (_osState.IsAllowed)
                {
                    await SyncWindowsNotificationsLockedAsync(cancellationToken).ConfigureAwait(false);
                }

                PublishSnapshotLocked();
            }
            finally
            {
                _gate.Release();
            }

            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.Equals(actionId, RefreshActionId, StringComparison.OrdinalIgnoreCase))
            {
                _osState = await _bridge.InitializeAsync(cancellationToken).ConfigureAwait(false);
                if (_osState.IsAllowed)
                {
                    await SyncWindowsNotificationsLockedAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
                }
            }
            else if (string.Equals(actionId, ToggleDoNotDisturbActionId, StringComparison.OrdinalIgnoreCase))
            {
                _settings = (_settings with { ManualDoNotDisturb = !_settings.ManualDoNotDisturb }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, ToggleQuietScheduleActionId, StringComparison.OrdinalIgnoreCase))
            {
                _settings = (_settings with { QuietHoursEnabled = !_settings.QuietHoursEnabled }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(SetQuietHoursPrefix, StringComparison.OrdinalIgnoreCase))
            {
                ApplyQuietHoursSpec(actionId[SetQuietHoursPrefix.Length..]);
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(FilterPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string filter = actionId[FilterPrefix.Length..].Trim();
                _settings = (_settings with { FilterMode = filter }).Normalize();
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(MuteAppPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string? appKey = NotificationSettingsModel.NormalizeAppKey(actionId[MuteAppPrefix.Length..]);
                if (!string.IsNullOrEmpty(appKey))
                {
                    _settings = (_settings with { MutedApps = [.. _settings.MutedApps, appKey] }).Normalize();
                    await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(UnmuteAppPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string? appKey = NotificationSettingsModel.NormalizeAppKey(actionId[UnmuteAppPrefix.Length..]);
                if (!string.IsNullOrEmpty(appKey))
                {
                    _settings = (_settings with
                    {
                        MutedApps = [.. _settings.MutedApps.Where(m => !string.Equals(m, appKey, StringComparison.OrdinalIgnoreCase))],
                    }).Normalize();
                    await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(ToggleMuteAppPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string? appKey = NotificationSettingsModel.NormalizeAppKey(actionId[ToggleMuteAppPrefix.Length..]);
                if (!string.IsNullOrEmpty(appKey))
                {
                    bool currentlyMuted = _settings.MutedApps.Any(m => string.Equals(m, appKey, StringComparison.OrdinalIgnoreCase));
                    _settings = (_settings with
                    {
                        MutedApps = currentlyMuted
                            ? [.. _settings.MutedApps.Where(m => !string.Equals(m, appKey, StringComparison.OrdinalIgnoreCase))]
                            : [.. _settings.MutedApps, appKey],
                    }).Normalize();
                    await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(DismissItemPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await DismissSingleItemLockedAsync(actionId[DismissItemPrefix.Length..].Trim(), cancellationToken).ConfigureAwait(false);
            }
            else if (actionId.StartsWith(DeleteItemPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[DeleteItemPrefix.Length..].Trim();
                if (!string.IsNullOrEmpty(id))
                {
                    await _store.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
                    _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
                }
            }
            else if (string.Equals(actionId, MarkAllReadActionId, StringComparison.OrdinalIgnoreCase))
            {
                await _store.MarkAllReadAsync(cancellationToken).ConfigureAwait(false);
                _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
            }
            else if (string.Equals(actionId, DismissAllActionId, StringComparison.OrdinalIgnoreCase))
            {
                List<NotificationStoredItem> toDismissOs = [.. _items.Where(i => !i.IsDismissed && i.ExternalId is not null)];
                await _store.DismissAllAsync(cancellationToken).ConfigureAwait(false);
                foreach (NotificationStoredItem osItem in toDismissOs)
                {
                    if (TryParseWindowsExternalId(osItem.ExternalId, out uint externalId))
                    {
                        await _bridge.TryDismissNotificationAsync(externalId, cancellationToken).ConfigureAwait(false);
                    }
                }

                _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
            }
            else if (string.Equals(actionId, ClearHistoryActionId, StringComparison.OrdinalIgnoreCase))
            {
                await _store.ClearAllAsync(cancellationToken).ConfigureAwait(false);
                _items = [];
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
        _bridge.NotificationsChanged -= OnBridgeNotificationsChanged;
        _eventSubscription?.Dispose();
        _eventSubscription = null;
        _gate.Dispose();
    }

    private async void OnBridgeNotificationsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await SyncWindowsNotificationsLockedAsync(CancellationToken.None).ConfigureAwait(false);
                PublishSnapshotLocked();
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_context is not null)
            {
                LogNotificationSyncFailed(_context.Logger, ex);
            }
        }
    }

    private async Task OnAppNotificationEventAsync(AppNotificationEvent evt, CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await IngestNotificationLockedAsync(
                sourceAppId: evt.SourceAppId,
                sourceDisplayName: evt.SourceDisplayName,
                title: evt.Title,
                body: evt.Body,
                category: evt.Category,
                externalId: evt.ExternalId,
                createdUtc: _timeProvider.GetUtcNow(),
                cancellationToken: cancellationToken).ConfigureAwait(false);

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SyncWindowsNotificationsLockedAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<WindowsNotificationData> osItems = await _bridge.ReadCurrentNotificationsAsync(cancellationToken).ConfigureAwait(false);
        foreach (WindowsNotificationData osItem in osItems)
        {
            string extKey = string.Create(CultureInfo.InvariantCulture, $"win:{osItem.ExternalNotificationId}");
            await IngestNotificationLockedAsync(
                sourceAppId: osItem.SourceAppId,
                sourceDisplayName: osItem.SourceDisplayName,
                title: osItem.Title,
                body: osItem.Body,
                category: "Windows",
                externalId: extKey,
                createdUtc: osItem.CreatedUtc,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task IngestNotificationLockedAsync(
        string sourceAppId,
        string sourceDisplayName,
        string title,
        string body,
        string category,
        string? externalId,
        DateTimeOffset createdUtc,
        CancellationToken cancellationToken)
    {
        string normalizedSource = NotificationSettingsModel.NormalizeAppKey(sourceAppId) ?? "isla.app";
        if (!string.IsNullOrWhiteSpace(externalId) &&
            _items.Any(existing => string.Equals(existing.ExternalId, externalId, StringComparison.Ordinal)))
        {
            return;
        }

        bool isMuted = _settings.MutedApps.Any(m => string.Equals(m, normalizedSource, StringComparison.OrdinalIgnoreCase));
        NotificationStoredItem entry = new(
            Id: Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            SourceAppId: normalizedSource,
            SourceDisplayName: string.IsNullOrWhiteSpace(sourceDisplayName) ? normalizedSource : sourceDisplayName.Trim(),
            Title: string.IsNullOrWhiteSpace(title) ? sourceDisplayName : title.Trim(),
            Body: body?.Trim() ?? string.Empty,
            Category: string.IsNullOrWhiteSpace(category) ? "General" : category.Trim(),
            IsRead: isMuted,
            IsDismissed: isMuted,
            ExternalId: string.IsNullOrWhiteSpace(externalId) ? null : externalId,
            CreatedUtc: createdUtc);

        await _store.UpsertAsync(entry, cancellationToken).ConfigureAwait(false);
        await _store.PruneRetentionAsync(_settings.MaxHistoryItems, cancellationToken).ConfigureAwait(false);
        _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];

        if (_context is not null)
        {
            LogNotificationIngested(_context.Logger, entry.Category, isMuted);
        }
    }

    private async Task DismissSingleItemLockedAsync(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(id))
        {
            return;
        }

        NotificationStoredItem? match = _items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.Ordinal));
        if (match is null)
        {
            return;
        }

        await _store.UpsertAsync(match with { IsDismissed = true, IsRead = true }, cancellationToken).ConfigureAwait(false);
        if (TryParseWindowsExternalId(match.ExternalId, out uint externalId))
        {
            await _bridge.TryDismissNotificationAsync(externalId, cancellationToken).ConfigureAwait(false);
        }

        _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
    }

    private void ApplyQuietHoursSpec(string spec)
    {
        string[] parts = spec.Split('|');
        if (parts.Length < 3)
        {
            return;
        }

        bool enabled = bool.TryParse(parts[0].Trim(), out bool parsedEnabled) && parsedEnabled;
        if (!QuietHoursEvaluator.TryParseTimePair(parts[1], out int startH, out int startM) ||
            !QuietHoursEvaluator.TryParseTimePair(parts[2], out int endH, out int endM))
        {
            return;
        }

        _settings = (_settings with
        {
            QuietHoursEnabled = enabled,
            QuietStartHour = startH,
            QuietStartMinute = startM,
            QuietEndHour = endH,
            QuietEndMinute = endM,
        }).Normalize();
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
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        bool quietActive = QuietHoursEvaluator.IsQuietActive(_settings, nowUtc, _localTimeZone);

        bool showHistory = string.Equals(_settings.FilterMode, "history", StringComparison.OrdinalIgnoreCase);
        List<NotificationItemSummary> visibleItems = [];
        int unreadCount = 0;

        Dictionary<string, (string DisplayName, int Count)> appSeen = new(StringComparer.OrdinalIgnoreCase);
        foreach (NotificationStoredItem item in _items)
        {
            if (!item.IsDismissed && !item.IsRead)
            {
                unreadCount++;
            }

            if (appSeen.TryGetValue(item.SourceAppId, out (string DisplayName, int Count) existing))
            {
                appSeen[item.SourceAppId] = (existing.DisplayName, existing.Count + 1);
            }
            else
            {
                appSeen[item.SourceAppId] = (item.SourceDisplayName, 1);
            }

            if (!showHistory && item.IsDismissed)
            {
                continue;
            }

            visibleItems.Add(new NotificationItemSummary(
                Id: item.Id,
                SourceAppId: item.SourceAppId,
                SourceDisplayName: item.SourceDisplayName,
                Title: item.Title,
                Body: item.Body,
                Category: item.Category,
                IsRead: item.IsRead,
                IsDismissed: item.IsDismissed,
                CreatedUtc: item.CreatedUtc));
        }

        foreach (string muted in _settings.MutedApps)
        {
            appSeen.TryAdd(muted, (muted, 0));
        }

        List<NotificationAppRuleSummary> appRules = [.. appSeen
            .OrderByDescending(kvp => kvp.Value.Count)
            .ThenBy(kvp => kvp.Value.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(kvp => new NotificationAppRuleSummary(
                AppKey: kvp.Key,
                DisplayName: kvp.Value.DisplayName,
                IsMuted: _settings.MutedApps.Any(m => string.Equals(m, kvp.Key, StringComparison.OrdinalIgnoreCase)),
                SeenCount: kvp.Value.Count))];

        NotificationsViewPayload payload = new(
            IsOsListenerSupported: _osState.IsSupported,
            OsListenerStatusText: _osState.StatusMessage,
            NeedsOsPermission: _osState.NeedsPermission,
            IsQuietHoursActiveNow: quietActive,
            QuietHours: _settings.ToQuietHoursConfig(),
            UnreadCount: unreadCount,
            FilterMode: _settings.FilterMode,
            Items: visibleItems,
            AppRules: appRules);

        string compactLabel;
        if (quietActive)
        {
            compactLabel = unreadCount > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Quiet ({unreadCount})")
                : "Quiet";
        }
        else if (unreadCount > 0)
        {
            compactLabel = string.Create(CultureInfo.InvariantCulture, $"Alerts ({unreadCount})");
        }
        else
        {
            compactLabel = "Notifications";
        }

        if (_osState.NeedsPermission && _items.Count == 0)
        {
            return ModulePresentationSnapshot.CreatePermissionRequired(
                ModuleId,
                Descriptor.DisplayName,
                _osState.StatusMessage,
                actionId: RequestPermissionActionId,
                actionLabel: "Allow Access",
                remediationHint: "ISLA internal alerts (timers & reminders) still work automatically.") with
            {
                DetailModel = payload,
            };
        }

        if (visibleItems.Count == 0)
        {
            string headline = showHistory ? "Notification history is empty" : "All caught up";
            string detail = quietActive
                ? "Quiet Hours active — incoming alerts are collected quietly into history."
                : _osState.StatusMessage;
            return ModulePresentationSnapshot.CreateEmpty(
                ModuleId,
                Descriptor.DisplayName,
                headline,
                detail,
                actionId: RefreshActionId,
                actionLabel: "Refresh") with
            {
                CompactText = compactLabel,
                DetailModel = payload,
            };
        }

        NotificationItemSummary latest = visibleItems[0];
        return ModulePresentationSnapshot.CreateReady(
            ModuleId,
            Descriptor.DisplayName,
            compactLabel,
            latest.Title,
            string.IsNullOrWhiteSpace(latest.Body) ? latest.SourceDisplayName : latest.Body,
            primaryActionId: DismissAllActionId,
            primaryActionLabel: "Dismiss All",
            secondaryActionId: ToggleDoNotDisturbActionId,
            secondaryActionLabel: quietActive ? "Quiet On" : "Quiet") with
        {
            DetailModel = payload,
        };
    }

    private static bool TryParseWindowsExternalId(string? externalId, out uint id)
    {
        id = 0;
        if (string.IsNullOrWhiteSpace(externalId) || !externalId.StartsWith("win:", StringComparison.Ordinal))
        {
            return false;
        }

        return uint.TryParse(externalId.AsSpan(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
    }

    [LoggerMessage(EventId = 5601, Level = LogLevel.Debug, Message = "Recorded notification category={Category} muted={IsMuted}.")]
    private static partial void LogNotificationIngested(ILogger logger, string category, bool isMuted);

    [LoggerMessage(EventId = 5602, Level = LogLevel.Warning, Message = "Failed to sync Windows notifications.")]
    private static partial void LogNotificationSyncFailed(ILogger logger, Exception exception);
}
