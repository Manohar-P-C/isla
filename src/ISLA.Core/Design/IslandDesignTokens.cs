using System.Globalization;

namespace ISLA.Core.Design;

/// <summary>
/// Built-in visual appearance themes for the ISLA floating island shell.
/// </summary>
public enum IslandThemePreset
{
    ObsidianDark,
    MidnightGlass,
    SlateFrosted,
    HighContrast,
}

/// <summary>
/// Framework-agnostic ARGB color value with WCAG contrast and opacity helpers.
/// </summary>
public readonly record struct IslaColor(byte A, byte R, byte G, byte B)
{
    public IslaColor WithAlpha(byte alpha) => new(alpha, R, G, B);

    public IslaColor WithOpacity(double opacity)
    {
        double clamped = Math.Clamp(opacity, 0.0, 1.0);
        byte scaledAlpha = (byte)Math.Round(A * clamped);
        return new IslaColor(scaledAlpha, R, G, B);
    }

    public static IslaColor ParseHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            throw new FormatException("Color hex value cannot be null or whitespace.");
        }

        ReadOnlySpan<char> span = hex.AsSpan().Trim();
        if (span.StartsWith("#", StringComparison.Ordinal))
        {
            span = span[1..];
        }

        return span.Length switch
        {
            6 => new IslaColor(
                255,
                byte.Parse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture)),
            8 => new IslaColor(
                byte.Parse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(span[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture)),
            _ => throw new FormatException($"Unsupported color hex format '{hex}'. Expected #RRGGBB or #AARRGGBB."),
        };
    }

    public string ToHex() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";

    public double RelativeLuminance()
    {
        static double Linearize(byte channel)
        {
            double srgb = channel / 255.0;
            return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linearize(R)) + (0.7152 * Linearize(G)) + (0.0722 * Linearize(B));
    }

    public double ContrastRatioAgainst(IslaColor background)
    {
        double l1 = RelativeLuminance();
        double l2 = background.RelativeLuminance();
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }
}

/// <summary>
/// Shared typographic scale token for ISLA surfaces.
/// </summary>
public sealed record IslandTypographyToken(double FontSizeDip, int FontWeight, double LineHeightDip);

/// <summary>
/// Resolved semantic palette for rendering the ISLA island and reusable controls under a specific theme preset.
/// </summary>
public sealed record IslandThemePalette(
    IslandThemePreset Preset,
    string DisplayName,
    IslaColor SurfaceBackground,
    IslaColor SurfaceBorder,
    IslaColor ElevatedCardBackground,
    IslaColor ElevatedCardBorder,
    IslaColor ControlBackground,
    IslaColor ControlHoverBackground,
    IslaColor ControlPressedBackground,
    IslaColor ControlBorder,
    IslaColor PrimaryText,
    IslaColor SecondaryText,
    IslaColor MutedText,
    IslaColor Accent,
    IslaColor AccentForeground,
    IslaColor StatusIdle,
    IslaColor StatusActive,
    IslaColor StatusLoading,
    IslaColor StatusError,
    double StrokeThicknessDip);

/// <summary>
/// Central design-token catalog matching ISLA Milestone 3 baseline geometry, typography, spacing, and themes.
/// </summary>
public static class IslandDesignTokens
{
    public const double MinSurfaceOpacity = 0.80;
    public const double DefaultSurfaceOpacity = 0.95;
    public const double MaxSurfaceOpacity = 1.00;

    // 4 DIP base spacing grid
    public const double SpaceXs = 4.0;
    public const double SpaceSm = 8.0;
    public const double SpaceMd = 12.0;
    public const double SpaceLg = 16.0;
    public const double SpaceXl = 20.0;
    public const double SpaceXxl = 24.0;

    // Corner radii
    public const double RadiusCollapsedPill = 16.0;
    public const double RadiusCompactPill = 18.0;
    public const double RadiusExpandedCard = 22.0;
    public const double RadiusInnerCard = 12.0;
    public const double RadiusControlPill = 8.0;

    // Iconography and indicator dimensions
    public const double InlineIconSizeDip = 14.0;
    public const double IconStrokeThicknessDip = 1.5;
    public const double StatusDotCompactDip = 8.0;
    public const double StatusDotExpandedDip = 9.0;

    // Typography ramp
    public static IslandTypographyToken ExpandedHeadlineTypography { get; } = new(14.0, 600, 18.0);
    public static IslandTypographyToken CompactLabelTypography { get; } = new(12.5, 600, 16.0);
    public static IslandTypographyToken BodyTypography { get; } = new(12.0, 400, 18.0);
    public static IslandTypographyToken ActionButtonTypography { get; } = new(11.5, 500, 15.0);
    public static IslandTypographyToken CaptionTypography { get; } = new(11.0, 400, 16.0);

    // Shared semantic status colors
    public static IslaColor StatusIdleColor { get; } = IslaColor.ParseHex("#FF38BDF8");
    public static IslaColor StatusActiveColor { get; } = IslaColor.ParseHex("#FF34D399");
    public static IslaColor StatusLoadingColor { get; } = IslaColor.ParseHex("#FFF59E0B");
    public static IslaColor StatusErrorColor { get; } = IslaColor.ParseHex("#FFF87171");

    public static double ClampSurfaceOpacity(double opacity)
    {
        if (double.IsNaN(opacity) || double.IsInfinity(opacity))
        {
            return DefaultSurfaceOpacity;
        }

        return Math.Clamp(opacity, MinSurfaceOpacity, MaxSurfaceOpacity);
    }

    public static IReadOnlyList<IslandThemePreset> AllPresets { get; } =
    [
        IslandThemePreset.ObsidianDark,
        IslandThemePreset.MidnightGlass,
        IslandThemePreset.SlateFrosted,
        IslandThemePreset.HighContrast,
    ];

    public static IslandThemePalette ResolvePalette(IslandThemePreset preset, double surfaceOpacity = DefaultSurfaceOpacity)
    {
        double clampedOpacity = ClampSurfaceOpacity(surfaceOpacity);
        byte surfaceAlpha = (byte)Math.Round(255.0 * clampedOpacity);

        return preset switch
        {
            IslandThemePreset.MidnightGlass => new IslandThemePalette(
                Preset: IslandThemePreset.MidnightGlass,
                DisplayName: "Midnight Glass",
                SurfaceBackground: IslaColor.ParseHex("#0A1628").WithAlpha(surfaceAlpha),
                SurfaceBorder: IslaColor.ParseHex("#477DD3FC"),
                ElevatedCardBackground: IslaColor.ParseHex("#1F38BDF8"),
                ElevatedCardBorder: IslaColor.ParseHex("#2E7DD3FC"),
                ControlBackground: IslaColor.ParseHex("#247DD3FC"),
                ControlHoverBackground: IslaColor.ParseHex("#387DD3FC"),
                ControlPressedBackground: IslaColor.ParseHex("#4A7DD3FC"),
                ControlBorder: IslaColor.ParseHex("#337DD3FC"),
                PrimaryText: IslaColor.ParseHex("#FFF0F9FF"),
                SecondaryText: IslaColor.ParseHex("#FFBAE6FD"),
                MutedText: IslaColor.ParseHex("#FF7DD3FC"),
                Accent: IslaColor.ParseHex("#FF60A5FA"),
                AccentForeground: IslaColor.ParseHex("#FF061224"),
                StatusIdle: StatusIdleColor,
                StatusActive: StatusActiveColor,
                StatusLoading: StatusLoadingColor,
                StatusError: StatusErrorColor,
                StrokeThicknessDip: 1.0),

            IslandThemePreset.SlateFrosted => new IslandThemePalette(
                Preset: IslandThemePreset.SlateFrosted,
                DisplayName: "Slate Frosted",
                SurfaceBackground: IslaColor.ParseHex("#1E2430").WithAlpha(surfaceAlpha),
                SurfaceBorder: IslaColor.ParseHex("#3DE2E8F0"),
                ElevatedCardBackground: IslaColor.ParseHex("#1FFFFFFF"),
                ElevatedCardBorder: IslaColor.ParseHex("#26E2E8F0"),
                ControlBackground: IslaColor.ParseHex("#22FFFFFF"),
                ControlHoverBackground: IslaColor.ParseHex("#36FFFFFF"),
                ControlPressedBackground: IslaColor.ParseHex("#48FFFFFF"),
                ControlBorder: IslaColor.ParseHex("#2CE2E8F0"),
                PrimaryText: IslaColor.ParseHex("#FFFFFFFF"),
                SecondaryText: IslaColor.ParseHex("#FFE2E8F0"),
                MutedText: IslaColor.ParseHex("#FFCBD5E1"),
                Accent: IslaColor.ParseHex("#FF818CF8"),
                AccentForeground: IslaColor.ParseHex("#FF0F172A"),
                StatusIdle: StatusIdleColor,
                StatusActive: StatusActiveColor,
                StatusLoading: StatusLoadingColor,
                StatusError: StatusErrorColor,
                StrokeThicknessDip: 1.0),

            IslandThemePreset.HighContrast => new IslandThemePalette(
                Preset: IslandThemePreset.HighContrast,
                DisplayName: "High Contrast",
                SurfaceBackground: IslaColor.ParseHex("#FF000000"),
                SurfaceBorder: IslaColor.ParseHex("#FFFFFFFF"),
                ElevatedCardBackground: IslaColor.ParseHex("#FF141414"),
                ElevatedCardBorder: IslaColor.ParseHex("#FFD4D4D8"),
                ControlBackground: IslaColor.ParseHex("#FF1E1E1E"),
                ControlHoverBackground: IslaColor.ParseHex("#FF323232"),
                ControlPressedBackground: IslaColor.ParseHex("#FF4A4A4A"),
                ControlBorder: IslaColor.ParseHex("#FFFFFFFF"),
                PrimaryText: IslaColor.ParseHex("#FFFFFFFF"),
                SecondaryText: IslaColor.ParseHex("#FFF4F4F5"),
                MutedText: IslaColor.ParseHex("#FFE4E4E7"),
                Accent: IslaColor.ParseHex("#FFFACC15"),
                AccentForeground: IslaColor.ParseHex("#FF000000"),
                StatusIdle: IslaColor.ParseHex("#FF38BDF8"),
                StatusActive: IslaColor.ParseHex("#FF4ADE80"),
                StatusLoading: IslaColor.ParseHex("#FFFACC15"),
                StatusError: IslaColor.ParseHex("#FFFF6B6B"),
                StrokeThicknessDip: 1.5),

            _ => new IslandThemePalette(
                Preset: IslandThemePreset.ObsidianDark,
                DisplayName: "Obsidian Dark",
                SurfaceBackground: IslaColor.ParseHex("#0E131B").WithAlpha(surfaceAlpha),
                SurfaceBorder: IslaColor.ParseHex("#33FFFFFF"),
                ElevatedCardBackground: IslaColor.ParseHex("#18FFFFFF"),
                ElevatedCardBorder: IslaColor.ParseHex("#1FFFFFFF"),
                ControlBackground: IslaColor.ParseHex("#1CFFFFFF"),
                ControlHoverBackground: IslaColor.ParseHex("#2CFFFFFF"),
                ControlPressedBackground: IslaColor.ParseHex("#3DFFFFFF"),
                ControlBorder: IslaColor.ParseHex("#26FFFFFF"),
                PrimaryText: IslaColor.ParseHex("#FFF8FAFC"),
                SecondaryText: IslaColor.ParseHex("#FFCBD5E1"),
                MutedText: IslaColor.ParseHex("#FF94A3B8"),
                Accent: IslaColor.ParseHex("#FF38BDF8"),
                AccentForeground: IslaColor.ParseHex("#FF09111A"),
                StatusIdle: StatusIdleColor,
                StatusActive: StatusActiveColor,
                StatusLoading: StatusLoadingColor,
                StatusError: StatusErrorColor,
                StrokeThicknessDip: 1.0),
        };
    }
}
