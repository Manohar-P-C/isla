using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ISLA.Island;

/// <summary>
/// Provides a transparent per-pixel composition system backdrop so rounded island corners render without rectangular frames.
/// </summary>
public sealed partial class TransparentCompositionBackdrop : SystemBackdrop
{
    private global::Windows.UI.Composition.Compositor? _compositor;
    private global::Windows.UI.Composition.CompositionColorBrush? _transparentBrush;
    private object? _dispatcherQueueController;

    protected override void OnTargetConnected(
        ICompositionSupportsSystemBackdrop connectedTarget,
        XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        ArgumentNullException.ThrowIfNull(connectedTarget);

        EnsureWindowsSystemDispatcherQueue();
        _compositor ??= new global::Windows.UI.Composition.Compositor();
        _transparentBrush ??= _compositor.CreateColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0));
        connectedTarget.SystemBackdrop = _transparentBrush;
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        if (disconnectedTarget is not null)
        {
            disconnectedTarget.SystemBackdrop = null;
        }

        _transparentBrush?.Dispose();
        _transparentBrush = null;
        _compositor?.Dispose();
        _compositor = null;
    }

    private void EnsureWindowsSystemDispatcherQueue()
    {
        if (global::Windows.System.DispatcherQueue.GetForCurrentThread() is not null ||
            _dispatcherQueueController is not null)
        {
            return;
        }

        DispatcherQueueOptions options = new()
        {
            Size = Marshal.SizeOf<DispatcherQueueOptions>(),
            ThreadType = 2, // DQTYPE_THREAD_CURRENT
            ApartmentType = 2, // DQTAT_COM_STA
        };

        _ = CreateDispatcherQueueController(options, ref _dispatcherQueueController);
    }

    [DllImport("CoreMessaging.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDispatcherQueueController(
        [In] DispatcherQueueOptions options,
        [In, Out, MarshalAs(UnmanagedType.IUnknown)] ref object? dispatcherQueueController);

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        internal int Size;
        internal int ThreadType;
        internal int ApartmentType;
    }
}
