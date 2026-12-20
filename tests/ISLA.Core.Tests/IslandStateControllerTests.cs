using ISLA.Core.Island;
using ISLA.Core.Settings;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class IslandStateControllerTests
{
    [Fact]
    public void HoverClickAndEscapeTransitionsFollowExpectedLifecycle()
    {
        IslandStateController controller = new(new IslandShellSettings
        {
            IsEnabled = true,
            HoverToExpand = true,
        });

        Assert.Equal(IslandVisualState.Collapsed, controller.Current.VisualState);

        controller.OnPointerEntered();
        controller.OnHoverOpenDelayElapsed();
        Assert.Equal(IslandVisualState.Expanded, controller.Current.VisualState);
        Assert.False(controller.Current.IsPinnedExpanded);

        controller.OnPointerExited();
        controller.OnHoverCloseDelayElapsed();
        Assert.Equal(IslandVisualState.Collapsed, controller.Current.VisualState);

        controller.ToggleExpanded(fromKeyboard: true);
        Assert.Equal(IslandVisualState.Expanded, controller.Current.VisualState);
        Assert.True(controller.Current.IsPinnedExpanded);
        Assert.True(controller.Current.IsKeyboardFocused);

        // Hover exit does not collapse while pinned
        controller.OnPointerExited();
        controller.OnHoverCloseDelayElapsed();
        Assert.Equal(IslandVisualState.Expanded, controller.Current.VisualState);

        controller.Dismiss();
        Assert.Equal(IslandVisualState.Collapsed, controller.Current.VisualState);
        Assert.False(controller.Current.IsPinnedExpanded);
        Assert.False(controller.Current.IsKeyboardFocused);
    }

    [Fact]
    public void FullscreenAndAutoHideStatesBehaveAccordingToSettings()
    {
        IslandStateController controller = new(new IslandShellSettings
        {
            IsEnabled = true,
            AutoHideWhenIdle = true,
            FullscreenBehavior = FullscreenBehavior.KeepCompact,
        });

        Assert.Equal(IslandVisualState.Hidden, controller.Current.VisualState);

        controller.SetTopEdgeTrigger(true);
        Assert.Equal(IslandVisualState.Collapsed, controller.Current.VisualState);

        controller.SetTopEdgeTrigger(false);
        Assert.Equal(IslandVisualState.Hidden, controller.Current.VisualState);

        controller.SetStatus(IslandStatusKind.Loading, "Checking...", "Checking for updates");
        Assert.Equal(IslandVisualState.Compact, controller.Current.VisualState);

        controller.UpdateFullscreenState(true);
        Assert.Equal(IslandVisualState.Compact, controller.Current.VisualState);

        controller.UpdateSettings(new IslandShellSettings
        {
            IsEnabled = true,
            FullscreenBehavior = FullscreenBehavior.Hide,
        });
        Assert.Equal(IslandVisualState.Hidden, controller.Current.VisualState);
    }

    [Fact]
    public void SizePresetsScaleIslandDimensionsPredictably()
    {
        IslandStateController compact = new(new IslandShellSettings { SizePreset = IslandSizePreset.Compact });
        IslandStateController standard = new(new IslandShellSettings { SizePreset = IslandSizePreset.Standard });
        IslandStateController large = new(new IslandShellSettings { SizePreset = IslandSizePreset.Large });

        Assert.True(compact.Current.TargetWidthDip < standard.Current.TargetWidthDip);
        Assert.True(standard.Current.TargetWidthDip < large.Current.TargetWidthDip);
        Assert.True(compact.Current.TargetHeightDip >= 30.0);

        large.ToggleExpanded(fromKeyboard: false);
        standard.ToggleExpanded(fromKeyboard: false);
        Assert.True(large.Current.TargetWidthDip > standard.Current.TargetWidthDip);
        Assert.True(large.Current.TargetHeightDip > standard.Current.TargetHeightDip);
    }
}
