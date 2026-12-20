using System.Globalization;
using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ISLA.Island.Controls;

/// <summary>
/// Rich presentation panel for <see cref="GamingMetricsViewPayload"/> surfacing CPU, RAM, GPU,
/// ACPI thermal, DWM display refresh cadence, ISLA footprint, and safe non-invasive boundaries.
/// </summary>
public sealed partial class GamingModuleView : UserControl
{
    public GamingModuleView()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? ActionInvoked;

    public void Render(GamingMetricsViewPayload payload, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(palette);

        SolidColorBrush primary = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondary = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush controlBg = IslandThemeResources.ToBrush(palette.ControlBackground);
        SolidColorBrush controlBorder = IslandThemeResources.ToBrush(palette.ControlBorder);
        SolidColorBrush accent = IslandThemeResources.ToBrush(palette.Accent);

        PauseResumeButton.Content = payload.IsPaused ? "Resume" : "Pause";
        PauseResumeButton.Tag = payload.IsPaused ? "resume" : "pause";
        IslandThemeResources.ApplyControlButtonTheme(PauseResumeButton, palette, isPrimary: payload.IsPaused);
        IslandThemeResources.ApplyControlButtonTheme(SampleNowButton, palette, isPrimary: false);

        IslandThemeResources.ApplyControlButtonTheme(Interval1sButton, palette, isPrimary: payload.SampleIntervalMs == 1000);
        IslandThemeResources.ApplyControlButtonTheme(Interval2sButton, palette, isPrimary: payload.SampleIntervalMs == 2000);
        IslandThemeResources.ApplyControlButtonTheme(Interval5sButton, palette, isPrimary: payload.SampleIntervalMs == 5000);

        StyleCard(CpuCard, controlBg, controlBorder);
        StyleCard(MemoryCard, controlBg, controlBorder);
        StyleCard(GpuCard, controlBg, controlBorder);
        StyleCard(ThermalCard, controlBg, controlBorder);
        StyleCard(BoundaryCard, controlBg, controlBorder);

        CpuHeadingText.Foreground = secondary;
        CpuValueText.Foreground = primary;
        CpuValueText.Text = string.Create(CultureInfo.InvariantCulture, $"{payload.CpuUsagePercent:0.0}%");
        CpuProgressBar.Foreground = accent;
        CpuProgressBar.Value = Math.Clamp(payload.CpuUsagePercent, 0, 100);

        MemoryHeadingText.Foreground = secondary;
        MemoryValueText.Foreground = primary;
        MemoryValueText.Text = string.Create(CultureInfo.InvariantCulture, $"{payload.MemoryUsagePercent:0}%");
        MemoryDetailText.Foreground = secondary;
        MemoryDetailText.Text = string.Create(CultureInfo.InvariantCulture, $"{payload.MemoryUsedGb:0.0} / {payload.MemoryTotalGb:0.0} GB used");

        GpuNameText.Foreground = primary;
        GpuNameText.Text = payload.GpuName;
        GpuValueText.Foreground = payload.GpuUsagePercent.HasValue ? primary : secondary;
        GpuValueText.Text = payload.GpuUsagePercent.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{payload.GpuUsagePercent.Value:0.0}%")
            : "Unavailable";
        GpuMemoryText.Foreground = secondary;
        GpuMemoryText.Text = payload.GpuMemoryUsedMb.HasValue && payload.GpuMemoryTotalMb.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{payload.GpuMemoryUsedMb.Value:0} / {payload.GpuMemoryTotalMb.Value:0} MB ({payload.GpuMemoryKind})")
            : payload.GpuMemoryTotalMb.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"{payload.GpuMemoryTotalMb.Value:0} MB ({payload.GpuMemoryKind})")
                : payload.GpuMemoryKind;
        GpuSourceText.Foreground = secondary;
        GpuSourceText.Text = payload.GpuStatusText;

        ThermalHeadingText.Foreground = primary;
        ThermalValueText.Foreground = payload.ThermalCelsius.HasValue ? primary : secondary;
        ThermalValueText.Text = payload.ThermalCelsius.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{payload.ThermalCelsius.Value:0.0} °C")
            : "Unavailable";
        DwmRefreshText.Foreground = secondary;
        DwmRefreshText.Text = payload.DwmRefreshHz.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"Display DWM · {payload.DwmRefreshHz.Value:0.##} Hz")
            : "Display DWM · Unavailable";
        ThermalSourceText.Foreground = secondary;
        ThermalSourceText.Text = payload.ThermalSourceText;

        string procLabel = string.IsNullOrWhiteSpace(payload.ForegroundProcessName)
            ? "Desktop / Shell"
            : payload.ForegroundProcessName;
        if (payload.IsForegroundProtected)
        {
            procLabel = string.Create(CultureInfo.InvariantCulture, $"{procLabel} (Protected)");
        }

        if (payload.IsOverlaySuppressed)
        {
            procLabel = string.Create(CultureInfo.InvariantCulture, $"{procLabel} · Suppressed");
        }

        ForegroundContextText.Foreground = primary;
        ForegroundContextText.Text = string.Create(CultureInfo.InvariantCulture, $"Focus: {procLabel}");
        FootprintText.Foreground = accent;
        FootprintText.Text = string.Create(CultureInfo.InvariantCulture, $"ISLA {payload.IslaWorkingSetMb:0.0} MB");
        BoundaryNoteText.Foreground = secondary;
        BoundaryNoteText.Text = payload.FpsBoundaryNote;
    }

    private static void StyleCard(Border card, SolidColorBrush background, SolidColorBrush border)
    {
        card.Background = background;
        card.BorderBrush = border;
    }

    private void OnActionTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string actionId } && !string.IsNullOrWhiteSpace(actionId))
        {
            ActionInvoked?.Invoke(this, actionId);
        }
    }
}
