using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRtClipboard = global::Windows.ApplicationModel.DataTransfer.Clipboard;

namespace ISLA.Modules.Clipboard;

/// <summary>
/// WinRT <c>Windows.ApplicationModel.DataTransfer.Clipboard</c> backend supporting STA marshaling,
/// bounded text/link and image capture, and safe error classification.
/// </summary>
public sealed class WindowsClipboardBackend : IClipboardBackend
{
    private const uint ClipbrdECantOpenHResult = 0x800401D0;
    private const uint EAccessDeniedHResult = 0x80070005;

    private SynchronizationContext? _uiSyncContext;

    public WindowsClipboardBackend(SynchronizationContext? uiSynchronizationContext = null)
    {
        _uiSyncContext = uiSynchronizationContext;
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_uiSyncContext is null && SynchronizationContext.Current is not null &&
            Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            _uiSyncContext = SynchronizationContext.Current;
        }

        return Task.CompletedTask;
    }

    public Task<ClipboardReadOutcome> TryReadAsync(string? sourceApp, CancellationToken cancellationToken = default)
    {
        return RunOnStaAsync(() => ReadOnStaAsync(sourceApp, cancellationToken), cancellationToken);
    }

    public Task<bool> TryWriteTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return RunOnStaAsync(() =>
        {
            try
            {
                DataPackage package = new();
                package.SetText(text);
                WinRtClipboard.SetContent(package);
                TryFlushClipboard();
                return Task.FromResult(true);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException)
            {
                return Task.FromResult(false);
            }
        }, cancellationToken);
    }

    public Task<bool> TryWriteImageAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        return RunOnStaAsync(async () =>
        {
            try
            {
                InMemoryRandomAccessStream stream = new();
                await stream.WriteAsync(pngBytes.AsBuffer()).AsTask(cancellationToken).ConfigureAwait(true);
                stream.Seek(0);

                DataPackage package = new();
                package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
                WinRtClipboard.SetContent(package);
                TryFlushClipboard();
                return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException)
            {
                return false;
            }
        }, cancellationToken);
    }

    private static async Task<ClipboardReadOutcome> ReadOnStaAsync(string? sourceApp, CancellationToken cancellationToken)
    {
        try
        {
            DataPackageView package = WinRtClipboard.GetContent();
            if (package is null)
            {
                return new ClipboardReadOutcome(HasContent: false);
            }

            if (package.Contains(StandardDataFormats.Text))
            {
                string rawText = await package.GetTextAsync().AsTask(cancellationToken).ConfigureAwait(true);
                if (string.IsNullOrWhiteSpace(rawText))
                {
                    return new ClipboardReadOutcome(HasContent: false);
                }

                string boundedText = ClipboardContentHelper.TruncateText(rawText);
                string kind = ClipboardContentHelper.ClassifyTextKind(boundedText);
                string preview = ClipboardContentHelper.BuildPreview(boundedText);
                string hash = ClipboardContentHelper.ComputeTextHash(kind, boundedText);
                long byteSize = Encoding.UTF8.GetByteCount(boundedText);

                return new ClipboardReadOutcome(
                    HasContent: true,
                    Data: new ClipboardCapturedData(
                        ContentKind: kind,
                        PreviewText: preview,
                        FullText: boundedText,
                        ImageBytes: null,
                        ImageWidth: 0,
                        ImageHeight: 0,
                        SourceApp: sourceApp,
                        ContentHash: hash,
                        ByteSize: byteSize));
            }

            if (package.Contains(StandardDataFormats.Bitmap))
            {
                RandomAccessStreamReference bitmapRef = await package.GetBitmapAsync().AsTask(cancellationToken).ConfigureAwait(true);
                if (bitmapRef is null)
                {
                    return new ClipboardReadOutcome(HasContent: false);
                }

                using IRandomAccessStreamWithContentType sourceStream = await bitmapRef.OpenReadAsync().AsTask(cancellationToken).ConfigureAwait(true);
                if (sourceStream.Size == 0)
                {
                    return new ClipboardReadOutcome(HasContent: false);
                }

                if (sourceStream.Size > ClipboardContentHelper.MaxRawBitmapStreamBytes)
                {
                    return new ClipboardReadOutcome(
                        HasContent: false,
                        IsOversized: true,
                        ErrorMessage: "Clipboard image exceeded ISLA's 2 MB history cap and was skipped.");
                }

                BitmapDecoder decoder = await BitmapDecoder.CreateAsync(sourceStream).AsTask(cancellationToken).ConfigureAwait(true);
                int width = unchecked((int)decoder.PixelWidth);
                int height = unchecked((int)decoder.PixelHeight);

                SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied).AsTask(cancellationToken).ConfigureAwait(true);

                using InMemoryRandomAccessStream pngStream = new();
                BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, pngStream).AsTask(cancellationToken).ConfigureAwait(true);
                encoder.SetSoftwareBitmap(bitmap);
                await encoder.FlushAsync().AsTask(cancellationToken).ConfigureAwait(true);

                if (pngStream.Size > ClipboardContentHelper.MaxImageBytes)
                {
                    return new ClipboardReadOutcome(
                        HasContent: false,
                        IsOversized: true,
                        ErrorMessage: "Clipboard image exceeded ISLA's 2 MB history cap and was skipped.");
                }

                byte[] pngBytes = new byte[(int)pngStream.Size];
                pngStream.Seek(0);
                IBuffer readBuffer = await pngStream.ReadAsync(pngBytes.AsBuffer(), (uint)pngBytes.Length, InputStreamOptions.None)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(true);
                pngBytes = readBuffer.ToArray();

                string hash = ClipboardContentHelper.ComputeImageHash(pngBytes);
                return new ClipboardReadOutcome(
                    HasContent: true,
                    Data: new ClipboardCapturedData(
                        ContentKind: "Image",
                        PreviewText: $"Image ({width} x {height} px)",
                        FullText: null,
                        ImageBytes: pngBytes,
                        ImageWidth: width,
                        ImageHeight: height,
                        SourceApp: sourceApp,
                        ContentHash: hash,
                        ByteSize: pngBytes.LongLength));
            }

            return new ClipboardReadOutcome(HasContent: false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return new ClipboardReadOutcome(
                HasContent: false,
                IsPermissionDenied: true,
                ErrorMessage: ex.Message);
        }
        catch (COMException ex) when ((uint)ex.HResult == ClipbrdECantOpenHResult)
        {
            return new ClipboardReadOutcome(
                HasContent: false,
                IsTemporarilyLocked: true,
                ErrorMessage: "Clipboard is temporarily busy with another application.");
        }
        catch (COMException ex) when ((uint)ex.HResult == EAccessDeniedHResult)
        {
            return new ClipboardReadOutcome(
                HasContent: false,
                IsPermissionDenied: true,
                ErrorMessage: ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ClipboardReadOutcome(
                HasContent: false,
                ErrorMessage: ex.Message);
        }
    }

    private static void TryFlushClipboard()
    {
        try
        {
            WinRtClipboard.Flush();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Flush is best-effort; clipboard content stays valid while ISLA runs.
        }
    }

    private Task<T> RunOnStaAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return operation();
        }

        if (_uiSyncContext is not null)
        {
            TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _uiSyncContext.Post(async _ =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    T result = await operation().ConfigureAwait(true);
                    tcs.TrySetResult(result);
                }
                catch (OperationCanceledException ex)
                {
                    tcs.TrySetCanceled(ex.CancellationToken);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    tcs.TrySetException(ex);
                }
            }, null);

            return tcs.Task;
        }

        TaskCompletionSource<T> threadTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread staThread = new(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                T result = operation().GetAwaiter().GetResult();
                threadTcs.TrySetResult(result);
            }
            catch (OperationCanceledException ex)
            {
                threadTcs.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                threadTcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "ISLA.Clipboard.STA",
        };
        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        return threadTcs.Task;
    }
}
