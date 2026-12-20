using System.Globalization;
using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace ISLA.Island.Controls;

/// <summary>
/// Rich presentation panel for <see cref="SystemControlsViewPayload"/> exposing verified audio volume,
/// microphone mute, display brightness, Wi-Fi/Bluetooth radios, and honest Windows Settings shortcuts.
/// </summary>
public sealed partial class SystemControlsModuleView : UserControl
{
    private bool _isUpdatingControls;
    private int _renderedVolume = -1;
    private int _renderedBrightness = -1;

    public SystemControlsModuleView()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? ActionInvoked;

    public void Render(SystemControlsViewPayload payload, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(palette);

        SolidColorBrush primary = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondary = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush controlBg = IslandThemeResources.ToBrush(palette.ControlBackground);
        SolidColorBrush controlBorder = IslandThemeResources.ToBrush(palette.ControlBorder);
        SolidColorBrush accent = IslandThemeResources.ToBrush(palette.Accent);

        _isUpdatingControls = true;
        try
        {
            StyleCard(VolumeCard, controlBg, controlBorder);
            StyleCard(MicCard, controlBg, controlBorder);
            StyleCard(BrightnessCard, controlBg, controlBorder);
            StyleCard(RadiosAndLinksCard, controlBg, controlBorder);

            OutputDeviceText.Foreground = primary;
            OutputDeviceText.Text = payload.OutputDeviceName;
            VolumeValueText.Foreground = secondary;
            VolumeValueText.Text = payload.HasOutputAudio
                ? (payload.IsOutputMuted
                    ? "Muted"
                    : string.Create(CultureInfo.InvariantCulture, $"{payload.VolumePercent}%"))
                : "Unavailable";

            OutputMuteButton.Content = payload.IsOutputMuted ? "Unmute" : "Mute";
            OutputMuteButton.IsEnabled = payload.HasOutputAudio;
            IslandThemeResources.ApplyControlButtonTheme(OutputMuteButton, palette, isPrimary: payload.IsOutputMuted);

            _renderedVolume = payload.VolumePercent;
            VolumeSlider.IsEnabled = payload.HasOutputAudio;
            VolumeSlider.Value = payload.VolumePercent;

            MicDeviceText.Foreground = primary;
            MicDeviceText.Text = payload.MicrophoneName;
            MicStatusText.Foreground = secondary;
            MicStatusText.Text = !payload.HasMicrophone
                ? "No capture endpoint detected"
                : payload.IsMicrophoneMuted
                    ? "Microphone muted at Windows endpoint"
                    : payload.IsMicrophoneInUse ? "Active capture session detected" : "Microphone ready";

            MicLivePill.Visibility = payload.HasMicrophone && payload.IsMicrophoneInUse && !payload.IsMicrophoneMuted
                ? Visibility.Visible
                : Visibility.Collapsed;
            MicLivePill.Background = accent;
            MicLivePillText.Foreground = IslandThemeResources.ToBrush(palette.AccentForeground);

            MicMuteButton.Content = payload.IsMicrophoneMuted ? "Unmute Mic" : "Mute Mic";
            MicMuteButton.IsEnabled = payload.HasMicrophone;
            IslandThemeResources.ApplyControlButtonTheme(MicMuteButton, palette, isPrimary: payload.IsMicrophoneMuted);

            BrightnessStatusText.Foreground = payload.CanAdjustBrightness ? primary : secondary;
            BrightnessStatusText.Text = payload.BrightnessStatusText;
            BrightnessSlider.IsEnabled = payload.CanAdjustBrightness;
            int brightVal = payload.BrightnessPercent ?? 0;
            _renderedBrightness = brightVal;
            BrightnessSlider.Value = brightVal;

            WifiButton.Content = payload.HasWifiRadio
                ? (payload.IsWifiOn ? "Wi-Fi: On" : "Wi-Fi: Off")
                : "Wi-Fi: N/A";
            WifiButton.IsEnabled = payload.HasWifiRadio && payload.IsRadiosAllowed;
            IslandThemeResources.ApplyControlButtonTheme(WifiButton, palette, isPrimary: payload.HasWifiRadio && payload.IsWifiOn);

            BluetoothButton.Content = payload.HasBluetoothRadio
                ? (payload.IsBluetoothOn ? "BT: On" : "BT: Off")
                : "BT: N/A";
            BluetoothButton.IsEnabled = payload.HasBluetoothRadio && payload.IsRadiosAllowed;
            IslandThemeResources.ApplyControlButtonTheme(BluetoothButton, palette, isPrimary: payload.HasBluetoothRadio && payload.IsBluetoothOn);

            IslandThemeResources.ApplyControlButtonTheme(RefreshButton, palette, isPrimary: false);
            RadioStatusText.Foreground = secondary;
            RadioStatusText.Text = payload.RadioAccessStatusText;

            IslandThemeResources.ApplyControlButtonTheme(NightLightButton, palette, isPrimary: false);
            IslandThemeResources.ApplyControlButtonTheme(FocusSettingsButton, palette, isPrimary: false);
            IslandThemeResources.ApplyControlButtonTheme(SnipButton, palette, isPrimary: false);
            IslandThemeResources.ApplyControlButtonTheme(SoundSettingsButton, palette, isPrimary: false);

            if (!string.IsNullOrWhiteSpace(payload.StatusMessage))
            {
                FeedbackStatusText.Visibility = Visibility.Visible;
                FeedbackStatusText.Foreground = accent;
                FeedbackStatusText.Text = payload.StatusMessage;
            }
            else
            {
                FeedbackStatusText.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _isUpdatingControls = false;
        }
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

    private void OnVolumeSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isUpdatingControls)
        {
            return;
        }

        int value = Math.Clamp((int)Math.Round(e.NewValue), 0, 100);
        if (value == _renderedVolume)
        {
            return;
        }

        _renderedVolume = value;
        VolumeValueText.Text = string.Create(CultureInfo.InvariantCulture, $"{value}%");
        ActionInvoked?.Invoke(this, string.Create(CultureInfo.InvariantCulture, $"set-volume:{value}"));
    }

    private void OnBrightnessSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isUpdatingControls)
        {
            return;
        }

        int value = Math.Clamp((int)Math.Round(e.NewValue), 0, 100);
        if (value == _renderedBrightness)
        {
            return;
        }

        _renderedBrightness = value;
        BrightnessStatusText.Text = string.Create(CultureInfo.InvariantCulture, $"Brightness · {value}%");
        ActionInvoked?.Invoke(this, string.Create(CultureInfo.InvariantCulture, $"set-brightness:{value}"));
    }
}
