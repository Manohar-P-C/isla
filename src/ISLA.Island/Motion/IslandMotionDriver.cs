using System.Diagnostics;
using ISLA.Core.Motion;
using ISLA.Windows;
using Microsoft.UI.Xaml.Media;

namespace ISLA.Island.Motion;

/// <summary>
/// Drives frame-accurate, interruptible Win32 window geometry and corner-radius transitions on VSync ticks.
/// Unsubscribes automatically while idle so background CPU overhead stays near zero.
/// </summary>
public sealed class IslandMotionDriver : IDisposable
{
    private readonly InterruptibleIslandAnimator _animator = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Action<IslandAnimatedFrame>? _onFrame;
    private bool _isSubscribed;
    private bool _disposed;

    public bool IsAnimating => _animator.IsAnimating;

    public IslandAnimatedFrame StartTransition(
        PixelRect targetBounds,
        double targetCornerRadiusDip,
        MotionTransitionSpec spec,
        bool snapImmediately,
        Action<IslandAnimatedFrame> onFrame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(onFrame);

        _onFrame = onFrame;

        IslandAnimatedFrame frame;
        if (snapImmediately || spec.IsReducedMotion)
        {
            StopTickSubscription();
            _animator.SnapTo(
                targetBounds.X,
                targetBounds.Y,
                targetBounds.Width,
                targetBounds.Height,
                targetCornerRadiusDip);

            frame = _animator.Sample(_clock.Elapsed);
            onFrame(frame);
            return frame;
        }

        frame = _animator.TransitionTo(
            targetBounds.X,
            targetBounds.Y,
            targetBounds.Width,
            targetBounds.Height,
            targetCornerRadiusDip,
            _clock.Elapsed,
            spec);

        onFrame(frame);

        if (frame.IsAnimating)
        {
            StartTickSubscription();
        }
        else
        {
            StopTickSubscription();
        }

        return frame;
    }

    public void StopAndSnap(PixelRect targetBounds, double targetCornerRadiusDip, Action<IslandAnimatedFrame> onFrame)
    {
        if (_disposed)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(onFrame);
        StopTickSubscription();
        _animator.SnapTo(
            targetBounds.X,
            targetBounds.Y,
            targetBounds.Width,
            targetBounds.Height,
            targetCornerRadiusDip);
        onFrame(_animator.Sample(_clock.Elapsed));
    }

    public void Cancel()
    {
        if (_disposed)
        {
            return;
        }

        StopTickSubscription();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopTickSubscription();
        _onFrame = null;
    }

    private void StartTickSubscription()
    {
        if (_isSubscribed || _disposed)
        {
            return;
        }

        CompositionTarget.Rendering += OnCompositionRendering;
        _isSubscribed = true;
    }

    private void StopTickSubscription()
    {
        if (!_isSubscribed)
        {
            return;
        }

        CompositionTarget.Rendering -= OnCompositionRendering;
        _isSubscribed = false;
    }

    private void OnCompositionRendering(object? sender, object e)
    {
        if (_disposed || _onFrame is null)
        {
            StopTickSubscription();
            return;
        }

        IslandAnimatedFrame frame = _animator.Sample(_clock.Elapsed);
        _onFrame(frame);

        if (!frame.IsAnimating)
        {
            StopTickSubscription();
        }
    }
}
