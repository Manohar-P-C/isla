using Microsoft.Extensions.Logging;

namespace ISLA.Core.Modules;

/// <summary>
/// Shared visual and operational states every ISLA module can present in the island shell.
/// </summary>
public enum ModuleStateKind
{
    Idle,
    Loading,
    Ready,
    Empty,
    Error,
    PermissionRequired,
    Unavailable,
}

/// <summary>
/// Runtime lifecycle state of a registered module inside <see cref="IModuleHost"/>.
/// </summary>
public enum ModuleActivationState
{
    Registered,
    Initializing,
    Active,
    Deactivated,
    Faulted,
}

/// <summary>
/// Static identity and ordering metadata describing an ISLA module.
/// </summary>
public sealed record ModuleDescriptor(
    string Id,
    string DisplayName,
    string Description,
    string Glyph = "Module",
    int DefaultOrder = 100,
    bool EnabledByDefault = true);

/// <summary>
/// Immutable view-model snapshot published by a module (or synthesized by the host on failure) for shell rendering.
/// </summary>
public sealed record ModulePresentationSnapshot(
    string ModuleId,
    string ModuleName,
    ModuleStateKind StateKind,
    string CompactText,
    string Headline,
    string DetailText,
    string? PrimaryActionId = null,
    string? PrimaryActionLabel = null,
    bool IsPrimaryActionEnabled = true,
    string? SecondaryActionId = null,
    string? SecondaryActionLabel = null,
    string? RemediationHint = null,
    object? DetailModel = null)
{
    public static ModulePresentationSnapshot CreateLoading(
        string moduleId,
        string moduleName,
        string detail = "Loading...",
        string? compactText = null) =>
        new(
            moduleId,
            moduleName,
            ModuleStateKind.Loading,
            compactText ?? moduleName,
            $"{moduleName} is loading",
            detail);

    public static ModulePresentationSnapshot CreateEmpty(
        string moduleId,
        string moduleName,
        string headline,
        string detail,
        string? actionId = null,
        string? actionLabel = null) =>
        new(
            moduleId,
            moduleName,
            ModuleStateKind.Empty,
            moduleName,
            headline,
            detail,
            PrimaryActionId: actionId,
            PrimaryActionLabel: actionLabel,
            IsPrimaryActionEnabled: !string.IsNullOrWhiteSpace(actionId));

    public static ModulePresentationSnapshot CreateError(
        string moduleId,
        string moduleName,
        string headline,
        string detail,
        string? retryActionId = "retry",
        string? remediationHint = null) =>
        new(
            moduleId,
            moduleName,
            ModuleStateKind.Error,
            $"{moduleName} error",
            headline,
            detail,
            PrimaryActionId: retryActionId,
            PrimaryActionLabel: retryActionId is null ? null : "Retry",
            IsPrimaryActionEnabled: retryActionId is not null,
            RemediationHint: remediationHint);

    public static ModulePresentationSnapshot CreatePermissionRequired(
        string moduleId,
        string moduleName,
        string detail,
        string? actionId = "request-permission",
        string? actionLabel = "Grant Access",
        string? remediationHint = null) =>
        new(
            moduleId,
            moduleName,
            ModuleStateKind.PermissionRequired,
            $"{moduleName} locked",
            "Permission required",
            detail,
            PrimaryActionId: actionId,
            PrimaryActionLabel: actionLabel,
            IsPrimaryActionEnabled: actionId is not null,
            RemediationHint: remediationHint);

    public static ModulePresentationSnapshot CreateUnavailable(
        string moduleId,
        string moduleName,
        string detail,
        string? remediationHint = null) =>
        new(
            moduleId,
            moduleName,
            ModuleStateKind.Unavailable,
            moduleName,
            $"{moduleName} unavailable",
            detail,
            RemediationHint: remediationHint);

    public static ModulePresentationSnapshot CreateReady(
        string moduleId,
        string moduleName,
        string compactText,
        string headline,
        string detail,
        string? primaryActionId = null,
        string? primaryActionLabel = null,
        string? secondaryActionId = null,
        string? secondaryActionLabel = null) =>
        new(
            moduleId,
            moduleName,
            ModuleStateKind.Ready,
            compactText,
            headline,
            detail,
            PrimaryActionId: primaryActionId,
            PrimaryActionLabel: primaryActionLabel,
            IsPrimaryActionEnabled: !string.IsNullOrWhiteSpace(primaryActionId),
            SecondaryActionId: secondaryActionId,
            SecondaryActionLabel: secondaryActionLabel);
}

/// <summary>
/// Persisted per-module configuration and enablement state stored in SQLite.
/// </summary>
public sealed record ModuleSettingsRecord(
    string ModuleId,
    bool IsEnabled,
    int DisplayOrder,
    string SettingsJson = "{}");

/// <summary>
/// Persists per-module enablement, order, and JSON settings across restarts.
/// </summary>
public interface IModuleSettingsStore
{
    Task<IReadOnlyList<ModuleSettingsRecord>> LoadAllAsync(CancellationToken cancellationToken = default);

    Task<ModuleSettingsRecord?> LoadAsync(string moduleId, CancellationToken cancellationToken = default);

    Task SaveAsync(ModuleSettingsRecord record, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runtime services injected into a module during initialization without coupling the module to WinUI or shell windows.
/// </summary>
public interface IModuleContext
{
    string ModuleId { get; }

    IIslaEventBus EventBus { get; }

    IModuleSettingsStore SettingsStore { get; }

    ILogger Logger { get; }

    Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default);

    void PublishState(ModulePresentationSnapshot snapshot);
}

/// <summary>
/// Optional capability implemented by modules (such as File Shelf) that accept dragged desktop files or folders.
/// </summary>
public interface IModuleDropTarget
{
    bool CanAcceptFiles(IReadOnlyList<string> paths);

    Task HandleDroppedFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default);
}

/// <summary>
/// Lifecycle contract implemented by modular ISLA features (media, clipboard, widgets, etc.).
/// </summary>
public interface IIslaModule
{
    ModuleDescriptor Descriptor { get; }

    Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default);

    Task ActivateAsync(CancellationToken cancellationToken = default);

    Task DeactivateAsync(CancellationToken cancellationToken = default);

    Task HandleActionAsync(string actionId, CancellationToken cancellationToken = default);

    ModulePresentationSnapshot GetSnapshot();
}

/// <summary>
/// Diagnostic summary of a single module managed by <see cref="IModuleHost"/>.
/// </summary>
public sealed record ModuleRuntimeInfo(
    ModuleDescriptor Descriptor,
    ModuleActivationState ActivationState,
    bool IsEnabled,
    int DisplayOrder,
    int ConsecutiveFailures,
    string? LastError,
    ModulePresentationSnapshot Snapshot);

/// <summary>
/// Host coordinator managing module discovery, activation, isolation, persistence, and shell presentation state.
/// </summary>
public interface IModuleHost
{
    string? ActiveModuleId { get; }

    ModulePresentationSnapshot? ActiveSnapshot { get; }

    IReadOnlyList<ModuleRuntimeInfo> Modules { get; }

    event EventHandler<ModulePresentationSnapshot?>? ActiveSnapshotChanged;

    event EventHandler? ModulesUpdated;

    Task SelectModuleAsync(string moduleId, CancellationToken cancellationToken = default);

    Task SetModuleEnabledAsync(string moduleId, bool enabled, CancellationToken cancellationToken = default);

    Task MoveModuleAsync(string moduleId, int delta, CancellationToken cancellationToken = default);

    Task InvokeModuleActionAsync(string moduleId, string actionId, CancellationToken cancellationToken = default);

    Task RetryModuleAsync(string moduleId, CancellationToken cancellationToken = default);

    Task<bool> TryDropFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default);
}
