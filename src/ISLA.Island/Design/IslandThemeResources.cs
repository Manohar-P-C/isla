using System.Numerics;
using ISLA.Core.Design;
using ISLA.Core.Island;
using ISLA.Core.Motion;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ISLA.Island.Design;

/// <summary>
/// Materializes <see cref="IslandThemePalette"/> design tokens into WinUI 3 brushes and reusable control states.
/// </summary>
public static class IslandThemeResources
{
    public static Color ToWinUiColor(IslaColor color) => ColorHelper.FromArgb(color.A, color.R, color.G, color.B);

    public static SolidColorBrush ToBrush(IslaColor color) => new(ToWinUiColor(color));

    public static Color ResolveStatusColor(IslandThemePalette palette, IslandStatusKind statusKind)
    {
        ArgumentNullException.ThrowIfNull(palette);
        return ToWinUiColor(statusKind switch
        {
            IslandStatusKind.Active => palette.StatusActive,
            IslandStatusKind.Loading => palette.StatusLoading,
            IslandStatusKind.Error => palette.StatusError,
            _ => palette.StatusIdle,
        });
    }

    public static void ApplyControlButtonTheme(Button button, IslandThemePalette palette, bool isPrimary)
    {
        ArgumentNullException.ThrowIfNull(button);
        ArgumentNullException.ThrowIfNull(palette);

        SolidColorBrush bg = isPrimary ? ToBrush(palette.Accent) : ToBrush(palette.ControlBackground);
        SolidColorBrush hoverBg = isPrimary
            ? ToBrush(palette.Accent.WithOpacity(0.90))
            : ToBrush(palette.ControlHoverBackground);
        SolidColorBrush pressedBg = isPrimary
            ? ToBrush(palette.Accent.WithOpacity(0.78))
            : ToBrush(palette.ControlPressedBackground);

        SolidColorBrush fg = isPrimary ? ToBrush(palette.AccentForeground) : ToBrush(palette.PrimaryText);
        SolidColorBrush border = isPrimary ? ToBrush(palette.Accent) : ToBrush(palette.ControlBorder);

        button.Background = bg;
        button.Foreground = fg;
        button.BorderBrush = border;
        button.BorderThickness = new Thickness(palette.StrokeThicknessDip);

        button.Resources["ButtonBackground"] = bg;
        button.Resources["ButtonBackgroundPointerOver"] = hoverBg;
        button.Resources["ButtonBackgroundPressed"] = pressedBg;
        button.Resources["ButtonForeground"] = fg;
        button.Resources["ButtonForegroundPointerOver"] = fg;
        button.Resources["ButtonForegroundPressed"] = fg;
        button.Resources["ButtonBorderBrush"] = border;
        button.Resources["ButtonBorderBrushPointerOver"] = border;
        button.Resources["ButtonBorderBrushPressed"] = border;
    }

    public static void AnimateScaleFeedback(UIElement element, float targetScale, bool reducedMotion)
    {
        ArgumentNullException.ThrowIfNull(element);

        Visual visual = ElementCompositionPreview.GetElementVisual(element);
        Vector2 size = visual.Size;
        if (size.X > 0f && size.Y > 0f)
        {
            visual.CenterPoint = new Vector3(size.X * 0.5f, size.Y * 0.5f, 0f);
        }

        Vector3 target = new(targetScale, targetScale, 1.0f);
        if (reducedMotion)
        {
            visual.StopAnimation(nameof(visual.Scale));
            visual.Scale = target;
            return;
        }

        Compositor compositor = visual.Compositor;
        Vector3KeyFrameAnimation anim = compositor.CreateVector3KeyFrameAnimation();
        CubicBezierEasing ease = CubicBezierEasing.StandardEaseOut;
        CompositionEasingFunction easing = compositor.CreateCubicBezierEasingFunction(
            new Vector2((float)ease.X1, (float)ease.Y1),
            new Vector2((float)ease.X2, (float)ease.Y2));
        anim.InsertKeyFrame(1.0f, target, easing);
        anim.Duration = MotionTokens.FeedbackDuration;
        visual.StartAnimation(nameof(visual.Scale), anim);
    }
}
