using System.Diagnostics;
using System.Globalization;

namespace ISLA.Modules.FileShelf;

/// <summary>
/// Live byte-level progress reported during an active File Shelf copy/transfer.
/// </summary>
public sealed record FileTransferProgress(
    string EntryId,
    long BytesCopied,
    long TotalBytes,
    double Ratio);

/// <summary>
/// Completion state of a File Shelf copy/transfer operation.
/// </summary>
public sealed record FileTransferResult(
    bool Succeeded,
    bool Cancelled,
    string? DestinationPath = null,
    string? ErrorMessage = null);

/// <summary>
/// Performs non-destructive, cancelable chunked file transfers without modifying original user sources.
/// </summary>
public interface IFileTransferService
{
    Task<FileTransferResult> CopyFileToDirectoryAsync(
        string entryId,
        string sourceFilePath,
        string targetDirectoryPath,
        Action<FileTransferProgress> progressCallback,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// OS abstraction for inspecting shelf paths and launching Windows Explorer open/reveal actions.
/// </summary>
public interface IFileShellLauncher
{
    bool TryGetPathMetadata(string path, out bool exists, out bool isDirectory, out long byteSize);

    bool TryOpenPath(string path, out string? errorMessage);

    bool TryRevealInExplorer(string path, out string? errorMessage);
}

/// <summary>
/// Windows Shell implementation using <c>UseShellExecute</c> for opening and <c>explorer.exe /select</c> for reveal.
/// </summary>
public sealed class WindowsFileShellLauncher : IFileShellLauncher
{
    public bool TryGetPathMetadata(string path, out bool exists, out bool isDirectory, out long byteSize)
    {
        exists = false;
        isDirectory = false;
        byteSize = 0;

        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            if (Directory.Exists(path))
            {
                exists = true;
                isDirectory = true;
                byteSize = 0;
                return true;
            }

            if (File.Exists(path))
            {
                exists = true;
                isDirectory = false;
                byteSize = new FileInfo(path).Length;
                return true;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            exists = false;
            return false;
        }
    }

    public bool TryOpenPath(string path, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
        {
            errorMessage = "File or folder is no longer present on disk.";
            return false;
        }

        try
        {
            ProcessStartInfo startInfo = new(path)
            {
                UseShellExecute = true,
            };
            Process.Start(startInfo)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public bool TryRevealInExplorer(string path, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
        {
            errorMessage = "File or folder is no longer present on disk.";
            return false;
        }

        try
        {
            string fullPath = Path.GetFullPath(path);
            ProcessStartInfo startInfo = new("explorer.exe", string.Create(CultureInfo.InvariantCulture, $"/select,\"{fullPath}\""))
            {
                UseShellExecute = false,
            };
            Process.Start(startInfo)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or ArgumentException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }
}
