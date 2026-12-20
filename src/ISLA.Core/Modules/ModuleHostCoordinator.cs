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

    // _lifecycleGate serializes async module lifecycle operations; _stateSync only guards quick in-memory state updates
    // (never held across module callbacks or event raises) so re-entrant PublishState/Modules calls never deadlock.
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _stateSync = new();

    private readonly Dictionary<string, ManagedModuleEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeModuleId;
    private ModulePresentationSnapshot? _activeSnapshot;
    private bool _disposed;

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
        _lifecycleGate.Dispose();
    }

    public string? ActiveModuleId
    {
        get
        {
            lock (_stateSync)
            {
                return _activeModuleId;
            }
        }
    }

    public ModulePresentationSnapshot? ActiveSnapshot
    {
        get
        {
            lock (_stateSync)
            {
                return _activeSnapshot;
            }
        }
    }

    public IReadOnlyList<ModuleRuntimeInfo> Modules
    {
        get
        {
            lock (_stateSync)
            {
                return BuildRuntimeInfoListLocked();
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

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<ModuleDescriptor> registeredDescriptors = [];
            List<ManagedModuleEntry> ordered;

            lock (_stateSync)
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
                        snapshot => HandleModulePublishedState(desc.Id, snapshot),
                        settingsJson => HandleModuleSettingsJsonSaved(desc.Id, settingsJson));

                    ManagedModuleEntry entry = new(module, context, settings)
                    {
                        Snapshot = ModulePresentationSnapshot.CreateLoading(desc.Id, desc.DisplayName, "Initializing module..."),
                    };
                    _entries[desc.Id] = entry;
                    registeredDescriptors.Add(desc);
                }

                ordered = GetOrderedEntriesLocked();
            }

            foreach (ModuleDescriptor desc in registeredDescriptors)
            {
                await _eventBus.PublishAsync(new ModuleRegisteredEvent(desc), cancellationToken).ConfigureAwait(false);
            }

            foreach (ManagedModuleEntry entry in ordered)
            {
                bool enabled;
                lock (_stateSync)
                {
                    enabled = entry.Settings.IsEnabled;
                    if (!enabled)
                    {
                        entry.ActivationState = ModuleActivationState.Deactivated;
                        entry.Snapshot = ModulePresentationSnapshot.CreateUnavailable(
                            entry.Descriptor.Id,
                            entry.Descriptor.DisplayName,
                            "Disabled in ISLA settings.",
                            "Enable this module in Settings > Modules.");
                    }
                }

                if (enabled)
                {
                    await InitializeAndActivateEntryAsync(entry, cancellationToken).ConfigureAwait(false);
                }
            }

            ModulePresentationSnapshot? nextActive;
            lock (_stateSync)
            {
                SelectFallbackActiveModuleLocked();
                PublishActiveChangeLocked(out nextActive);
            }

            if (nextActive is not null)
            {
                ActiveSnapshotChanged?.Invoke(this, nextActive);
            }

            ModulesUpdated?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<ManagedModuleEntry> activeEntries;
            lock (_stateSync)
            {
                activeEntries = [.. _entries.Values.Where(e => e.ActivationState == ModuleActivationState.Active)];
            }

            foreach (ManagedModuleEntry entry in activeEntries)
            {
                await SafeDeactivateEntryAsync(entry, cancellationToken).ConfigureAwait(false);
            }

            lock (_stateSync)
            {
                _activeModuleId = null;
                _activeSnapshot = null;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        ActiveSnapshotChanged?.Invoke(this, null);
        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task SelectModuleAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        ModulePresentationSnapshot? activeChangedTo = null;
        string? newActiveId;
        bool raisedActive = false;

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ManagedModuleEntry entry;
            bool shouldActivate;
            lock (_stateSync)
            {
                if (!_entries.TryGetValue(moduleId, out ManagedModuleEntry? found))
                {
                    throw new KeyNotFoundException($"Module '{moduleId}' is not registered.");
                }

                entry = found;
                shouldActivate = entry.Settings.IsEnabled && entry.ActivationState == ModuleActivationState.Deactivated;
            }

            if (shouldActivate)
            {
                await InitializeAndActivateEntryAsync(entry, cancellationToken).ConfigureAwait(false);
            }

            lock (_stateSync)
            {
                _activeModuleId = entry.Descriptor.Id;
                newActiveId = _activeModuleId;
                raisedActive = PublishActiveChangeLocked(out activeChangedTo);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        if (raisedActive)
        {
            await _eventBus.PublishAsync(new ActiveModuleChangedEvent(newActiveId, activeChangedTo), cancellationToken).ConfigureAwait(false);
            ActiveSnapshotChanged?.Invoke(this, activeChangedTo);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetModuleEnabledAsync(string moduleId, bool enabled, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        ModuleSettingsRecord updatedSettings;
        ManagedModuleEntry entry;
        ModulePresentationSnapshot? nextActive;
        string? nextActiveId;
        bool raisedActive;

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateSync)
            {
                if (!_entries.TryGetValue(moduleId, out ManagedModuleEntry? found))
                {
                    throw new KeyNotFoundException($"Module '{moduleId}' is not registered.");
                }

                entry = found;
                if (entry.Settings.IsEnabled == enabled)
                {
                    return;
                }

                updatedSettings = entry.Settings with { IsEnabled = enabled };
                entry.Settings = updatedSettings;
            }

            if (enabled)
            {
                await InitializeAndActivateEntryAsync(entry, cancellationToken).ConfigureAwait(false);
                lock (_stateSync)
                {
                    _activeModuleId ??= entry.Descriptor.Id;
                }
            }
            else
            {
                await SafeDeactivateEntryAsync(entry, cancellationToken).ConfigureAwait(false);
                lock (_stateSync)
                {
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
            }

            lock (_stateSync)
            {
                nextActiveId = _activeModuleId;
                raisedActive = PublishActiveChangeLocked(out nextActive);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        await _settingsStore.SaveAsync(updatedSettings, cancellationToken).ConfigureAwait(false);

        if (raisedActive)
        {
            await _eventBus.PublishAsync(new ActiveModuleChangedEvent(nextActiveId, nextActive), cancellationToken).ConfigureAwait(false);
            ActiveSnapshotChanged?.Invoke(this, nextActive);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task MoveModuleAsync(string moduleId, int delta, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        if (delta == 0)
        {
            return;
        }

        List<ModuleSettingsRecord> changedSettings = [];

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateSync)
            {
                List<ManagedModuleEntry> ordered = GetOrderedEntriesLocked();
                int currentIndex = ordered.FindIndex(e => string.Equals(e.Descriptor.Id, moduleId, StringComparison.OrdinalIgnoreCase));
                if (currentIndex < 0)
                {
                    throw new KeyNotFoundException($"Module '{moduleId}' is not registered.");
                }

                int targetIndex = Math.Clamp(currentIndex + Math.Sign(delta), 0, ordered.Count - 1);
                if (targetIndex == currentIndex)
                {
                    return;
                }

                ManagedModuleEntry moving = ordered[currentIndex];
                ordered.RemoveAt(currentIndex);
                ordered.Insert(targetIndex, moving);

                for (int i = 0; i < ordered.Count; i++)
                {
                    int normalizedOrder = i * 10;
                    if (ordered[i].Settings.DisplayOrder != normalizedOrder)
                    {
                        ModuleSettingsRecord next = ordered[i].Settings with { DisplayOrder = normalizedOrder };
                        ordered[i].Settings = next;
                        changedSettings.Add(next);
                    }
                }
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        foreach (ModuleSettingsRecord record in changedSettings)
        {
            await _settingsStore.SaveAsync(record, cancellationToken).ConfigureAwait(false);
        }

        if (changedSettings.Count > 0)
        {
            ModulesUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task InvokeModuleActionAsync(string moduleId, string actionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        ManagedModuleEntry entry;
        ModuleActivationState state;
        lock (_stateSync)
        {
            if (!_entries.TryGetValue(moduleId, out ManagedModuleEntry? found))
            {
                throw new KeyNotFoundException($"Module '{moduleId}' is not registered.");
            }

            entry = found;
            state = entry.ActivationState;
        }

        if (state == ModuleActivationState.Faulted &&
            string.Equals(actionId, "retry", StringComparison.OrdinalIgnoreCase))
        {
            await RetryModuleAsync(moduleId, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (state != ModuleActivationState.Active)
        {
            return;
        }

        ModulePresentationSnapshot? nextActive;
        bool activeUpdated;

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateSync)
            {
                if (entry.ActivationState != ModuleActivationState.Active)
                {
                    return;
                }
            }

            try
            {
                await entry.Module.HandleActionAsync(actionId, cancellationToken).ConfigureAwait(false);
                ModulePresentationSnapshot latest = entry.Module.GetSnapshot();

                lock (_stateSync)
                {
                    entry.Snapshot = latest;
                    entry.ConsecutiveFailures = 0;
                    entry.LastError = null;
                    activeUpdated = PublishActiveChangeLocked(out nextActive);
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
        }
        finally
        {
            _lifecycleGate.Release();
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

        ModulePresentationSnapshot? nextActive;
        bool activeUpdated;

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ManagedModuleEntry entry;
            lock (_stateSync)
            {
                if (!_entries.TryGetValue(moduleId, out ManagedModuleEntry? found))
                {
                    throw new KeyNotFoundException($"Module '{moduleId}' is not registered.");
                }

                entry = found;
                if (!entry.Settings.IsEnabled)
                {
                    return;
                }
            }

            await SafeDeactivateEntryAsync(entry, cancellationToken).ConfigureAwait(false);
            await InitializeAndActivateEntryAsync(entry, cancellationToken, forceReinitialize: true).ConfigureAwait(false);

            lock (_stateSync)
            {
                activeUpdated = PublishActiveChangeLocked(out nextActive);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        if (activeUpdated)
        {
            ActiveSnapshotChanged?.Invoke(this, nextActive);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> TryDropFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return false;
        }

        ManagedModuleEntry? targetEntry;
        lock (_stateSync)
        {
            targetEntry = GetOrderedEntriesLocked()
                .FirstOrDefault(e =>
                    e.Settings.IsEnabled &&
                    e.ActivationState == ModuleActivationState.Active &&
                    e.Module is IModuleDropTarget dropTarget &&
                    dropTarget.CanAcceptFiles(paths));
        }

        if (targetEntry is null)
        {
            return false;
        }

        await SelectModuleAsync(targetEntry.Descriptor.Id, cancellationToken).ConfigureAwait(false);

        ModulePresentationSnapshot? nextActive;
        bool activeUpdated;

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (targetEntry.ActivationState != ModuleActivationState.Active ||
                targetEntry.Module is not IModuleDropTarget dropTarget)
            {
                return false;
            }

            try
            {
                await dropTarget.HandleDroppedFilesAsync(paths, cancellationToken).ConfigureAwait(false);
                ModulePresentationSnapshot latest = targetEntry.Module.GetSnapshot();
                lock (_stateSync)
                {
                    targetEntry.Snapshot = latest;
                    targetEntry.ConsecutiveFailures = 0;
                    targetEntry.LastError = null;
                    activeUpdated = PublishActiveChangeLocked(out nextActive);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                await RecordModuleFaultAsync(targetEntry, "HandleDrop", ex, cancellationToken).ConfigureAwait(false);
                return false;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        if (activeUpdated)
        {
            ActiveSnapshotChanged?.Invoke(this, nextActive);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private async Task InitializeAndActivateEntryAsync(
        ManagedModuleEntry entry,
        CancellationToken cancellationToken,
        bool forceReinitialize = false)
    {
        bool shouldInit;
        lock (_stateSync)
        {
            shouldInit = !entry.IsInitialized || forceReinitialize;
            if (shouldInit)
            {
                entry.ActivationState = ModuleActivationState.Initializing;
            }
        }

        if (shouldInit)
        {
            try
            {
                await entry.Module.InitializeAsync(entry.Context, cancellationToken).ConfigureAwait(false);
                lock (_stateSync)
                {
                    entry.IsInitialized = true;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lock (_stateSync)
                {
                    MarkEntryFaultedLocked(entry, "Initialize", ex);
                }

                await SafePublishFaultAsync(entry.Descriptor.Id, "Initialize", ex.Message, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        try
        {
            await entry.Module.ActivateAsync(cancellationToken).ConfigureAwait(false);
            ModulePresentationSnapshot snapshot = entry.Module.GetSnapshot();
            lock (_stateSync)
            {
                entry.ActivationState = ModuleActivationState.Active;
                entry.ConsecutiveFailures = 0;
                entry.LastError = null;
                entry.Snapshot = snapshot;
            }

            await _eventBus.PublishAsync(new ModuleActivatedEvent(entry.Descriptor.Id), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (_stateSync)
            {
                MarkEntryFaultedLocked(entry, "Activate", ex);
            }

            await SafePublishFaultAsync(entry.Descriptor.Id, "Activate", ex.Message, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SafeDeactivateEntryAsync(ManagedModuleEntry entry, CancellationToken cancellationToken)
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

        lock (_stateSync)
        {
            entry.ActivationState = ModuleActivationState.Deactivated;
        }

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

        lock (_stateSync)
        {
            MarkEntryFaultedLocked(entry, stage, ex);
            activeUpdated = PublishActiveChangeLocked(out nextActive);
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

    private Task SafePublishFaultAsync(string moduleId, string stage, string errorMessage, CancellationToken cancellationToken) =>
        _eventBus.PublishAsync(new ModuleFaultedEvent(moduleId, stage, errorMessage), cancellationToken);

    private void HandleModulePublishedState(string moduleId, ModulePresentationSnapshot snapshot)
    {
        ModulePresentationSnapshot? nextActive = null;
        bool activeUpdated = false;

        lock (_stateSync)
        {
            if (_entries.TryGetValue(moduleId, out ManagedModuleEntry? entry) &&
                entry.ActivationState is ModuleActivationState.Active or ModuleActivationState.Initializing)
            {
                entry.Snapshot = snapshot;
                activeUpdated = PublishActiveChangeLocked(out nextActive);
            }
        }

        _ = _eventBus.PublishAsync(new ModuleStateChangedEvent(snapshot));
        if (activeUpdated)
        {
            ActiveSnapshotChanged?.Invoke(this, nextActive);
        }

        ModulesUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void HandleModuleSettingsJsonSaved(string moduleId, string settingsJson)
    {
        lock (_stateSync)
        {
            if (_entries.TryGetValue(moduleId, out ManagedModuleEntry? entry))
            {
                entry.Settings = entry.Settings with { SettingsJson = settingsJson };
            }
        }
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
        Action<ModulePresentationSnapshot> publishStateCallback,
        Action<string> settingsJsonSavedCallback) : IModuleContext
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
            settingsJsonSavedCallback(settingsJson);
        }

        public void PublishState(ModulePresentationSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            publishStateCallback(snapshot);
        }
    }
}
