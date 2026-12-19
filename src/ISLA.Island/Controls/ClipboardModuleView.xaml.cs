using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace ISLA.Island.Controls;

/// <summary>
/// Rich presentation panel for <see cref="ClipboardViewPayload"/> handling opt-in consent,
/// searchable history list, pinning, copy-back, and clear controls.
/// </summary>
public sealed partial class ClipboardModuleView : UserControl
{
    private bool _isUpdatingSearchBox;

    public ClipboardModuleView()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? ActionInvoked;

    public event EventHandler? TextInputInteractionStarted;

    public void Render(ClipboardViewPayload payload, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(palette);

        SolidColorBrush primaryText = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondaryText = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush controlBg = IslandThemeResources.ToBrush(palette.ControlBackground);
        SolidColorBrush controlBorder = IslandThemeResources.ToBrush(palette.ControlBorder);
        SolidColorBrush accentBrush = IslandThemeResources.ToBrush(palette.Accent);

        if (!payload.HasConsent)
        {
            ConsentPanel.Visibility = Visibility.Visible;
            HistoryRoot.Visibility = Visibility.Collapsed;
            ConsentPanel.Background = controlBg;
            ConsentPanel.BorderBrush = controlBorder;
            ConsentHeadlineText.Foreground = primaryText;
            ConsentBodyText.Foreground = secondaryText;
            IslandThemeResources.ApplyControlButtonTheme(EnableHistoryButton, palette, isPrimary: true);
            return;
        }

        ConsentPanel.Visibility = Visibility.Collapsed;
        HistoryRoot.Visibility = Visibility.Visible;

        if (!string.Equals(SearchBox.Text, payload.SearchQuery, StringComparison.Ordinal))
        {
            _isUpdatingSearchBox = true;
            try
            {
                SearchBox.Text = payload.SearchQuery;
            }
            finally
            {
                _isUpdatingSearchBox = false;
            }
        }

        IslandThemeResources.ApplyControlButtonTheme(ClearUnpinnedButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(RevokeConsentButton, palette, isPrimary: false);
        ClearUnpinnedButton.IsEnabled = payload.TotalCount > 0;

        EntriesStack.Children.Clear();
        if (payload.Items.Count == 0)
        {
            TextBlock emptyText = new()
            {
                Text = string.IsNullOrWhiteSpace(payload.SearchQuery)
                    ? string.Create(CultureInfo.InvariantCulture, $"No entries yet. Copy text, links, or images anywhere on Windows. ({payload.RetentionHours}h / {payload.MaxItems} max)")
                    : string.Create(CultureInfo.InvariantCulture, $"No saved clipboard items matched '{payload.SearchQuery}'."),
                Foreground = secondaryText,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 6, 2, 0),
            };
            EntriesStack.Children.Add(emptyText);
            return;
        }

        foreach (ClipboardEntrySummary entry in payload.Items)
        {
            EntriesStack.Children.Add(BuildEntryCard(entry, palette, primaryText, secondaryText, controlBg, controlBorder, accentBrush));
        }
    }

    private Border BuildEntryCard(
        ClipboardEntrySummary entry,
        IslandThemePalette palette,
        SolidColorBrush primaryText,
        SolidColorBrush secondaryText,
        SolidColorBrush controlBg,
        SolidColorBrush controlBorder,
        SolidColorBrush accentBrush)
    {
        Grid row = new() { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid left = new() { ColumnSpacing = 8 };
        if (entry.ImageBytes is { Length: > 0 })
        {
            left.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            left.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border thumbBorder = new()
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(6),
                BorderBrush = controlBorder,
                BorderThickness = new Thickness(1),
            };
            Image thumbImage = new() { Stretch = Stretch.UniformToFill };
            thumbBorder.Child = thumbImage;
            _ = PopulateThumbnailAsync(thumbImage, entry.ImageBytes);
            left.Children.Add(thumbBorder);

            StackPanel textCol = BuildEntryTextStack(entry, primaryText, secondaryText, accentBrush);
            Grid.SetColumn(textCol, 1);
            left.Children.Add(textCol);
        }
        else
        {
            left.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            left.Children.Add(BuildEntryTextStack(entry, primaryText, secondaryText, accentBrush));
        }

        row.Children.Add(left);

        StackPanel actions = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        Button copyBtn = CreateCompactRowButton("Copy", palette, isPrimary: false);
        copyBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"copy:{entry.Id}");

        Button pinBtn = CreateCompactRowButton(entry.IsPinned ? "Unpin" : "Pin", palette, isPrimary: entry.IsPinned);
        pinBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"pin:{entry.Id}");

        Button delBtn = CreateCompactRowButton("×", palette, isPrimary: false);
        delBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"delete:{entry.Id}");

        actions.Children.Add(copyBtn);
        actions.Children.Add(pinBtn);
        actions.Children.Add(delBtn);

        Grid.SetColumn(actions, 1);
        row.Children.Add(actions);

        return new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(8),
            Background = controlBg,
            BorderBrush = entry.IsPinned ? accentBrush : controlBorder,
            BorderThickness = new Thickness(1),
            Child = row,
        };
    }

    private static StackPanel BuildEntryTextStack(
        ClipboardEntrySummary entry,
        SolidColorBrush primaryText,
        SolidColorBrush secondaryText,
        SolidColorBrush accentBrush)
    {
        StackPanel stack = new() { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };

        TextBlock preview = new()
        {
            Text = entry.PreviewText,
            Foreground = primaryText,
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        string meta = string.IsNullOrWhiteSpace(entry.SourceApp)
            ? string.Create(CultureInfo.InvariantCulture, $"{entry.ContentKind} · {entry.CreatedUtc.LocalDateTime:t}")
            : string.Create(CultureInfo.InvariantCulture, $"{entry.ContentKind} · {entry.SourceApp} · {entry.CreatedUtc.LocalDateTime:t}");

        TextBlock caption = new()
        {
            Text = meta,
            Foreground = string.Equals(entry.ContentKind, "Link", StringComparison.OrdinalIgnoreCase) ? accentBrush : secondaryText,
            FontSize = 10.5,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        stack.Children.Add(preview);
        stack.Children.Add(caption);
        return stack;
    }

    private static Button CreateCompactRowButton(string label, IslandThemePalette palette, bool isPrimary)
    {
        Button btn = new()
        {
            Content = label,
            Padding = new Thickness(7, 2, 7, 2),
            MinHeight = 22,
            MinWidth = 0,
            FontSize = 10.5,
            CornerRadius = new CornerRadius(6),
        };
        IslandThemeResources.ApplyControlButtonTheme(btn, palette, isPrimary);
        return btn;
    }

    private static async Task PopulateThumbnailAsync(Image target, byte[] pngBytes)
    {
        try
        {
            using InMemoryRandomAccessStream stream = new();
            await stream.WriteAsync(pngBytes.AsBuffer());
            stream.Seek(0);
            BitmapImage bitmap = new();
            await bitmap.SetSourceAsync(stream);
            target.Source = bitmap;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Ignore malformed cached preview thumbnail cleanly.
        }
    }

    private void OnGrantConsentClick(object sender, RoutedEventArgs e) => ActionInvoked?.Invoke(this, "grant-consent");

    private void OnRevokeConsentClick(object sender, RoutedEventArgs e) => ActionInvoked?.Invoke(this, "revoke-consent");

    private void OnClearUnpinnedClick(object sender, RoutedEventArgs e) => ActionInvoked?.Invoke(this, "clear-unpinned");

    private void OnSearchBoxPointerPressed(object sender, PointerRoutedEventArgs e) =>
        TextInputInteractionStarted?.Invoke(this, EventArgs.Empty);

    private void OnSearchBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingSearchBox)
        {
            return;
        }

        ActionInvoked?.Invoke(this, $"search:{SearchBox.Text}");
    }
}
