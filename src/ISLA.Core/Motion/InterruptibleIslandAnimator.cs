namespace ISLA.Core.Motion;

/// <summary>
/// Single sampled geometry and content-opacity frame emitted by <see cref="InterruptibleIslandAnimator"/>.
/// </summary>
public readonly record struct IslandAnimatedFrame(
    int X,
    int Y,
    int Width,
    int Height,
    double CornerRadiusDip,
    double ContentOpacity,
    double ContentOffsetYDip,
    bool IsAnimating);

/// <summary>
/// Deterministic, time-driven animator that interpolates window bounds, corner radius, and content transitions
/// with seamless mid-flight interruption and reversal.
/// </summary>
public sealed class InterruptibleIslandAnimator
{
    private double _startX;
    private double _startY;
    private double _startWidth;
    private double _startHeight;
    private double _startCornerRadius;

    private int _targetX;
    private int _targetY;
    private int _targetWidth;
    private int _targetHeight;
    private double _targetCornerRadius;

    private double _currentX;
    private double _currentY;
    private double _currentWidth;
    private double _currentHeight;
    private double _currentCornerRadius;

    private TimeSpan _startTime;
    private MotionTransitionSpec _spec = MotionTokens.ReducedMotionSpec;
    private bool _hasInitialized;
    private bool _isAnimating;

    public bool IsAnimating => _isAnimating;

    public void SnapTo(int x, int y, int width, int height, double cornerRadiusDip)
    {
        _startX = x;
        _targetX = x;
        _currentX = x;
        _startY = y;
        _targetY = y;
        _currentY = y;
        _startWidth = width;
        _targetWidth = width;
        _currentWidth = width;
        _startHeight = height;
        _targetHeight = height;
        _currentHeight = height;
        _startCornerRadius = cornerRadiusDip;
        _targetCornerRadius = cornerRadiusDip;
        _currentCornerRadius = cornerRadiusDip;
        _spec = MotionTokens.ReducedMotionSpec;
        _isAnimating = false;
        _hasInitialized = true;
    }

    public IslandAnimatedFrame TransitionTo(
        int targetX,
        int targetY,
        int targetWidth,
        int targetHeight,
        double targetCornerRadiusDip,
        TimeSpan now,
        MotionTransitionSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        if (!_hasInitialized || spec.IsReducedMotion)
        {
            SnapTo(targetX, targetY, targetWidth, targetHeight, targetCornerRadiusDip);
            return new IslandAnimatedFrame(
                targetX,
                targetY,
                targetWidth,
                targetHeight,
                targetCornerRadiusDip,
                ContentOpacity: 1.0,
                ContentOffsetYDip: 0.0,
                IsAnimating: false);
        }

        if (_isAnimating &&
            _targetX == targetX &&
            _targetY == targetY &&
            _targetWidth == targetWidth &&
            _targetHeight == targetHeight &&
            Math.Abs(_targetCornerRadius - targetCornerRadiusDip) < 0.01)
        {
            return Sample(now);
        }

        // Sample the exact live position before interrupting so reversals continue without jumps.
        IslandAnimatedFrame live = Sample(now);

        bool alreadyAtTarget =
            Math.Abs(_currentX - targetX) < 0.5 &&
            Math.Abs(_currentY - targetY) < 0.5 &&
            Math.Abs(_currentWidth - targetWidth) < 0.5 &&
            Math.Abs(_currentHeight - targetHeight) < 0.5 &&
            Math.Abs(_currentCornerRadius - targetCornerRadiusDip) < 0.05;

        if (alreadyAtTarget)
        {
            SnapTo(targetX, targetY, targetWidth, targetHeight, targetCornerRadiusDip);
            return new IslandAnimatedFrame(
                targetX,
                targetY,
                targetWidth,
                targetHeight,
                targetCornerRadiusDip,
                ContentOpacity: 1.0,
                ContentOffsetYDip: 0.0,
                IsAnimating: false);
        }

        _startX = _currentX;
        _startY = _currentY;
        _startWidth = _currentWidth;
        _startHeight = _currentHeight;
        _startCornerRadius = _currentCornerRadius;

        _targetX = targetX;
        _targetY = targetY;
        _targetWidth = targetWidth;
        _targetHeight = targetHeight;
        _targetCornerRadius = targetCornerRadiusDip;

        _startTime = now;
        _spec = spec;
        _isAnimating = true;

        return live with { IsAnimating = true };
    }

    public IslandAnimatedFrame Sample(TimeSpan now)
    {
        if (!_hasInitialized)
        {
            return new IslandAnimatedFrame(0, 0, 0, 0, 0, 1.0, 0.0, false);
        }

        if (!_isAnimating || _spec.Duration <= TimeSpan.Zero)
        {
            return new IslandAnimatedFrame(
                _targetX,
                _targetY,
                _targetWidth,
                _targetHeight,
                _targetCornerRadius,
                ContentOpacity: 1.0,
                ContentOffsetYDip: 0.0,
                IsAnimating: false);
        }

        double elapsedMs = Math.Max(0.0, (now - _startTime).TotalMilliseconds);
        double durationMs = _spec.Duration.TotalMilliseconds;
        double rawProgress = Math.Clamp(elapsedMs / durationMs, 0.0, 1.0);

        if (rawProgress >= 1.0)
        {
            _currentX = _targetX;
            _currentY = _targetY;
            _currentWidth = _targetWidth;
            _currentHeight = _targetHeight;
            _currentCornerRadius = _targetCornerRadius;
            _isAnimating = false;

            return new IslandAnimatedFrame(
                _targetX,
                _targetY,
                _targetWidth,
                _targetHeight,
                _targetCornerRadius,
                ContentOpacity: 1.0,
                ContentOffsetYDip: 0.0,
                IsAnimating: false);
        }

        double eased = _spec.Easing.Evaluate(rawProgress);
        _currentX = Lerp(_startX, _targetX, eased);
        _currentY = Lerp(_startY, _targetY, eased);
        _currentWidth = Lerp(_startWidth, _targetWidth, eased);
        _currentHeight = Lerp(_startHeight, _targetHeight, eased);
        _currentCornerRadius = Lerp(_startCornerRadius, _targetCornerRadius, eased);

        double fadeMs = Math.Max(1.0, _spec.ContentFadeDuration.TotalMilliseconds);
        double contentOpacity = Math.Clamp(elapsedMs / fadeMs, 0.0, 1.0);
        double contentOffsetY = (1.0 - eased) * _spec.ContentTravelOffsetDip;

        return new IslandAnimatedFrame(
            (int)Math.Round(_currentX),
            (int)Math.Round(_currentY),
            Math.Max(1, (int)Math.Round(_currentWidth)),
            Math.Max(1, (int)Math.Round(_currentHeight)),
            _currentCornerRadius,
            contentOpacity,
            contentOffsetY,
            IsAnimating: true);
    }

    private static double Lerp(double from, double to, double t) => from + ((to - from) * t);
}
