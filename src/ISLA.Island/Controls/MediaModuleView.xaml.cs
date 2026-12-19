using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace ISLA.Island.Controls;

/// <summary>
/// Rich presentation panel for <see cref="MediaViewPayload"/> rendering artwork, metadata, seekable timeline,
/// transport controls, and licensed-provider lyrics disclosure.
/// </summary>
public sealed partial class MediaModuleView : UserControl
{
    private bool _isUpdatingSlider;
    private bool _isUserScrubbing;
    private string? _lastArtworkHash;
    private int _artworkLoadVersion;

    public MediaModuleView()
    {
        InitializeComponent();
        ProgressSlider.AddHandler(PointerPressedEvent, new PointerEventHandler(OnProgressSliderPointerPressed), handledEventsToo: true);
    }

    public event EventHandler<string>? ActionInvoked;

    public void Render(MediaViewPayload payload, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(palette);

        SolidColorBrush primaryText = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondaryText = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush controlBg = IslandThemeResources.ToBrush(palette.ControlBackground);
        SolidColorBrush controlBorder = IslandThemeResources.ToBrush(palette.ControlBorder);

        ArtworkFrame.Background = controlBg;
        ArtworkFrame.BorderBrush = controlBorder;
        ArtworkPlaceholderIcon.Foreground = secondaryText;

        SourceAppText.Foreground = IslandThemeResources.ToBrush(palette.Accent);
        SourceAppText.Text = payload.SourceApp ?? string.Empty;
        SourceAppText.Visibility = string.IsNullOrWhiteSpace(payload.SourceApp) ? Visibility.Collapsed : Visibility.Visible;

        TrackTitleText.Foreground = primaryText;
        TrackTitleText.Text = payload.Title;

        TrackSubtitleText.Foreground = secondaryText;
        TrackSubtitleText.Text = string.IsNullOrWhiteSpace(payload.Album)
            ? payload.Artist
            : string.Create(CultureInfo.InvariantCulture, $"{payload.Artist} · {payload.Album}");

        PositionText.Foreground = secondaryText;
        DurationText.Foreground = secondaryText;
        PositionText.Text = FormatDuration(payload.Position);
        DurationText.Text = FormatDuration(payload.Duration);

        double totalSeconds = Math.Max(1.0, payload.Duration.TotalSeconds);
        double clampedPos = Math.Clamp(payload.Position.TotalSeconds, 0.0, totalSeconds);

        ProgressSlider.IsEnabled = payload.CanSeek && payload.Duration > TimeSpan.Zero;
        if (!_isUserScrubbing)
        {
            _isUpdatingSlider = true;
            try
            {
                ProgressSlider.Maximum = totalSeconds;
                ProgressSlider.Value = clampedPos;
            }
            finally
            {
                _isUpdatingSlider = false;
            }
        }

        PreviousButton.IsEnabled = payload.CanPrevious;
        PlayPauseButton.IsEnabled = payload.CanPlayPause;
        PlayPauseButton.Content = payload.IsPlaying ? "Pause" : "Play";
        NextButton.IsEnabled = payload.CanNext;

        IslandThemeResources.ApplyControlButtonTheme(PreviousButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(PlayPauseButton, palette, isPrimary: true);
        IslandThemeResources.ApplyControlButtonTheme(NextButton, palette, isPrimary: false);

        LyricsNoteText.Foreground = secondaryText;
        LyricsNoteText.Text = payload.LyricsNote ?? string.Empty;
        LyricsNoteText.Visibility = string.IsNullOrWhiteSpace(payload.LyricsNote) ? Visibility.Collapsed : Visibility.Visible;

        UpdateArtwork(payload.ArtworkBytes);
    }

    private void UpdateArtwork(byte[]? artworkBytes)
    {
        if (artworkBytes is not { Length: > 0 })
        {
            _lastArtworkHash = null;
            ArtworkImage.Source = null;
            ArtworkImage.Visibility = Visibility.Collapsed;
            ArtworkPlaceholderIcon.Visibility = Visibility.Visible;
            return;
        }

        string hash = Convert.ToHexString(SHA256.HashData(artworkBytes));
        if (string.Equals(hash, _lastArtworkHash, StringComparison.Ordinal))
        {
            return;
        }

        _lastArtworkHash = hash;
        int requestVersion = ++_artworkLoadVersion;
        _ = LoadArtworkAsync(artworkBytes, requestVersion);
    }

    private async Task LoadArtworkAsync(byte[] bytes, int requestVersion)
    {
        try
        {
            using InMemoryRandomAccessStream stream = new();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);

            BitmapImage bitmap = new();
            await bitmap.SetSourceAsync(stream);

            if (requestVersion != _artworkLoadVersion)
            {
                return;
            }

            ArtworkImage.Source = bitmap;
            ArtworkImage.Visibility = Visibility.Visible;
            ArtworkPlaceholderIcon.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ArtworkImage.Visibility = Visibility.Collapsed;
            ArtworkPlaceholderIcon.Visibility = Visibility.Visible;
        }
    }

    private void OnProgressSliderPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (ProgressSlider.IsEnabled)
        {
            _isUserScrubbing = true;
        }
    }

    private void OnProgressSliderPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isUserScrubbing)
        {
            _isUserScrubbing = false;
            EmitSeek(ProgressSlider.Value);
        }
    }

    private void OnProgressSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isUpdatingSlider || !ProgressSlider.IsEnabled)
        {
            return;
        }

        if (_isUserScrubbing)
        {
            PositionText.Text = FormatDuration(TimeSpan.FromSeconds(e.NewValue));
        }
        else
        {
            EmitSeek(e.NewValue);
        }
    }

    private void EmitSeek(double seconds)
    {
        string actionId = string.Create(CultureInfo.InvariantCulture, $"seek:{Math.Max(0, seconds):F2}");
        ActionInvoked?.Invoke(this, actionId);
    }

    private void OnPreviousClick(object sender, RoutedEventArgs e) => ActionInvoked?.Invoke(this, "previous");

    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => ActionInvoked?.Invoke(this, "play-pause");

    private void OnNextClick(object sender, RoutedEventArgs e) => ActionInvoked?.Invoke(this, "next");

    private static string FormatDuration(TimeSpan value)
    {
        if (value <= TimeSpan.Zero)
        {
            return "0:00";
        }

        return value.TotalHours >= 1.0
            ? value.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : value.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }
}
