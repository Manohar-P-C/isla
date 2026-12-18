using System.Numerics;
using ISLA.Core.Design;
using ISLA.Core.Island;
using ISLA.Island.Design;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ISLA.Island.Controls;

/// <summary>
/// Reusable status indicator glyph rendering idle, active, loading-pulse, and error states from ISLA design tokens.
/// </summary>
public sealed partial class IslandStatusGlyph : UserControl
{
    private IslandStatusKind _lastStatusKind;
    private bool _lastPulseRunning;

    public IslandStatusGlyph()
    {
        InitializeComponent();
        CoreDotDiameter = IslandDesignTokens.StatusDotCompactDip;
        Unloaded += (_, _) => StopPulseAnimation();
    }

    public double CoreDotDiameter
    {
        get => CoreDot.Width;
        set
        {
            CoreDot.Width = value;
            CoreDot.Height = value;
        }
    }

    public void ApplyState(IslandStatusKind statusKind, IslandThemePalette palette, bool reducedMotion)
    {
        ArgumentNullException.ThrowIfNull(palette);

        Color color = IslandThemeResources.ResolveStatusColor(palette, statusKind);
        SolidColorBrush brush = new(color);

        CoreDot.Fill = brush;
        PulseRing.Stroke = brush;

        bool isError = statusKind == IslandStatusKind.Error;
        ErrorMark.Visibility = isError ? Visibility.Visible : Visibility.Collapsed;
        ErrorMark.Stroke = new SolidColorBrush(IslandThemeResources.ToWinUiColor(palette.AccentForeground));

        bool shouldPulse = !reducedMotion && statusKind is IslandStatusKind.Active or IslandStatusKind.Loading;
        if (shouldPulse && (!_lastPulseRunning || _lastStatusKind != statusKind))
        {
            StartPulseAnimation(statusKind == IslandStatusKind.Loading ? 1.05 : 1.80);
        }
        else if (!shouldPulse && _lastPulseRunning)
        {
            StopPulseAnimation();
        }

        _lastStatusKind = statusKind;
    }

    private void StartPulseAnimation(double secondsPerCycle)
    {
        Visual visual = ElementCompositionPreview.GetElementVisual(PulseRing);
        Compositor compositor = visual.Compositor;
        visual.CenterPoint = new Vector3(7f, 7f, 0f);

        ScalarKeyFrameAnimation opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0.0f, 0.70f);
        opacityAnim.InsertKeyFrame(0.75f, 0.0f);
        opacityAnim.InsertKeyFrame(1.0f, 0.0f);
        opacityAnim.Duration = TimeSpan.FromSeconds(secondsPerCycle);
        opacityAnim.IterationBehavior = AnimationIterationBehavior.Forever;

        Vector3KeyFrameAnimation scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(0.0f, new Vector3(0.60f, 0.60f, 1.0f));
        scaleAnim.InsertKeyFrame(0.75f, new Vector3(1.15f, 1.15f, 1.0f));
        scaleAnim.InsertKeyFrame(1.0f, new Vector3(1.15f, 1.15f, 1.0f));
        scaleAnim.Duration = TimeSpan.FromSeconds(secondsPerCycle);
        scaleAnim.IterationBehavior = AnimationIterationBehavior.Forever;

        visual.StartAnimation(nameof(visual.Opacity), opacityAnim);
        visual.StartAnimation(nameof(visual.Scale), scaleAnim);
        _lastPulseRunning = true;
    }

    private void StopPulseAnimation()
    {
        if (!_lastPulseRunning)
        {
            return;
        }

        Visual visual = ElementCompositionPreview.GetElementVisual(PulseRing);
        visual.StopAnimation(nameof(visual.Opacity));
        visual.StopAnimation(nameof(visual.Scale));
        visual.Opacity = 0f;
        visual.Scale = Vector3.One;
        _lastPulseRunning = false;
    }
}
