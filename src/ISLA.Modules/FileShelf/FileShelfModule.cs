using System.Globalization;
using ISLA.Core.Modules;
using Microsoft.Extensions.Logging;

namespace ISLA.Modules.FileShelf;

/// <summary>
/// Non-destructive File Shelf module storing dropped files/folders in SQLite with open, reveal,
/// pinning, and cancelable chunked file transfers.
/// </summary>
public sealed partial class FileShelfModule : IIslaModule, IModuleDropTarget, IDisposable
{
    public const string ModuleId = "isla.fileshelf";
    public const string RefreshActionId = "refresh";
    public const string ClearUnpinnedActionId = "clear-unpinned";
    public const string CancelTransferActionId = "cancel-transfer";

    public const string AddPathPrefix = "add:";
    public const string OpenActionPrefix = "open:";
    public const string RevealActionPrefix = "reveal:";
    public const string PinActionPrefix = "pin:";
    public const string RemoveActionPrefix = "remove:";
    public const string TransferActionPrefix = "transfer:";
    public const string CopyToDownloadsPrefix = "copy-to-downloads:";

    private const int MaxUnpinnedItems = 30;

    private readonly IFileShelfStore _store;
    private readonly IFileTransferService _transferService;
    private readonly IFileShellLauncher _shellLauncher;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IModuleContext? _context;
    private List<ShelfStoredItem> _items = [];
    private string? _activeTransferEntryId;
    private double? _activeTransferRatio;
    private CancellationTokenSource? _activeTransferCts;
    private Task? _activeTransferTask;
    private string? _lastTransferErrorEntryId;
    private string? _lastTransferErrorMessage;
    private string? _statusBanner;
    private ModulePresentationSnapshot _snapshot;
    private bool _disposed;

    public FileShelfModule(
        IFileShelfStore store,
        IFileTransferService transferService,
        IFileShellLauncher shellLauncher,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(transferService);
        ArgumentNullException.ThrowIfNull(shellLauncher);

        _store = store;
        _transferService = transferService;
        _shellLauncher = shellLauncher;
        _timeProvider = timeProvider ?? TimeProvider.System;

        Descriptor = new ModuleDescriptor(
            Id: ModuleId,
            DisplayName: "File Shelf",
            Description: "Temporary drag-and-drop shelf for files and folders with reveal, pinning, and non-destructive exports.",
            Glyph: "FileShelf",
            DefaultOrder: 30,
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
            _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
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
            _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task DeactivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public bool CanAcceptFiles(IReadOnlyList<string> paths) =>
        paths is { Count: > 0 } && paths.Any(path => !string.IsNullOrWhiteSpace(path));

    public async Task HandleDroppedFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            int addedCount = 0;

            foreach (string rawPath in paths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    continue;
                }

                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(rawPath.Trim());
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                _shellLauncher.TryGetPathMetadata(fullPath, out bool exists, out bool isDirectory, out long byteSize);
                if (!exists)
                {
                    continue;
                }

                string displayName = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    displayName = fullPath;
                }

                ShelfStoredItem? existing = _items.FirstOrDefault(item =>
                    string.Equals(item.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));

                ShelfStoredItem entry = existing is not null
                    ? existing with
                    {
                        DisplayName = displayName,
                        IsDirectory = isDirectory,
                        ByteSize = byteSize,
                        AddedUtc = nowUtc,
                    }
                    : new ShelfStoredItem(
                        Id: Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
                        FullPath: fullPath,
                        DisplayName: displayName,
                        IsDirectory: isDirectory,
                        ByteSize: byteSize,
                        IsPinned: false,
                        AddedUtc: nowUtc);

                await _store.UpsertAsync(entry, cancellationToken).ConfigureAwait(false);
                addedCount++;
                nowUtc = nowUtc.AddTicks(1);
            }

            if (addedCount > 0)
            {
                _statusBanner = string.Create(CultureInfo.InvariantCulture, $"Added {addedCount} {(addedCount == 1 ? "item" : "items")} to File Shelf.");
                _lastTransferErrorEntryId = null;
                _lastTransferErrorMessage = null;
                await ReloadAndPruneRecentLockedAsync(cancellationToken).ConfigureAwait(false);

                if (_context is not null)
                {
                    LogFilesDropped(_context.Logger, addedCount);
                }
            }
            else
            {
                _statusBanner = "Dropped paths did not exist on disk.";
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task HandleActionAsync(string actionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        if (string.Equals(actionId, RefreshActionId, StringComparison.OrdinalIgnoreCase))
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _statusBanner = null;
                _lastTransferErrorEntryId = null;
                _lastTransferErrorMessage = null;
                _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
                PublishSnapshotLocked();
            }
            finally
            {
                _gate.Release();
            }

            return;
        }

        if (string.Equals(actionId, ClearUnpinnedActionId, StringComparison.OrdinalIgnoreCase))
        {
            await ClearUnpinnedAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(actionId, CancelTransferActionId, StringComparison.OrdinalIgnoreCase))
        {
            await CancelActiveTransferAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(AddPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string path = actionId[AddPathPrefix.Length..].Trim();
            await HandleDroppedFilesAsync([path], cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(OpenActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            await OpenOrRevealAsync(actionId[OpenActionPrefix.Length..].Trim(), reveal: false, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(RevealActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            await OpenOrRevealAsync(actionId[RevealActionPrefix.Length..].Trim(), reveal: true, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(PinActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            await TogglePinAsync(actionId[PinActionPrefix.Length..].Trim(), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(RemoveActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            await RemoveEntryAsync(actionId[RemoveActionPrefix.Length..].Trim(), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(CopyToDownloadsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string entryId = actionId[CopyToDownloadsPrefix.Length..].Trim();
            string exportsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "ISLA Shelf");
            await StartTransferAsync(entryId, exportsDir, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (actionId.StartsWith(TransferActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string remainder = actionId[TransferActionPrefix.Length..];
            int separatorIndex = remainder.IndexOf('|', StringComparison.Ordinal);
            if (separatorIndex > 0 && separatorIndex < remainder.Length - 1)
            {
                string entryId = remainder[..separatorIndex].Trim();
                string targetDir = remainder[(separatorIndex + 1)..].Trim();
                await StartTransferAsync(entryId, targetDir, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal async Task WaitForActiveTransferAsync()
    {
        Task? active;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            active = _activeTransferTask;
        }
        finally
        {
            _gate.Release();
        }

        if (active is not null)
        {
            await active.ConfigureAwait(false);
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
        try
        {
            _activeTransferCts?.Cancel();
            _activeTransferCts?.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        _gate.Dispose();
    }

    private async Task OpenOrRevealAsync(string entryId, bool reveal, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ShelfStoredItem? match = _items.FirstOrDefault(item => string.Equals(item.Id, entryId, StringComparison.Ordinal));
            if (match is null)
            {
                return;
            }

            bool launched = reveal
                ? _shellLauncher.TryRevealInExplorer(match.FullPath, out string? error)
                : _shellLauncher.TryOpenPath(match.FullPath, out error);

            if (!launched)
            {
                _lastTransferErrorEntryId = match.Id;
                _lastTransferErrorMessage = error ?? "Unable to access item on disk.";
                _statusBanner = _lastTransferErrorMessage;
            }
            else
            {
                _lastTransferErrorEntryId = null;
                _lastTransferErrorMessage = null;
                _statusBanner = reveal
                    ? string.Create(CultureInfo.InvariantCulture, $"Revealed '{match.DisplayName}' in Explorer.")
                    : string.Create(CultureInfo.InvariantCulture, $"Opened '{match.DisplayName}'.");
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task TogglePinAsync(string entryId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ShelfStoredItem? match = _items.FirstOrDefault(item => string.Equals(item.Id, entryId, StringComparison.Ordinal));
            if (match is null)
            {
                return;
            }

            await _store.UpsertAsync(match with { IsPinned = !match.IsPinned }, cancellationToken).ConfigureAwait(false);
            _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RemoveEntryAsync(string entryId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.Equals(_activeTransferEntryId, entryId, StringComparison.Ordinal))
            {
                _activeTransferCts?.Cancel();
            }

            await _store.DeleteAsync(entryId, cancellationToken).ConfigureAwait(false);
            _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
            _statusBanner = "Removed item from File Shelf (original file on disk untouched).";
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ClearUnpinnedAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<ShelfStoredItem> unpinned = [.. _items.Where(item => !item.IsPinned)];
            foreach (ShelfStoredItem item in unpinned)
            {
                await _store.DeleteAsync(item.Id, cancellationToken).ConfigureAwait(false);
            }

            _items = [.. await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)];
            _statusBanner = unpinned.Count > 0
                ? "Cleared unpinned shelf items (disk files untouched)."
                : "No unpinned items to clear.";
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CancelActiveTransferAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _activeTransferCts?.Cancel();
            _statusBanner = "Cancelling file transfer...";
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StartTransferAsync(string entryId, string targetDir, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(entryId) || string.IsNullOrWhiteSpace(targetDir))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            ShelfStoredItem? match = _items.FirstOrDefault(item => string.Equals(item.Id, entryId, StringComparison.Ordinal));
            if (match is null)
            {
                return;
            }

            if (_activeTransferTask is { IsCompleted: false })
            {
                _statusBanner = "Another transfer is already in progress.";
                PublishSnapshotLocked();
                return;
            }

            _activeTransferCts?.Dispose();
            _activeTransferCts = new CancellationTokenSource();
            CancellationToken transferToken = _activeTransferCts.Token;

            _activeTransferEntryId = match.Id;
            _activeTransferRatio = 0.0;
            _lastTransferErrorEntryId = null;
            _lastTransferErrorMessage = null;
            _statusBanner = string.Create(CultureInfo.InvariantCulture, $"Copying '{match.DisplayName}'...");
            PublishSnapshotLocked();

            _activeTransferTask = RunTransferAsync(match, targetDir, transferToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RunTransferAsync(ShelfStoredItem item, string targetDir, CancellationToken cancellationToken)
    {
        try
        {
            int lastReportedPercent = -1;
            FileTransferResult result = await _transferService.CopyFileToDirectoryAsync(
                item.Id,
                item.FullPath,
                targetDir,
                progress =>
                {
                    int pct = (int)Math.Floor(progress.Ratio * 100.0);
                    if (pct != lastReportedPercent && !_disposed)
                    {
                        lastReportedPercent = pct;
                        _ = UpdateTransferProgressAsync(item.Id, progress.Ratio);
                    }
                },
                cancellationToken).ConfigureAwait(false);

            await CompleteTransferAsync(item, result).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await CompleteTransferAsync(
                item,
                new FileTransferResult(Succeeded: false, Cancelled: false, ErrorMessage: ex.Message)).ConfigureAwait(false);
        }
    }

    private async Task UpdateTransferProgressAsync(string entryId, double ratio)
    {
        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (string.Equals(_activeTransferEntryId, entryId, StringComparison.Ordinal))
            {
                _activeTransferRatio = ratio;
                PublishSnapshotLocked();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CompleteTransferAsync(ShelfStoredItem item, FileTransferResult result)
    {
        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _activeTransferEntryId = null;
            _activeTransferRatio = null;
            _activeTransferCts?.Dispose();
            _activeTransferCts = null;

            if (result.Succeeded)
            {
                _lastTransferErrorEntryId = null;
                _lastTransferErrorMessage = null;
                string? destFolder = Path.GetDirectoryName(result.DestinationPath);
                _statusBanner = destFolder is not null
                    ? string.Create(CultureInfo.InvariantCulture, $"Copied '{item.DisplayName}' to '{Path.GetFileName(destFolder)}'.")
                    : string.Create(CultureInfo.InvariantCulture, $"Copied '{item.DisplayName}'.");
            }
            else if (result.Cancelled)
            {
                _lastTransferErrorEntryId = null;
                _lastTransferErrorMessage = null;
                _statusBanner = string.Create(CultureInfo.InvariantCulture, $"Cancelled copy of '{item.DisplayName}'.");
            }
            else
            {
                _lastTransferErrorEntryId = item.Id;
                _lastTransferErrorMessage = result.ErrorMessage ?? "Transfer failed.";
                _statusBanner = _lastTransferErrorMessage;
                if (_context is not null)
                {
                    LogTransferFailed(_context.Logger, item.DisplayName, _lastTransferErrorMessage);
                }
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReloadAndPruneRecentLockedAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<ShelfStoredItem> loaded = await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        List<ShelfStoredItem> unpinned = [.. loaded.Where(item => !item.IsPinned)];
        if (unpinned.Count > MaxUnpinnedItems)
        {
            foreach (ShelfStoredItem stale in unpinned.Skip(MaxUnpinnedItems))
            {
                await _store.DeleteAsync(stale.Id, cancellationToken).ConfigureAwait(false);
            }

            loaded = await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        }

        _items = [.. loaded];
    }

    private void PublishSnapshotLocked()
    {
        _snapshot = BuildSnapshot();
        _context?.PublishState(_snapshot);
    }

    private ModulePresentationSnapshot BuildSnapshot()
    {
        List<ShelfEntrySummary> summaries = new(_items.Count);

        foreach (ShelfStoredItem item in _items)
        {
            _shellLauncher.TryGetPathMetadata(item.FullPath, out bool exists, out bool isDir, out long actualSize);
            bool isActiveTransfer = string.Equals(_activeTransferEntryId, item.Id, StringComparison.Ordinal);
            string? transferStatus = isActiveTransfer ? "Copying..." : null;
            double? transferProgress = isActiveTransfer ? _activeTransferRatio : null;
            string? transferError = string.Equals(_lastTransferErrorEntryId, item.Id, StringComparison.Ordinal)
                ? _lastTransferErrorMessage
                : null;

            summaries.Add(new ShelfEntrySummary(
                Id: item.Id,
                FullPath: item.FullPath,
                DisplayName: item.DisplayName,
                IsDirectory: exists ? isDir : item.IsDirectory,
                ByteSize: exists ? actualSize : item.ByteSize,
                ExistsOnDisk: exists,
                IsPinned: item.IsPinned,
                AddedUtc: item.AddedUtc,
                TransferStatus: transferStatus,
                TransferProgress: transferProgress,
                TransferError: transferError));
        }

        bool isTransferActive = _activeTransferEntryId is not null;
        FileShelfViewPayload payload = new(isTransferActive, summaries);

        if (_items.Count == 0)
        {
            return ModulePresentationSnapshot.CreateEmpty(
                ModuleId,
                Descriptor.DisplayName,
                "Drop files or folders onto the island",
                _statusBanner ?? "Drag files onto ISLA to pin, reveal in Explorer, or copy without altering originals.",
                actionId: RefreshActionId,
                actionLabel: "Refresh") with
            {
                DetailModel = payload,
            };
        }

        string headline = string.Create(CultureInfo.InvariantCulture, $"{_items.Count} shelved {(_items.Count == 1 ? "item" : "items")}");
        string detail = _statusBanner ?? "Open, reveal in Explorer, pin, or save a clean copy.";

        return ModulePresentationSnapshot.CreateReady(
            ModuleId,
            Descriptor.DisplayName,
            string.Create(CultureInfo.InvariantCulture, $"Shelf ({_items.Count})"),
            headline,
            detail,
            primaryActionId: isTransferActive ? CancelTransferActionId : ClearUnpinnedActionId,
            primaryActionLabel: isTransferActive ? "Cancel Copy" : "Clear Unpinned",
            secondaryActionId: RefreshActionId,
            secondaryActionLabel: "Refresh") with
        {
            RemediationHint = _lastTransferErrorMessage,
            DetailModel = payload,
        };
    }

    [LoggerMessage(EventId = 5401, Level = LogLevel.Information, Message = "Added {Count} items to File Shelf.")]
    private static partial void LogFilesDropped(ILogger logger, int count);

    [LoggerMessage(EventId = 5402, Level = LogLevel.Warning, Message = "File Shelf transfer failed for '{FileName}': {Reason}")]
    private static partial void LogTransferFailed(ILogger logger, string fileName, string reason);
}
