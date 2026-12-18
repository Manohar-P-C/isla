using ISLA.Core.Motion;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class MotionEngineTests
{
    [Fact]
    public void CubicBezierEasingMatchesBoundariesAndSmoothCurves()
    {
        foreach (CubicBezierEasing curve in new[]
        {
            CubicBezierEasing.Linear,
            CubicBezierEasing.DynamicExpand,
            CubicBezierEasing.DynamicCollapse,
            CubicBezierEasing.StandardEaseOut,
        })
        {
            Assert.Equal(0.0, curve.Evaluate(0.0), precision: 6);
            Assert.Equal(0.0, curve.Evaluate(-0.5), precision: 6);
            Assert.Equal(1.0, curve.Evaluate(1.0), precision: 6);
            Assert.Equal(1.0, curve.Evaluate(1.5), precision: 6);

            double prev = 0.0;
            for (int step = 1; step <= 20; step++)
            {
                double val = curve.Evaluate(step / 20.0);
                Assert.True(val >= prev - 1e-6, $"Curve {curve} moved backwards at step {step}: {val} < {prev}");
                Assert.InRange(val, 0.0, 1.0);
                prev = val;
            }
        }

        // DynamicExpand should accelerate quickly early in the curve (> linear progress at t=0.25)
        Assert.True(CubicBezierEasing.DynamicExpand.Evaluate(0.25) > 0.45);
    }

    [Fact]
    public void MidFlightInterruptionReversesFromLiveIntermediateBoundsWithoutJump()
    {
        InterruptibleIslandAnimator animator = new();
        animator.SnapTo(843, 12, 234, 48, 16.0);

        TimeSpan t0 = TimeSpan.Zero;
        animator.TransitionTo(645, 12, 630, 324, 22.0, t0, MotionTokens.ExpandSpec);

        TimeSpan midTime = TimeSpan.FromMilliseconds(90);
        IslandAnimatedFrame expandingFrame = animator.Sample(midTime);
        Assert.True(expandingFrame.IsAnimating);
        Assert.InRange(expandingFrame.Width, 250, 620);
        Assert.InRange(expandingFrame.Height, 60, 315);
        Assert.InRange(expandingFrame.CornerRadiusDip, 16.5, 21.8);

        // Reverse course mid-flight back to collapsed dimensions
        IslandAnimatedFrame interruptedFrame = animator.TransitionTo(
            843, 12, 234, 48, 16.0, midTime, MotionTokens.CollapseSpec);

        Assert.Equal(expandingFrame.Width, interruptedFrame.Width);
        Assert.Equal(expandingFrame.Height, interruptedFrame.Height);
        Assert.Equal(expandingFrame.CornerRadiusDip, interruptedFrame.CornerRadiusDip, precision: 4);

        IslandAnimatedFrame returningFrame = animator.Sample(midTime + TimeSpan.FromMilliseconds(105));
        Assert.True(returningFrame.IsAnimating);
        Assert.True(returningFrame.Width < interruptedFrame.Width);
        Assert.True(returningFrame.Width > 234);

        IslandAnimatedFrame settled = animator.Sample(midTime + MotionTokens.CollapseSpec.Duration + TimeSpan.FromMilliseconds(10));
        Assert.False(settled.IsAnimating);
        Assert.Equal(843, settled.X);
        Assert.Equal(234, settled.Width);
        Assert.Equal(48, settled.Height);
        Assert.Equal(16.0, settled.CornerRadiusDip, precision: 4);
    }

    [Fact]
    public void DuplicateActiveTargetContinuesSmoothlyWithoutResettingProgress()
    {
        InterruptibleIslandAnimator animator = new();
        animator.SnapTo(843, 12, 234, 48, 16.0);
        animator.TransitionTo(645, 12, 630, 324, 22.0, TimeSpan.Zero, MotionTokens.ExpandSpec);

        TimeSpan tMid = TimeSpan.FromMilliseconds(130);
        IslandAnimatedFrame first = animator.Sample(tMid);
        IslandAnimatedFrame duplicate = animator.TransitionTo(645, 12, 630, 324, 22.0, tMid, MotionTokens.ExpandSpec);

        Assert.Equal(first, duplicate);

        IslandAnimatedFrame completed = animator.Sample(TimeSpan.FromMilliseconds(260));
        Assert.False(completed.IsAnimating);
        Assert.Equal(630, completed.Width);
    }

    [Fact]
    public void ReducedMotionSnapsBoundsImmediatelyWithZeroTravelOffset()
    {
        InterruptibleIslandAnimator animator = new();
        animator.SnapTo(843, 12, 234, 48, 16.0);

        MotionTransitionSpec reduced = MotionTokens.ResolveTransition(
            fromArea: 234 * 48,
            toArea: 630 * 324,
            isCompactTransition: false,
            reducedMotion: true);

        IslandAnimatedFrame frame = animator.TransitionTo(645, 12, 630, 324, 22.0, TimeSpan.FromMilliseconds(50), reduced);
        Assert.False(frame.IsAnimating);
        Assert.Equal(630, frame.Width);
        Assert.Equal(324, frame.Height);
        Assert.Equal(0.0, frame.ContentOffsetYDip);
    }
}
