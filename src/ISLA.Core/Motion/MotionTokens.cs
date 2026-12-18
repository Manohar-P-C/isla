namespace ISLA.Core.Motion;

/// <summary>
/// Evaluates a standard CSS-style cubic-bezier timing curve (0,0)-(x1,y1)-(x2,y2)-(1,1) deterministically.
/// </summary>
public readonly record struct CubicBezierEasing(double X1, double Y1, double X2, double Y2)
{
    public static CubicBezierEasing Linear { get; } = new(0.0, 0.0, 1.0, 1.0);
    public static CubicBezierEasing DynamicExpand { get; } = new(0.22, 1.00, 0.36, 1.00);
    public static CubicBezierEasing DynamicCollapse { get; } = new(0.40, 0.00, 0.20, 1.00);
    public static CubicBezierEasing StandardEaseOut { get; } = new(0.25, 0.90, 0.30, 1.00);

    public double Evaluate(double progress)
    {
        if (double.IsNaN(progress) || progress <= 0.0)
        {
            return 0.0;
        }

        if (progress >= 1.0)
        {
            return 1.0;
        }

        double t = SolveCurveTForX(progress);
        return SampleCurve(Y1, Y2, t);
    }

    private double SolveCurveTForX(double x)
    {
        double low = 0.0;
        double high = 1.0;
        double t = x;

        for (int i = 0; i < 8; i++)
        {
            double xEstimate = SampleCurve(X1, X2, t) - x;
            if (Math.Abs(xEstimate) < 1e-6)
            {
                return t;
            }

            if (xEstimate < 0.0)
            {
                low = t;
            }
            else
            {
                high = t;
            }

            double derivative = SampleDerivative(X1, X2, t);
            if (Math.Abs(derivative) > 1e-6)
            {
                double next = t - (xEstimate / derivative);
                if (next > low && next < high)
                {
                    t = next;
                    continue;
                }
            }

            t = (low + high) * 0.5;
        }

        return t;
    }

    private static double SampleCurve(double p1, double p2, double t)
    {
        double invT = 1.0 - t;
        return (3.0 * invT * invT * t * p1) + (3.0 * invT * t * t * p2) + (t * t * t);
    }

    private static double SampleDerivative(double p1, double p2, double t)
    {
        double invT = 1.0 - t;
        return (3.0 * invT * invT * p1) + (6.0 * invT * t * (p2 - p1)) + (3.0 * t * t * (1.0 - p2));
    }
}

/// <summary>
/// Parameters describing an animated or reduced-motion transition for an island state change.
/// </summary>
public sealed record MotionTransitionSpec(
    TimeSpan Duration,
    CubicBezierEasing Easing,
    TimeSpan ContentFadeDuration,
    double ContentTravelOffsetDip,
    double HoverScaleFactor,
    double PressedScaleFactor)
{
    public bool IsReducedMotion => Duration <= TimeSpan.Zero;
}

/// <summary>
/// Central catalog of reusable animation timing and curve presets for ISLA transitions.
/// </summary>
public static class MotionTokens
{
    public static MotionTransitionSpec ExpandSpec { get; } = new(
        Duration: TimeSpan.FromMilliseconds(260),
        Easing: CubicBezierEasing.DynamicExpand,
        ContentFadeDuration: TimeSpan.FromMilliseconds(140),
        ContentTravelOffsetDip: -6.0,
        HoverScaleFactor: 1.015,
        PressedScaleFactor: 0.985);

    public static MotionTransitionSpec CollapseSpec { get; } = new(
        Duration: TimeSpan.FromMilliseconds(210),
        Easing: CubicBezierEasing.DynamicCollapse,
        ContentFadeDuration: TimeSpan.FromMilliseconds(120),
        ContentTravelOffsetDip: 0.0,
        HoverScaleFactor: 1.015,
        PressedScaleFactor: 0.985);

    public static MotionTransitionSpec CompactShiftSpec { get; } = new(
        Duration: TimeSpan.FromMilliseconds(200),
        Easing: CubicBezierEasing.StandardEaseOut,
        ContentFadeDuration: TimeSpan.FromMilliseconds(130),
        ContentTravelOffsetDip: -3.0,
        HoverScaleFactor: 1.015,
        PressedScaleFactor: 0.985);

    public static MotionTransitionSpec ReducedMotionSpec { get; } = new(
        Duration: TimeSpan.Zero,
        Easing: CubicBezierEasing.Linear,
        ContentFadeDuration: TimeSpan.FromMilliseconds(90),
        ContentTravelOffsetDip: 0.0,
        HoverScaleFactor: 1.0,
        PressedScaleFactor: 1.0);

    public static TimeSpan FeedbackDuration => TimeSpan.FromMilliseconds(110);

    public static MotionTransitionSpec ResolveTransition(
        double fromArea,
        double toArea,
        bool isCompactTransition,
        bool reducedMotion)
    {
        if (reducedMotion)
        {
            return ReducedMotionSpec;
        }

        if (isCompactTransition)
        {
            return CompactShiftSpec;
        }

        return toArea >= fromArea ? ExpandSpec : CollapseSpec;
    }
}
