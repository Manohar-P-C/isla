using ISLA.Core.Hosting;
using Microsoft.Extensions.Logging;

namespace ISLA.Core.Modules;

/// <summary>
/// Coordinates registered <see cref="IIslaModule"/> instances with fault isolation, SQLite preference persistence,
/// lifecycle orchestration, and active presentation selection without shell coupling.
/// </summary>
public sealed partial class ModuleHostCoordinator : IModuleHost, IIslaLifecycleParticipant, IDisposable
{
    private readonly IReadOnlyList<IIslaModule> _discoveredModules;
    private readonly IIslaEventBus _eventBus;
    private readonly IModuleSettingsStore _settingsStore;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<ModuleHostCoordinator> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    private readonly Dictionary<string, ManagedModuleEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeModuleId;
    private ModulePresentationSnapshot? _activeSnapshot;

    public ModuleHostCoordinator(
        IEnumerable<IIslaModule> modules,
        IIslaEventBus eventBus,
        IModuleSettingsStore settingsStore,
        ILoggerFactory loggerFactory,
        ILogger<ModuleHostCoordinator> logger)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(logger);

        _discoveredModules = [.. modules];
        _eventBus = eventBus;
        _settingsStore = settingsStore;
        _loggerFactory = loggerFactory;
        _logger = logger;
    }

    public string Name => "Modules";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    public string? ActiveModuleId => _activeModuleId;

    public ModulePresentationSnapshot? ActiveSnapshot => _activeSnapshot;

    public IReadOnlyList<ModuleRuntimeInfo> Modules
    {
        get
        {
            _gate.Wait();
            try
            {
                return BuildRuntimeInfoListLocked();
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    public event EventHandler<ModulePresentationSnapshot?>? ActiveSnapshotChanged;

    public event EventHandler? ModulesUpdated;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<ModuleSettingsRecord> persisted = await _settingsStore.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        Dictionary<string, ModuleSettingsRecord> persistedMap = persisted.ToDictionary(
            r => r.ModuleId,
            StringComparer.OrdinalIgnoreCase);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _entries.Clear();
            foreach (IIslaModule module in _discoveredModules)
            {
                ModuleDescriptor desc = module.Descriptor;
                if (_entries.ContainsKey(desc.Id))
                {
                    LogDuplicateModuleSkipped(_logger, desc.Id);
                    continue;
                }

                ModuleSettingsRecord settings = persistedMap.TryGetValue(desc.Id, out ModuleSettingsRecord? stored)
                    ? stored
                    : new ModuleSettingsRecord(desc.Id, desc.EnabledByDefault, desc.DefaultOrder);

                ModuleContext context = new(
                    desc.Id,
                    _eventBus,
                    _settingsStore,
                    _loggerFactory.CreateLogger($"ISLA.Module.{desc.Id}"),
                    snapshot => HandleModulePublishedState(desc.Id, snapshot));

                ManagedModuleEntry entry = new(module, context, settings)
                {
                    Snapshot = ModulePresentationSnapshot.CreateLoading(desc.Id, desc.DisplayName, "Initializing module..."),
                };
                _entries[desc.Id] = entry;
                await _eventBus.PublishAsync(new ModuleRegisteredEvent(desc), cancellationToken).ConfigureAwait(false);
            }

            List<ManagedModuleEntry> ordered = GetOrderedEntriesLocked();
            foreach (ManagedModuleEntry entry in ordered)
            {
                if (!entry.Settings.IsEnabled)
                {
                    entry.ActivationState = ModuleActivationState.Deactivated;
                    entry.Snapshot = ModulePresentationSnapshot.CreateUnavailable(
                        entry.Descriptor.Id,
                        entry.Descriptor.DisplayName,
                        "Disabled in ISLA settings.",
                        "Enable this module in Settings > Modules.");
                    continue;
                }

                await InitializeAndActivateEntryLocked(entry, cancellationToken).ConfigureAwait(false);
            }

            SelectFallbackActiveModuleLocked();
            PublishActiveChangeLocked(out ModulePresentationSnapshot? nextActive);
            NotifyAfterLock(nextActive);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (ManagedModuleEntry entry in _entries.Values)
            {
                if (entry.ActivationState == ModuleActivationState.Active)
                {
                    await SafeDeactivateEntryLocked(entry, cancellationToken).ConfigureAwait(false);
                }
            }

            _activeModuleId = null;
            _activeSnapshot = null;
        }
        finally
        {
            _gate.Release();
        }

        ActiveSnapshotChanged?.Invoke(this, null);
        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task SelectModuleAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        ModulePresentationSnapshot? activeChangedTo = null;
        bool raisedActive = false;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_entries.TryGetValue(moduleId, out ManagedModuleEntry? entry))
            {
                throw new KeyNotFoundException($"Module '{moduleId}' is not registered.");
            }

            if (entry.Settings.IsEnabled && entry.ActivationState == ModuleActivationState.Deactivated)
            {
                await InitializeAndActivateEntryLocked(entry, cancellationToken).ConfigureAwait(false);
            }

            _activeModuleId = entry.Descriptor.Id;
            raisedActive = PublishActiveChangeLocked(out activeChangedTo);
        }
        finally
        {
            _gate.Release();
        }

        if (raisedActive)
        {
            await _eventBus.PublishAsync(new ActiveModuleChangedEvent(_activeModuleId, activeChangedTo), cancellationToken).ConfigureAwait(false);
            ActiveSnapshotChanged?.Invoke(this, activeChangedTo);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetModuleEnabledAsync(string moduleId, bool enabled, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        ModuleSettingsRecord updatedSettings;
        ModulePresentationSnapshot? nextActive = null;
        bool raisedActive = false;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_entries.TryGetValue(moduleId, out ManagedModuleEntry? entry))
            {
                throw new KeyNotFoundException($"Module '{moduleId}' is not registered.");
            }

            if (entry.Settings.IsEnabled == enabled)
            {
                return;
            }

            updatedSettings = entry.Settings with { IsEnabled = enabled };
            entry.Settings = updatedSettings;

            if (enabled)
            {
                await InitializeAndActivateEntryLocked(entry, cancellationToken).ConfigureAwait(false);
                _activeModuleId ??= entry.Descriptor.Id;
            }
            else
            {
                await SafeDeactivateEntryLocked(entry, cancellationToken).ConfigureAwait(false);
                entry.Snapshot = ModulePresentationSnapshot.CreateUnavailable(
                    entry.Descriptor.Id,
                    entry.Descriptor.DisplayName,
                    "Disabled in ISLA settings.",
                    "Enable this module in Settings > Modules.");

                if (string.Equals(_activeModuleId, entry.Descriptor.Id, StringComparison.OrdinalIgnoreCase))
                {
                    SelectFallbackActiveModuleLocked();
                }
            }

            raisedActive = PublishActiveChangeLocked(out nextActive);
        }
        finally
        {
            _gate.Release();
        }

        await _settingsStore.SaveAsync(updatedSettings, cancellationToken).ConfigureAwait(false);

        if (raisedActive)
        {
            await _eventBus.PublishAsync(new ActiveModuleChangedEvent(_activeModuleId, nextActive), cancellationToken).ConfigureAwait(false);
            ActiveSnapshotChanged?.Invoke(this, nextActive);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task InvokeModuleActionAsync(string moduleId, string actionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        ManagedModuleEntry? entry;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_entries.TryGetValue(moduleId, out entry))
            {
                throw new KeyNotFoundException($"Module '{moduleId}' is not registered.");
            }
        }
        finally
        {
            _gate.Release();
        }

        if (entry.ActivationState == ModuleActivationState.Faulted &&
            string.Equals(actionId, "retry", StringComparison.OrdinalIgnoreCase))
        {
            await RetryModuleAsync(moduleId, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (entry.ActivationState != ModuleActivationState.Active)
        {
            return;
        }

        ModulePresentationSnapshot? nextActive = null;
        bool activeUpdated = false;

        try
        {
            await entry.Module.HandleActionAsync(actionId, cancellationToken).ConfigureAwait(false);
            ModulePresentationSnapshot latest = entry.Module.GetSnapshot();

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                entry.Snapshot = latest;
                entry.ConsecutiveFailures = 0;
                entry.LastError = null;
                activeUpdated = PublishActiveChangeLocked(out nextActive);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await RecordModuleFaultAsync(entry, "HandleAction", ex, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (activeUpdated)
        {
            ActiveSnapshotChanged?.Invoke(this, nextActive);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task RetryModuleAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        ModulePresentationSnapshot? nextActive = null;
        bool activeUpdated = false;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_entries.TryGetValue(moduleId, out ManagedModuleEntry? entry))
            {
                throw new KeyNotFoundException($"Module '{moduleId}' is not registered.");
            }

            if (!entry.Settings.IsEnabled)
            {
                return;
            }

            await SafeDeactivateEntryLocked(entry, cancellationToken).ConfigureAwait(false);
            await InitializeAndActivateEntryLocked(entry, cancellationToken, forceReinitialize: true).ConfigureAwait(false);
            activeUpdated = PublishActiveChangeLocked(out nextActive);
        }
        finally
        {
            _gate.Release();
        }

        if (activeUpdated)
        {
            ActiveSnapshotChanged?.Invoke(this, nextActive);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    private async Task InitializeAndActivateEntryLocked(
        ManagedModuleEntry entry,
        CancellationToken cancellationToken,
        bool forceReinitialize = false)
    {
        if (!entry.IsInitialized || forceReinitialize)
        {
            entry.ActivationState = ModuleActivationState.Initializing;
            try
            {
                await entry.Module.InitializeAsync(entry.Context, cancellationToken).ConfigureAwait(false);
                entry.IsInitialized = true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MarkEntryFaultedLocked(entry, "Initialize", ex);
                await SafePublishFaultAsync(entry.Descriptor.Id, "Initialize", ex.Message, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        try
        {
            await entry.Module.ActivateAsync(cancellationToken).ConfigureAwait(false);
            entry.ActivationState = ModuleActivationState.Active;
            entry.ConsecutiveFailures = 0;
            entry.LastError = null;
            entry.Snapshot = entry.Module.GetSnapshot();
            await _eventBus.PublishAsync(new ModuleActivatedEvent(entry.Descriptor.Id), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MarkEntryFaultedLocked(entry, "Activate", ex);
            await SafePublishFaultAsync(entry.Descriptor.Id, "Activate", ex.Message, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SafeDeactivateEntryLocked(ManagedModuleEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            await entry.Module.DeactivateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogModuleException(_logger, entry.Descriptor.Id, "Deactivate", ex);
        }

        entry.ActivationState = ModuleActivationState.Deactivated;
        await _eventBus.PublishAsync(new ModuleDeactivatedEvent(entry.Descriptor.Id), cancellationToken).ConfigureAwait(false);
    }

    private async Task RecordModuleFaultAsync(
        ManagedModuleEntry entry,
        string stage,
        Exception ex,
        CancellationToken cancellationToken)
    {
        ModulePresentationSnapshot? nextActive;
        bool activeUpdated;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            MarkEntryFaultedLocked(entry, stage, ex);
            activeUpdated = PublishActiveChangeLocked(out nextActive);
        }
        finally
        {
            _gate.Release();
        }

        await SafePublishFaultAsync(entry.Descriptor.Id, stage, ex.Message, cancellationToken).ConfigureAwait(false);

        if (activeUpdated)
        {
            ActiveSnapshotChanged?.Invoke(this, nextActive);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void MarkEntryFaultedLocked(ManagedModuleEntry entry, string stage, Exception ex)
    {
        entry.ConsecutiveFailures++;
        entry.LastError = ex.Message;
        entry.ActivationState = ModuleActivationState.Faulted;
        entry.Snapshot = ModulePresentationSnapshot.CreateError(
            entry.Descriptor.Id,
            entry.Descriptor.DisplayName,
            $"{entry.Descriptor.DisplayName} hit an error",
            ex.Message,
            retryActionId: "retry",
            remediationHint: "ISLA isolated this module safely. Use Retry to recover.");

        LogModuleException(_logger, entry.Descriptor.Id, stage, ex);
    }

    private async Task SafePublishFaultAsync(string moduleId, string stage, string errorMessage, CancellationToken cancellationToken)
    {
        await _eventBus.PublishAsync(new ModuleFaultedEvent(moduleId, stage, errorMessage), cancellationToken).ConfigureAwait(false);
    }

    private void HandleModulePublishedState(string moduleId, ModulePresentationSnapshot snapshot)
    {
        ModulePresentationSnapshot? nextActive = null;
        bool activeUpdated = false;

        _gate.Wait();
        try
        {
            if (_entries.TryGetValue(moduleId, out ManagedModuleEntry? entry) &&
                entry.ActivationState == ModuleActivationState.Active)
            {
                entry.Snapshot = snapshot;
                activeUpdated = PublishActiveChangeLocked(out nextActive);
            }
        }
        finally
        {
            _gate.Release();
        }

        _ = _eventBus.PublishAsync(new ModuleStateChangedEvent(snapshot));
        if (activeUpdated)
        {
            ActiveSnapshotChanged?.Invoke(this, nextActive);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void SelectFallbackActiveModuleLocked()
    {
        ManagedModuleEntry? best = GetOrderedEntriesLocked()
            .FirstOrDefault(e => e.Settings.IsEnabled && e.ActivationState != ModuleActivationState.Deactivated)
            ?? GetOrderedEntriesLocked().FirstOrDefault();

        _activeModuleId = best?.Descriptor.Id;
    }

    private bool PublishActiveChangeLocked(out ModulePresentationSnapshot? nextActive)
    {
        if (_activeModuleId is not null && _entries.TryGetValue(_activeModuleId, out ManagedModuleEntry? active))
        {
            nextActive = active.Snapshot;
        }
        else
        {
            nextActive = null;
        }

        if (Equals(_activeSnapshot, nextActive))
        {
            return false;
        }

        _activeSnapshot = nextActive;
        return true;
    }

    private void NotifyAfterLock(ModulePresentationSnapshot? nextActive)
    {
        if (nextActive is not null)
        {
            ActiveSnapshotChanged?.Invoke(this, nextActive);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    private List<ManagedModuleEntry> GetOrderedEntriesLocked() =>
        [.. _entries.Values
            .OrderBy(e => e.Settings.DisplayOrder)
            .ThenBy(e => e.Descriptor.DisplayName, StringComparer.OrdinalIgnoreCase)];

    private IReadOnlyList<ModuleRuntimeInfo> BuildRuntimeInfoListLocked() =>
        [.. GetOrderedEntriesLocked().Select(e => new ModuleRuntimeInfo(
            e.Descriptor,
            e.ActivationState,
            e.Settings.IsEnabled,
            e.Settings.DisplayOrder,
            e.ConsecutiveFailures,
            e.LastError,
            e.Snapshot))];

    [LoggerMessage(EventId = 5101, Level = LogLevel.Warning, Message = "Skipping duplicate module registration for '{ModuleId}'.")]
    private static partial void LogDuplicateModuleSkipped(ILogger logger, string moduleId);

    [LoggerMessage(EventId = 5102, Level = LogLevel.Error, Message = "Isolated failure in module '{ModuleId}' during {Stage}.")]
    private static partial void LogModuleException(ILogger logger, string moduleId, string stage, Exception exception);

    private sealed class ManagedModuleEntry(
        IIslaModule module,
        ModuleContext context,
        ModuleSettingsRecord settings)
    {
        public IIslaModule Module { get; } = module;
        public ModuleDescriptor Descriptor => Module.Descriptor;
        public ModuleContext Context { get; } = context;
        public ModuleSettingsRecord Settings { get; set; } = settings;
        public ModuleActivationState ActivationState { get; set; } = ModuleActivationState.Registered;
        public ModulePresentationSnapshot Snapshot { get; set; } = ModulePresentationSnapshot.CreateLoading(module.Descriptor.Id, module.Descriptor.DisplayName);
        public bool IsInitialized { get; set; }
        public int ConsecutiveFailures { get; set; }
        public string? LastError { get; set; }
    }

    private sealed class ModuleContext(
        string moduleId,
        IIslaEventBus eventBus,
        IModuleSettingsStore settingsStore,
        ILogger logger,
        Action<ModulePresentationSnapshot> publishStateCallback) : IModuleContext
    {
        public string ModuleId { get; } = moduleId;
        public IIslaEventBus EventBus { get; } = eventBus;
        public IModuleSettingsStore SettingsStore { get; } = settingsStore;
        public ILogger Logger { get; } = logger;

        public async Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default)
        {
            return await SettingsStore.LoadAsync(ModuleId, cancellationToken).ConfigureAwait(false)
                ?? new ModuleSettingsRecord(ModuleId, IsEnabled: true, DisplayOrder: 100);
        }

        public async Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default)
        {
            ModuleSettingsRecord current = await LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
            await SettingsStore.SaveAsync(current with { SettingsJson = settingsJson }, cancellationToken).ConfigureAwait(false);
        }

        public void PublishState(ModulePresentationSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            publishStateCallback(snapshot);
        }
    }
}
