namespace ISLA.Core.Modules;

/// <summary>
/// Presentation payload for the Media module (GS-MTC session metadata, artwork, controls, and timeline).
/// </summary>
public sealed record MediaViewPayload(
    string? SourceApp,
    string Title,
    string Artist,
    string Album,
    bool IsPlaying,
    bool CanPlayPause,
    bool CanPrevious,
    bool CanNext,
    bool CanSeek,
    TimeSpan Position,
    TimeSpan Duration,
    byte[]? ArtworkBytes,
    string? LyricsNote);

/// <summary>
/// Lightweight summary of a captured clipboard entry rendered in the Clipboard history panel.
/// </summary>
public sealed record ClipboardEntrySummary(
    string Id,
    string ContentKind,
    string PreviewText,
    string? LinkUrl,
    byte[]? ImageBytes,
    int ImageWidth,
    int ImageHeight,
    string? SourceApp,
    bool IsPinned,
    DateTimeOffset CreatedUtc,
    long ByteSize);

/// <summary>
/// Presentation payload for the Clipboard history module.
/// </summary>
public sealed record ClipboardViewPayload(
    bool HasConsent,
    string SearchQuery,
    int TotalCount,
    int MaxItems,
    int RetentionHours,
    IReadOnlyList<string> ExcludedApps,
    IReadOnlyList<ClipboardEntrySummary> Items);

/// <summary>
/// Snapshot of an item tracked on the ISLA File Shelf, including active copy/transfer progress.
/// </summary>
public sealed record ShelfEntrySummary(
    string Id,
    string FullPath,
    string DisplayName,
    bool IsDirectory,
    long ByteSize,
    bool ExistsOnDisk,
    bool IsPinned,
    DateTimeOffset AddedUtc,
    string? TransferStatus,
    double? TransferProgress,
    string? TransferError);

/// <summary>
/// Presentation payload for the File Shelf module.
/// </summary>
public sealed record FileShelfViewPayload(
    bool IsTransferActive,
    IReadOnlyList<ShelfEntrySummary> Items);

/// <summary>
/// Persisted clipboard entry stored in SQLite for history, search, pinning, and retention.
/// </summary>
public sealed record ClipboardStoredItem(
    string Id,
    string ContentKind,
    string PreviewText,
    string? FullText,
    byte[]? ImageBytes,
    int ImageWidth,
    int ImageHeight,
    string? SourceApp,
    string ContentHash,
    long ByteSize,
    bool IsPinned,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Persists clipboard history items independently of UI components.
/// </summary>
public interface IClipboardHistoryStore
{
    Task<IReadOnlyList<ClipboardStoredItem>> LoadAllAsync(CancellationToken cancellationToken = default);

    Task UpsertAsync(ClipboardStoredItem item, CancellationToken cancellationToken = default);

    Task DeleteAsync(string id, CancellationToken cancellationToken = default);

    Task ClearUnpinnedOrAllAsync(bool clearPinned, CancellationToken cancellationToken = default);

    Task PruneRetentionAsync(int maxUnpinnedItems, DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default);
}

/// <summary>
/// Persisted File Shelf item metadata tracked in SQLite.
/// </summary>
public sealed record ShelfStoredItem(
    string Id,
    string FullPath,
    string DisplayName,
    bool IsDirectory,
    long ByteSize,
    bool IsPinned,
    DateTimeOffset AddedUtc);

/// <summary>
/// Persists recent and pinned File Shelf entries across app restarts.
/// </summary>
public interface IFileShelfStore
{
    Task<IReadOnlyList<ShelfStoredItem>> LoadAllAsync(CancellationToken cancellationToken = default);

    Task UpsertAsync(ShelfStoredItem item, CancellationToken cancellationToken = default);

    Task DeleteAsync(string id, CancellationToken cancellationToken = default);
}
