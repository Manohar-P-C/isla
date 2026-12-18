namespace ISLA.Core.Modules;

/// <summary>
/// Built-in companion status sample module demonstrating shared ready, loading, empty, permission, and error states
/// managed exclusively through <see cref="IIslaModule"/> and <see cref="IModuleHost"/>.
/// </summary>
public sealed class SampleCompanionModule : IIslaModule
{
    private const string CycleActionId = "cycle-preview";
    private const string SimulateFaultActionId = "simulate-fault";
    private const string ResetActionId = "reset";

    private IModuleContext? _context;
    private int _previewIndex;
    private ModulePresentationSnapshot _snapshot;

    public SampleCompanionModule()
    {
        Descriptor = new ModuleDescriptor(
            Id: "isla.companion.status",
            DisplayName: "Status",
            Description: "Demonstrates ISLA module lifecycle and shared loading, empty, permission, and error states.",
            Glyph: "Status",
            DefaultOrder: 10,
            EnabledByDefault: true);

        _snapshot = BuildSnapshotForIndex(0);
    }

    public ModuleDescriptor Descriptor { get; }

    public Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _previewIndex = 0;
        _snapshot = BuildSnapshotForIndex(_previewIndex);
        return Task.CompletedTask;
    }

    public Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        _snapshot = BuildSnapshotForIndex(_previewIndex);
        _context?.PublishState(_snapshot);
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken cancellationToken = default)
    {
        _snapshot = ModulePresentationSnapshot.CreateEmpty(
            Descriptor.Id,
            Descriptor.DisplayName,
            "Module deactivated",
            "Reactivate Status in Settings > Modules to resume live companion updates.");
        return Task.CompletedTask;
    }

    public Task HandleActionAsync(string actionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        if (string.Equals(actionId, SimulateFaultActionId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Simulated companion fault for isolation recovery check.");
        }

        if (string.Equals(actionId, ResetActionId, StringComparison.OrdinalIgnoreCase))
        {
            _previewIndex = 0;
        }
        else
        {
            _previewIndex = (_previewIndex + 1) % 4;
        }

        _snapshot = BuildSnapshotForIndex(_previewIndex);
        _context?.PublishState(_snapshot);
        return Task.CompletedTask;
    }

    public ModulePresentationSnapshot GetSnapshot() => _snapshot;

    private ModulePresentationSnapshot BuildSnapshotForIndex(int index) => index switch
    {
        1 => new ModulePresentationSnapshot(
            Descriptor.Id,
            Descriptor.DisplayName,
            ModuleStateKind.Loading,
            "Syncing...",
            "Syncing module state",
            "Previewing shared indeterminate Loading state inside ISLA's host contract.",
            PrimaryActionId: CycleActionId,
            PrimaryActionLabel: "Next State",
            SecondaryActionId: ResetActionId,
            SecondaryActionLabel: "Reset"),

        2 => new ModulePresentationSnapshot(
            Descriptor.Id,
            Descriptor.DisplayName,
            ModuleStateKind.Empty,
            "No items",
            "Nothing queued yet",
            "Previewing shared Empty state with call-to-action guidance.",
            PrimaryActionId: CycleActionId,
            PrimaryActionLabel: "Next State",
            SecondaryActionId: ResetActionId,
            SecondaryActionLabel: "Reset"),

        3 => new ModulePresentationSnapshot(
            Descriptor.Id,
            Descriptor.DisplayName,
            ModuleStateKind.PermissionRequired,
            "Access locked",
            "Permission required",
            "Previewing shared Permission Required state before accessing protected system feeds.",
            PrimaryActionId: CycleActionId,
            PrimaryActionLabel: "Back to Ready",
            SecondaryActionId: SimulateFaultActionId,
            SecondaryActionLabel: "Test Fault",
            RemediationHint: "Grant permission or switch back to Ready state."),

        _ => ModulePresentationSnapshot.CreateReady(
            Descriptor.Id,
            Descriptor.DisplayName,
            "Ready",
            "Desktop companion ready",
            "Modules host active • ready for Media, Clipboard, File Shelf, and Widgets.",
            primaryActionId: CycleActionId,
            primaryActionLabel: "Preview States",
            secondaryActionId: SimulateFaultActionId,
            secondaryActionLabel: "Test Fault"),
    };
}
