using System.Globalization;
using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ISLA.Island.Controls;

/// <summary>
/// Rich presentation panel for <see cref="FileShelfViewPayload"/> rendering dropped files/folders,
/// open/reveal/pin/copy-export actions, and live cancelable transfer progress.
/// </summary>
public sealed partial class FileShelfModuleView : UserControl
{
    private bool _isTransferActive;

    public FileShelfModuleView()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? ActionInvoked;

    public event EventHandler? PickFilesRequested;

    public void Render(FileShelfViewPayload payload, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(palette);

        _isTransferActive = payload.IsTransferActive;
        SolidColorBrush primaryText = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondaryText = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush controlBg = IslandThemeResources.ToBrush(palette.ControlBackground);
        SolidColorBrush controlBorder = IslandThemeResources.ToBrush(palette.ControlBorder);
        SolidColorBrush accentBrush = IslandThemeResources.ToBrush(palette.Accent);
        SolidColorBrush errorBrush = IslandThemeResources.ToBrush(palette.StatusError);

        DropBannerBorder.Background = controlBg;
        DropBannerBorder.BorderBrush = controlBorder;
        DropBannerText.Foreground = secondaryText;

        IslandThemeResources.ApplyControlButtonTheme(PickFilesButton, palette, isPrimary: false);
        ClearOrCancelButton.Content = _isTransferActive ? "Cancel" : "Clear";
        ClearOrCancelButton.IsEnabled = _isTransferActive || payload.Items.Count > 0;
        IslandThemeResources.ApplyControlButtonTheme(ClearOrCancelButton, palette, isPrimary: _isTransferActive);

        ShelfStack.Children.Clear();
        if (payload.Items.Count == 0)
        {
            TextBlock emptyText = new()
            {
                Text = "Drop files or folders anywhere onto ISLA, or click Add File to pin quick-access shortcuts.",
                Foreground = secondaryText,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 8, 2, 0),
            };
            ShelfStack.Children.Add(emptyText);
            return;
        }

        foreach (ShelfEntrySummary item in payload.Items)
        {
            ShelfStack.Children.Add(BuildShelfCard(item, payload.IsTransferActive, palette, primaryText, secondaryText, controlBg, controlBorder, accentBrush, errorBrush));
        }
    }

    private Border BuildShelfCard(
        ShelfEntrySummary item,
        bool anyTransferActive,
        IslandThemePalette palette,
        SolidColorBrush primaryText,
        SolidColorBrush secondaryText,
        SolidColorBrush controlBg,
        SolidColorBrush controlBorder,
        SolidColorBrush accentBrush,
        SolidColorBrush errorBrush)
    {
        StackPanel outer = new() { Spacing = 4 };

        Grid row = new() { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel info = new() { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = item.DisplayName,
            Foreground = primaryText,
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        string sizeOrKind = item.IsDirectory ? "Folder" : FormatFileSize(item.ByteSize);
        string statusText = item.ExistsOnDisk
            ? sizeOrKind
            : string.Create(CultureInfo.InvariantCulture, $"{sizeOrKind} · Missing on disk");

        info.Children.Add(new TextBlock
        {
            Text = statusText,
            Foreground = item.ExistsOnDisk ? secondaryText : errorBrush,
            FontSize = 10.5,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        row.Children.Add(info);

        StackPanel buttons = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        Button openBtn = CreateSmallButton("Open", palette, isPrimary: false);
        openBtn.IsEnabled = item.ExistsOnDisk;
        openBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"open:{item.Id}");
        buttons.Children.Add(openBtn);

        Button revealBtn = CreateSmallButton("Reveal", palette, isPrimary: false);
        revealBtn.IsEnabled = item.ExistsOnDisk;
        revealBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"reveal:{item.Id}");
        buttons.Children.Add(revealBtn);

        if (!item.IsDirectory)
        {
            Button copyBtn = CreateSmallButton("Copy", palette, isPrimary: false);
            copyBtn.IsEnabled = item.ExistsOnDisk && !anyTransferActive;
            ToolTipService.SetToolTip(copyBtn, "Save a clean copy into Downloads\\ISLA Shelf");
            copyBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"copy-to-downloads:{item.Id}");
            buttons.Children.Add(copyBtn);
        }

        Button pinBtn = CreateSmallButton(item.IsPinned ? "Unpin" : "Pin", palette, isPrimary: item.IsPinned);
        pinBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"pin:{item.Id}");
        buttons.Children.Add(pinBtn);

        Button removeBtn = CreateSmallButton("×", palette, isPrimary: false);
        ToolTipService.SetToolTip(removeBtn, "Remove from shelf (keeps file on disk)");
        removeBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"remove:{item.Id}");
        buttons.Children.Add(removeBtn);

        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        outer.Children.Add(row);

        if (item.TransferProgress is double progress)
        {
            ProgressBar bar = new()
            {
                Minimum = 0,
                Maximum = 100,
                Value = Math.Clamp(progress * 100.0, 0.0, 100.0),
                Height = 4,
            };
            outer.Children.Add(bar);
        }

        if (!string.IsNullOrWhiteSpace(item.TransferError))
        {
            outer.Children.Add(new TextBlock
            {
                Text = item.TransferError,
                Foreground = errorBrush,
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        return new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(8),
            Background = controlBg,
            BorderBrush = item.IsPinned ? accentBrush : controlBorder,
            BorderThickness = new Thickness(1),
            Child = outer,
        };
    }

    private static Button CreateSmallButton(string text, IslandThemePalette palette, bool isPrimary)
    {
        Button btn = new()
        {
            Content = text,
            Padding = new Thickness(6, 2, 6, 2),
            MinHeight = 22,
            MinWidth = 0,
            FontSize = 10.5,
            CornerRadius = new CornerRadius(6),
        };
        IslandThemeResources.ApplyControlButtonTheme(btn, palette, isPrimary);
        return btn;
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        }

        double kb = bytes / 1024.0;
        if (kb < 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{kb:F1} KB");
        }

        double mb = kb / 1024.0;
        if (mb < 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{mb:F1} MB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{mb / 1024.0:F2} GB");
    }

    private void OnPickFilesClick(object sender, RoutedEventArgs e) => PickFilesRequested?.Invoke(this, EventArgs.Empty);

    private void OnClearOrCancelClick(object sender, RoutedEventArgs e) =>
        ActionInvoked?.Invoke(this, _isTransferActive ? "cancel-transfer" : "clear-unpinned");
}
