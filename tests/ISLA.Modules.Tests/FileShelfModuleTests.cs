using System.Globalization;
using System.Security.Cryptography;
using ISLA.Core.Modules;
using ISLA.Modules.FileShelf;
using ISLA.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class FileShelfModuleTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _sourceDir;
    private readonly string _exportDir;
    private readonly StorageOptions _storageOptions;
    private readonly SqliteFileShelfStore _store;

    public FileShelfModuleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"isla-shelf-test-{Guid.NewGuid():N}");
        _sourceDir = Path.Combine(_tempDir, "source");
        _exportDir = Path.Combine(_tempDir, "exports");
        Directory.CreateDirectory(_sourceDir);
        Directory.CreateDirectory(_exportDir);

        _storageOptions = new StorageOptions(Path.Combine(_tempDir, "isla.db"));
        new SqliteStorageInitializer(_storageOptions).InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
        _store = new SqliteFileShelfStore(_storageOptions);
    }

    public void Dispose()
    {
        _store.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Ignore transient file handle lock during temp cleanup.
        }
    }

    [Fact]
    public async Task DropAcceptsFilesAndFoldersIncludingUnicodeNamesAndPersistsAcrossRestart()
    {
        string unicodeFile = Path.Combine(_sourceDir, "résumé — 東京 [v2] (final).txt");
        await File.WriteAllTextAsync(unicodeFile, "hello world");
        string subFolder = Path.Combine(_sourceDir, "Project Assets");
        Directory.CreateDirectory(subFolder);

        RecordingShellLauncher launcher = new();
        FakeModuleContext context = new(FileShelfModule.ModuleId);

        using (FileShelfModule module = new(_store, new FileTransferService(), launcher))
        {
            await module.InitializeAsync(context);
            Assert.Equal(ModuleStateKind.Empty, module.GetSnapshot().StateKind);
            Assert.True(module.CanAcceptFiles([unicodeFile]));

            await module.HandleDroppedFilesAsync([unicodeFile, subFolder, "   ", Path.Combine(_sourceDir, "does-not-exist.bin")]);

            ModulePresentationSnapshot snapshot = module.GetSnapshot();
            Assert.Equal(ModuleStateKind.Ready, snapshot.StateKind);
            FileShelfViewPayload payload = Assert.IsType<FileShelfViewPayload>(snapshot.DetailModel);
            Assert.Equal(2, payload.Items.Count);
            Assert.Contains(payload.Items, item => item.DisplayName == "résumé — 東京 [v2] (final).txt" && !item.IsDirectory && item.ExistsOnDisk);
            Assert.Contains(payload.Items, item => item.DisplayName == "Project Assets" && item.IsDirectory && item.ExistsOnDisk);

            string fileId = payload.Items.First(item => !item.IsDirectory).Id;
            await module.HandleActionAsync($"{FileShelfModule.PinActionPrefix}{fileId}");
        }

        // Restart verify: pinned item remains first and persists cleanly in SQLite.
        using FileShelfModule restarted = new(_store, new FileTransferService(), launcher);
        await restarted.InitializeAsync(context);
        FileShelfViewPayload reloaded = Assert.IsType<FileShelfViewPayload>(restarted.GetSnapshot().DetailModel);
        Assert.Equal(2, reloaded.Items.Count);
        Assert.True(reloaded.Items[0].IsPinned);
        Assert.Equal("résumé — 東京 [v2] (final).txt", reloaded.Items[0].DisplayName);
    }

    [Fact]
    public async Task RemoveAndClearUnpinnedPreserveOriginalDiskFiles()
    {
        string pinnedFile = Path.Combine(_sourceDir, "pinned.txt");
        string tempFile = Path.Combine(_sourceDir, "recent.txt");
        await File.WriteAllTextAsync(pinnedFile, "keep-me");
        await File.WriteAllTextAsync(tempFile, "still-on-disk");

        using FileShelfModule module = new(_store, new FileTransferService(), new WindowsFileShellLauncher());
        await module.InitializeAsync(new FakeModuleContext(FileShelfModule.ModuleId));
        await module.HandleDroppedFilesAsync([pinnedFile, tempFile]);

        FileShelfViewPayload initial = Assert.IsType<FileShelfViewPayload>(module.GetSnapshot().DetailModel);
        string pinnedId = initial.Items.First(item => item.FullPath == pinnedFile).Id;
        await module.HandleActionAsync($"{FileShelfModule.PinActionPrefix}{pinnedId}");

        await module.HandleActionAsync(FileShelfModule.ClearUnpinnedActionId);
        FileShelfViewPayload afterClear = Assert.IsType<FileShelfViewPayload>(module.GetSnapshot().DetailModel);
        ShelfEntrySummary surviving = Assert.Single(afterClear.Items);
        Assert.Equal(pinnedId, surviving.Id);
        Assert.True(File.Exists(tempFile));

        await module.HandleActionAsync($"{FileShelfModule.RemoveActionPrefix}{pinnedId}");
        Assert.Equal(ModuleStateKind.Empty, module.GetSnapshot().StateKind);
        Assert.True(File.Exists(pinnedFile));
        Assert.Equal("keep-me", await File.ReadAllTextAsync(pinnedFile));
    }

    [Fact]
    public async Task OpenRevealAndMissingFileErrorIsolationWorkCleanly()
    {
        string filePath = Path.Combine(_sourceDir, "notes.md");
        await File.WriteAllTextAsync(filePath, "# notes");

        RecordingShellLauncher launcher = new();
        using FileShelfModule module = new(_store, new FileTransferService(), launcher);
        await module.InitializeAsync(new FakeModuleContext(FileShelfModule.ModuleId));
        await module.HandleDroppedFilesAsync([filePath]);

        string entryId = Assert.IsType<FileShelfViewPayload>(module.GetSnapshot().DetailModel).Items[0].Id;

        await module.HandleActionAsync($"{FileShelfModule.OpenActionPrefix}{entryId}");
        Assert.Equal(filePath, launcher.LastOpenedPath);

        await module.HandleActionAsync($"{FileShelfModule.RevealActionPrefix}{entryId}");
        Assert.Equal(filePath, launcher.LastRevealedPath);

        // Delete original file outside ISLA -> refresh detects missing file, open reports non-fatal item error.
        File.Delete(filePath);
        await module.HandleActionAsync(FileShelfModule.RefreshActionId);
        ShelfEntrySummary missingItem = Assert.Single(Assert.IsType<FileShelfViewPayload>(module.GetSnapshot().DetailModel).Items);
        Assert.False(missingItem.ExistsOnDisk);

        await module.HandleActionAsync($"{FileShelfModule.OpenActionPrefix}{entryId}");
        ShelfEntrySummary erroredItem = Assert.Single(Assert.IsType<FileShelfViewPayload>(module.GetSnapshot().DetailModel).Items);
        Assert.False(string.IsNullOrWhiteSpace(erroredItem.TransferError));
    }

    [Fact]
    public async Task LargeFileTransferReportsProgressPreservesSourceAndAvoidsCollisions()
    {
        string sourceFile = Path.Combine(_sourceDir, "payload.bin");
        byte[] content = new byte[512 * 1024];
        RandomNumberGenerator.Fill(content);
        await File.WriteAllBytesAsync(sourceFile, content);

        // Pre-seed collision file in export directory so unique filename logic must choose "payload (1).bin".
        string collidingDest = Path.Combine(_exportDir, "payload.bin");
        await File.WriteAllTextAsync(collidingDest, "existing-file-do-not-overwrite");

        using FileShelfModule module = new(_store, new FileTransferService(bufferSizeBytes: 16_384), new WindowsFileShellLauncher());
        await module.InitializeAsync(new FakeModuleContext(FileShelfModule.ModuleId));
        await module.HandleDroppedFilesAsync([sourceFile]);

        string entryId = Assert.IsType<FileShelfViewPayload>(module.GetSnapshot().DetailModel).Items[0].Id;
        await module.HandleActionAsync(string.Create(CultureInfo.InvariantCulture, $"{FileShelfModule.TransferActionPrefix}{entryId}|{_exportDir}"));
        await module.WaitForActiveTransferAsync();

        string uniqueDest = Path.Combine(_exportDir, "payload (1).bin");
        Assert.True(File.Exists(uniqueDest));
        Assert.Equal("existing-file-do-not-overwrite", await File.ReadAllTextAsync(collidingDest));
        Assert.Equal(SHA256.HashData(content), SHA256.HashData(await File.ReadAllBytesAsync(uniqueDest)));
        Assert.True(File.Exists(sourceFile));
        Assert.Empty(Directory.GetFiles(_exportDir, "*.isla-tmp"));

        FileShelfViewPayload donePayload = Assert.IsType<FileShelfViewPayload>(module.GetSnapshot().DetailModel);
        Assert.False(donePayload.IsTransferActive);
    }

    [Fact]
    public async Task CancelledTransferCleansUpTemporaryArtifactsWithoutCorruptingTargetOrSource()
    {
        // 1) Module mid-flight cancellation flow via controllable transfer gate.
        string file = Path.Combine(_sourceDir, "video.mp4");
        await File.WriteAllBytesAsync(file, [1, 2, 3, 4]);

        PausedTransferService pausedService = new();
        using FileShelfModule module = new(_store, pausedService, new WindowsFileShellLauncher());
        await module.InitializeAsync(new FakeModuleContext(FileShelfModule.ModuleId));
        await module.HandleDroppedFilesAsync([file]);

        string entryId = Assert.IsType<FileShelfViewPayload>(module.GetSnapshot().DetailModel).Items[0].Id;
        await module.HandleActionAsync($"{FileShelfModule.TransferActionPrefix}{entryId}|{_exportDir}");

        await pausedService.Started.Task;
        FileShelfViewPayload midPayload = Assert.IsType<FileShelfViewPayload>(module.GetSnapshot().DetailModel);
        Assert.True(midPayload.IsTransferActive);

        await module.HandleActionAsync(FileShelfModule.CancelTransferActionId);
        await module.WaitForActiveTransferAsync();

        FileShelfViewPayload cancelledPayload = Assert.IsType<FileShelfViewPayload>(module.GetSnapshot().DetailModel);
        Assert.False(cancelledPayload.IsTransferActive);

        // 2) Real FileTransferService chunked stream cancellation leaves zero partial or .isla-tmp files on disk.
        string largeFile = Path.Combine(_sourceDir, "archive.bin");
        byte[] largeBytes = new byte[2 * 1024 * 1024];
        RandomNumberGenerator.Fill(largeBytes);
        await File.WriteAllBytesAsync(largeFile, largeBytes);

        FileTransferService realTransfer = new(bufferSizeBytes: 8192);
        using CancellationTokenSource cts = new();
        FileTransferResult realCancelled = await realTransfer.CopyFileToDirectoryAsync(
            "id-1",
            largeFile,
            _exportDir,
            progress =>
            {
                if (progress.BytesCopied > 0)
                {
                    cts.Cancel();
                }
            },
            cts.Token);

        Assert.False(realCancelled.Succeeded);
        Assert.True(realCancelled.Cancelled);
        Assert.False(File.Exists(Path.Combine(_exportDir, "archive.bin")));
        Assert.Empty(Directory.GetFiles(_exportDir, "*.isla-tmp"));
        Assert.True(File.Exists(largeFile));
    }

    private sealed class PausedTransferService : IFileTransferService
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<FileTransferResult> CopyFileToDirectoryAsync(
            string entryId,
            string sourceFilePath,
            string targetDirectoryPath,
            Action<FileTransferProgress> progressCallback,
            CancellationToken cancellationToken = default)
        {
            progressCallback(new FileTransferProgress(entryId, 2, 4, 0.5));
            Started.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new FileTransferResult(true, false, Path.Combine(targetDirectoryPath, Path.GetFileName(sourceFilePath)));
            }
            catch (OperationCanceledException)
            {
                return new FileTransferResult(false, true, ErrorMessage: "Cancelled");
            }
        }
    }

    private sealed class RecordingShellLauncher : IFileShellLauncher
    {
        private readonly WindowsFileShellLauncher _real = new();

        public string? LastOpenedPath { get; private set; }

        public string? LastRevealedPath { get; private set; }

        public bool TryGetPathMetadata(string path, out bool exists, out bool isDirectory, out long byteSize) =>
            _real.TryGetPathMetadata(path, out exists, out isDirectory, out byteSize);

        public bool TryOpenPath(string path, out string? errorMessage)
        {
            if (!_real.TryGetPathMetadata(path, out bool exists, out _, out _) || !exists)
            {
                errorMessage = "File or folder is no longer present on disk.";
                return false;
            }

            LastOpenedPath = path;
            errorMessage = null;
            return true;
        }

        public bool TryRevealInExplorer(string path, out string? errorMessage)
        {
            if (!_real.TryGetPathMetadata(path, out bool exists, out _, out _) || !exists)
            {
                errorMessage = "File or folder is no longer present on disk.";
                return false;
            }

            LastRevealedPath = path;
            errorMessage = null;
            return true;
        }
    }

    private sealed class FakeModuleContext : IModuleContext
    {
        public FakeModuleContext(string moduleId) => ModuleId = moduleId;

        public string ModuleId { get; }

        public IIslaEventBus EventBus { get; } = new InMemoryIslaEventBus(NullLogger<InMemoryIslaEventBus>.Instance);

        public IModuleSettingsStore SettingsStore { get; } = new InMemoryModuleSettingsStore();

        public ILogger Logger => NullLogger.Instance;

        public Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModuleSettingsRecord(ModuleId, true, 30));

        public Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public void PublishState(ModulePresentationSnapshot snapshot)
        {
        }
    }
}
