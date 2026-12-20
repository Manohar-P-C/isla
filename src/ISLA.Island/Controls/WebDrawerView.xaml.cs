using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ISLA.Island.Controls;

/// <summary>
/// Rich presentation panel for <see cref="WebDrawerViewPayload"/> managing pinned web destinations,
/// application shortcuts, and ISLA's optional reversible Quick Dock toggle.
/// </summary>
public sealed partial class WebDrawerView : UserControl
{
    private string _activeSubTab = "web";
    private WebDrawerViewPayload? _lastPayload;
    private IslandThemePalette? _lastPalette;

    public WebDrawerView()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? ActionInvoked;

    public event EventHandler? TextInputInteractionStarted;

    public void Render(WebDrawerViewPayload payload, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(palette);

        _lastPayload = payload;
        _lastPalette = palette;

        SolidColorBrush primary = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondary = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush controlBg = IslandThemeResources.ToBrush(palette.ControlBackground);
        SolidColorBrush controlBorder = IslandThemeResources.ToBrush(palette.ControlBorder);
        SolidColorBrush accent = IslandThemeResources.ToBrush(palette.Accent);

        bool isWebTab = _activeSubTab == "web";
        WebPanel.Visibility = isWebTab ? Visibility.Visible : Visibility.Collapsed;
        PresetsStrip.Visibility = isWebTab ? Visibility.Visible : Visibility.Collapsed;
        AppsPanel.Visibility = isWebTab ? Visibility.Collapsed : Visibility.Visible;

        IslandThemeResources.ApplyControlButtonTheme(WebTabButton, palette, isPrimary: isWebTab);
        IslandThemeResources.ApplyControlButtonTheme(AppsTabButton, palette, isPrimary: !isWebTab);

        QuickDockButton.Content = payload.IsBottomDockEnabled ? "Quick Dock: On" : "Quick Dock: Off";
        IslandThemeResources.ApplyControlButtonTheme(QuickDockButton, palette, isPrimary: payload.IsBottomDockEnabled);

        IslandThemeResources.ApplyControlButtonTheme(PresetGitHubButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(PresetChatGptButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(PresetClaudeButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(PinWebButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(AddShortcutButton, palette, isPrimary: false);

        Style chipStyle = (Style)Resources["IslaActionChipButtonStyle"];

        DestinationsStack.Children.Clear();
        if (payload.Destinations.Count == 0)
        {
            DestinationsStack.Children.Add(BuildEmptyCard("No pinned sites yet. Click '+ GitHub' above or paste any https:// URL to pin in Drawer.", controlBg, controlBorder, secondary));
        }
        else
        {
            foreach (PinnedWebDestination dest in payload.Destinations)
            {
                Border card = new()
                {
                    Background = controlBg,
                    BorderBrush = string.Equals(dest.Url, payload.ActiveDrawerUrl, StringComparison.OrdinalIgnoreCase) ? accent : controlBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(9, 6, 9, 6),
                };

                Grid row = new() { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StackPanel info = new() { Spacing = 1 };
                info.Children.Add(new TextBlock
                {
                    Text = dest.Title,
                    Foreground = primary,
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                info.Children.Add(new TextBlock
                {
                    Text = dest.Url,
                    Foreground = secondary,
                    FontSize = 10,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                StackPanel btns = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                Button openBtn = new()
                {
                    Content = dest.OpenInDrawer ? "Drawer" : "Open",
                    Tag = $"open-web:{dest.Id}",
                    Style = chipStyle,
                    Padding = new Thickness(8, 2, 8, 2),
                };
                IslandThemeResources.ApplyControlButtonTheme(openBtn, palette, isPrimary: true);
                openBtn.Click += OnActionTagClick;

                Button extBtn = new()
                {
                    Content = "Browser",
                    Tag = $"open-external:{dest.Id}",
                    Style = chipStyle,
                    Padding = new Thickness(7, 2, 7, 2),
                };
                IslandThemeResources.ApplyControlButtonTheme(extBtn, palette, isPrimary: false);
                extBtn.Click += OnActionTagClick;

                Button rmBtn = new()
                {
                    Content = "✕",
                    Tag = $"remove-web:{dest.Id}",
                    Style = chipStyle,
                    Padding = new Thickness(6, 2, 6, 2),
                };
                IslandThemeResources.ApplyControlButtonTheme(rmBtn, palette, isPrimary: false);
                rmBtn.Click += OnActionTagClick;

                btns.Children.Add(openBtn);
                btns.Children.Add(extBtn);
                btns.Children.Add(rmBtn);
                Grid.SetColumn(btns, 1);
                row.Children.Add(btns);

                card.Child = row;
                DestinationsStack.Children.Add(card);
            }
        }

        ShortcutsStack.Children.Clear();
        if (payload.Shortcuts.Count == 0)
        {
            ShortcutsStack.Children.Add(BuildEmptyCard("No app shortcuts yet. Enter e.g. 'Notepad' / 'notepad' or an .exe / folder path above.", controlBg, controlBorder, secondary));
        }
        else
        {
            foreach (AppShortcutItem sc in payload.Shortcuts)
            {
                Border card = new()
                {
                    Background = controlBg,
                    BorderBrush = controlBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(9, 6, 9, 6),
                };

                Grid row = new() { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StackPanel info = new() { Spacing = 1 };
                info.Children.Add(new TextBlock
                {
                    Text = sc.Name,
                    Foreground = primary,
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                info.Children.Add(new TextBlock
                {
                    Text = sc.TargetPath,
                    Foreground = secondary,
                    FontSize = 10,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                StackPanel btns = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                Button launchBtn = new()
                {
                    Content = "Launch",
                    Tag = $"launch-shortcut:{sc.Id}",
                    Style = chipStyle,
                    Padding = new Thickness(8, 2, 8, 2),
                };
                IslandThemeResources.ApplyControlButtonTheme(launchBtn, palette, isPrimary: true);
                launchBtn.Click += OnActionTagClick;

                Button rmBtn = new()
                {
                    Content = "✕",
                    Tag = $"remove-shortcut:{sc.Id}",
                    Style = chipStyle,
                    Padding = new Thickness(6, 2, 6, 2),
                };
                IslandThemeResources.ApplyControlButtonTheme(rmBtn, palette, isPrimary: false);
                rmBtn.Click += OnActionTagClick;

                btns.Children.Add(launchBtn);
                btns.Children.Add(rmBtn);
                Grid.SetColumn(btns, 1);
                row.Children.Add(btns);

                card.Child = row;
                ShortcutsStack.Children.Add(card);
            }
        }

        if (!string.IsNullOrWhiteSpace(payload.StatusMessage))
        {
            FeedbackStatusText.Visibility = Visibility.Visible;
            FeedbackStatusText.Foreground = secondary;
            FeedbackStatusText.Text = payload.StatusMessage;
        }
        else
        {
            FeedbackStatusText.Visibility = Visibility.Collapsed;
        }
    }

    private static Border BuildEmptyCard(string text, SolidColorBrush bg, SolidColorBrush border, SolidColorBrush fg) =>
        new()
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8, 10, 8),
            Child = new TextBlock
            {
                Text = text,
                Foreground = fg,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
            },
        };

    private void OnSubTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tab })
        {
            _activeSubTab = tab;
            if (_lastPayload is not null && _lastPalette is not null)
            {
                Render(_lastPayload, _lastPalette);
            }
        }
    }

    private void OnPinWebClick(object sender, RoutedEventArgs e)
    {
        string url = WebUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        string title = WebTitleBox.Text.Trim();
        WebTitleBox.Text = string.Empty;
        WebUrlBox.Text = string.Empty;
        ActionInvoked?.Invoke(this, $"add-web:true|{title}|{url}");
    }

    private void OnAddShortcutClick(object sender, RoutedEventArgs e)
    {
        string name = ShortcutNameBox.Text.Trim();
        string path = ShortcutTargetBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = Path.GetFileNameWithoutExtension(path);
        }

        ShortcutNameBox.Text = string.Empty;
        ShortcutTargetBox.Text = string.Empty;
        ActionInvoked?.Invoke(this, $"add-shortcut:{name}|{path}");
    }

    private void OnActionTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string actionId } && !string.IsNullOrWhiteSpace(actionId))
        {
            ActionInvoked?.Invoke(this, actionId);
        }
    }

    private void OnTextBoxGotFocus(object sender, RoutedEventArgs e) =>
        TextInputInteractionStarted?.Invoke(this, EventArgs.Empty);
}
