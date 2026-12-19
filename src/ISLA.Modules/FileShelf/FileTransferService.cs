using System.Globalization;

namespace ISLA.Modules.FileShelf;

/// <summary>
/// Chunked async file copy service using temporary staging files so cancelled or interrupted transfers
/// never corrupt target paths and never move or delete user source files.
/// </summary>
public sealed class FileTransferService : IFileTransferService
{
    private readonly int _bufferSizeBytes;

    public FileTransferService(int bufferSizeBytes = 81_920)
    {
        _bufferSizeBytes = Math.Max(4096, bufferSizeBytes);
    }

    public async Task<FileTransferResult> CopyFileToDirectoryAsync(
        string entryId,
        string sourceFilePath,
        string targetDirectoryPath,
        Action<FileTransferProgress> progressCallback,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectoryPath);
        ArgumentNullException.ThrowIfNull(progressCallback);

        if (Directory.Exists(sourceFilePath))
        {
            return new FileTransferResult(
                Succeeded: false,
                Cancelled: false,
                ErrorMessage: "Folders can be opened or revealed in Explorer; file copy applies to individual files.");
        }

        if (!File.Exists(sourceFilePath))
        {
            return new FileTransferResult(
                Succeeded: false,
                Cancelled: false,
                ErrorMessage: "Source file could not be found on disk.");
        }

        string fileName = Path.GetFileName(sourceFilePath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return new FileTransferResult(
                Succeeded: false,
                Cancelled: false,
                ErrorMessage: "Invalid source filename.");
        }

        Directory.CreateDirectory(targetDirectoryPath);
        string destinationPath = ResolveUniqueDestinationPath(targetDirectoryPath, fileName);
        string tempPath = Path.Combine(
            targetDirectoryPath,
            string.Create(CultureInfo.InvariantCulture, $".{fileName}.{Guid.NewGuid():N}.isla-tmp"));

        try
        {
            FileInfo sourceInfo = new(sourceFilePath);
            long totalBytes = sourceInfo.Length;
            long bytesCopied = 0;

            progressCallback(new FileTransferProgress(entryId, 0, totalBytes, totalBytes == 0 ? 1.0 : 0.0));

            byte[] buffer = new byte[_bufferSizeBytes];
            await using (FileStream source = new(
                sourceFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                _bufferSizeBytes,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (FileStream destination = new(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                _bufferSizeBytes,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    bytesCopied += read;

                    double ratio = totalBytes <= 0 ? 1.0 : Math.Clamp((double)bytesCopied / totalBytes, 0.0, 1.0);
                    progressCallback(new FileTransferProgress(entryId, bytesCopied, totalBytes, ratio));
                }

                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, destinationPath, overwrite: false);
            progressCallback(new FileTransferProgress(entryId, totalBytes, totalBytes, 1.0));
            return new FileTransferResult(Succeeded: true, Cancelled: false, DestinationPath: destinationPath);
        }
        catch (OperationCanceledException)
        {
            TryDeleteQuietly(tempPath);
            return new FileTransferResult(Succeeded: false, Cancelled: true, ErrorMessage: "Transfer cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            TryDeleteQuietly(tempPath);
            return new FileTransferResult(Succeeded: false, Cancelled: false, ErrorMessage: ex.Message);
        }
    }

    internal static string ResolveUniqueDestinationPath(string directoryPath, string fileName)
    {
        string candidate = Path.Combine(directoryPath, fileName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);

        for (int index = 1; index < 10_000; index++)
        {
            string numbered = Path.Combine(
                directoryPath,
                string.Create(CultureInfo.InvariantCulture, $"{stem} ({index}){ext}"));
            if (!File.Exists(numbered))
            {
                return numbered;
            }
        }

        return Path.Combine(
            directoryPath,
            string.Create(CultureInfo.InvariantCulture, $"{stem}-{Guid.NewGuid():N}{ext}"));
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of temp transfer artifact.
        }
    }
}
