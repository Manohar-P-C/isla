using System.Globalization;
using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ISLA.Island.Controls;

/// <summary>
/// Rich presentation panel for <see cref="NotificationsViewPayload"/> displaying active &amp; historical notifications,
/// Quiet Hours toggle, per-app Mute actions, and Windows notification permission state.
/// </summary>
public sealed partial class NotificationsModuleView : UserControl
{
    public NotificationsModuleView()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? ActionInvoked;

    public void Render(NotificationsViewPayload payload, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(palette);

        SolidColorBrush primary = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondary = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush controlBg = IslandThemeResources.ToBrush(palette.ControlBackground);
        SolidColorBrush controlBorder = IslandThemeResources.ToBrush(palette.ControlBorder);
        SolidColorBrush accent = IslandThemeResources.ToBrush(palette.Accent);

        bool isHistory = string.Equals(payload.FilterMode, "history", StringComparison.OrdinalIgnoreCase);
        IslandThemeResources.ApplyControlButtonTheme(ActiveFilterButton, palette, isPrimary: !isHistory);
        IslandThemeResources.ApplyControlButtonTheme(HistoryFilterButton, palette, isPrimary: isHistory);

        QuietToggleButton.Content = payload.IsQuietHoursActiveNow ? "Quiet On" : "Quiet";
        IslandThemeResources.ApplyControlButtonTheme(QuietToggleButton, palette, isPrimary: payload.IsQuietHoursActiveNow);

        MarkReadOrClearButton.Content = isHistory ? "Clear History" : "Dismiss All";
        MarkReadOrClearButton.Tag = isHistory ? "clear-history" : "dismiss-all";
        MarkReadOrClearButton.IsEnabled = payload.Items.Count > 0;
        IslandThemeResources.ApplyControlButtonTheme(MarkReadOrClearButton, palette, isPrimary: false);

        if (payload.NeedsOsPermission || !payload.IsOsListenerSupported)
        {
            ListenerStatusBanner.Visibility = Visibility.Visible;
            ListenerStatusBanner.Background = controlBg;
            ListenerStatusBanner.BorderBrush = controlBorder;
            ListenerStatusText.Foreground = secondary;
            ListenerStatusText.Text = payload.OsListenerStatusText;
            AllowAccessButton.Visibility = payload.NeedsOsPermission ? Visibility.Visible : Visibility.Collapsed;
            IslandThemeResources.ApplyControlButtonTheme(AllowAccessButton, palette, isPrimary: true);
        }
        else
        {
            ListenerStatusBanner.Visibility = Visibility.Collapsed;
        }

        NotificationsStack.Children.Clear();
        if (payload.Items.Count == 0)
        {
            NotificationsStack.Children.Add(new TextBlock
            {
                Text = isHistory
                    ? "No stored notifications in history yet."
                    : payload.IsQuietHoursActiveNow
                        ? "Quiet Hours active — incoming notifications go straight to History."
                        : "All caught up. Timers, due reminders, and mirrored notifications appear here.",
                Foreground = secondary,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 6, 2, 0),
            });
            return;
        }

        Dictionary<string, bool> mutedMap = payload.AppRules.ToDictionary(r => r.AppKey, r => r.IsMuted, StringComparer.OrdinalIgnoreCase);

        foreach (NotificationItemSummary item in payload.Items)
        {
            bool isAppMuted = mutedMap.TryGetValue(item.SourceAppId, out bool muted) && muted;
            Grid row = new() { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel textCol = new() { Spacing = 1 };
            textCol.Children.Add(new TextBlock
            {
                Text = item.Title,
                Foreground = item.IsDismissed ? secondary : primary,
                FontSize = 11.5,
                FontWeight = item.IsRead ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            string subtitle = string.IsNullOrWhiteSpace(item.Body)
                ? string.Create(CultureInfo.InvariantCulture, $"{item.SourceDisplayName} · {item.CreatedUtc.LocalDateTime:t}")
                : string.Create(CultureInfo.InvariantCulture, $"{item.SourceDisplayName} · {item.CreatedUtc.LocalDateTime:t} — {item.Body}");

            textCol.Children.Add(new TextBlock
            {
                Text = subtitle,
                Foreground = item.IsRead ? secondary : accent,
                FontSize = 10.5,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(textCol);

            StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            Button muteBtn = CreateSmallButton(isAppMuted ? "Unmute" : "Mute", palette, isPrimary: isAppMuted);
            muteBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"toggle-mute-app:{item.SourceAppId}");
            actions.Children.Add(muteBtn);

            Button dismissBtn = CreateSmallButton(item.IsDismissed ? "×" : "Dismiss", palette, isPrimary: false);
            dismissBtn.Click += (_, _) => ActionInvoked?.Invoke(
                this,
                item.IsDismissed ? $"delete:{item.Id}" : $"dismiss:{item.Id}");
            actions.Children.Add(dismissBtn);

            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);

            NotificationsStack.Children.Add(new Border
            {
                Padding = new Thickness(8, 6, 8, 6),
                CornerRadius = new CornerRadius(8),
                Background = controlBg,
                BorderBrush = item.IsRead ? controlBorder : accent,
                BorderThickness = new Thickness(1),
                Child = row,
            });
        }
    }

    private static Button CreateSmallButton(string text, IslandThemePalette palette, bool isPrimary)
    {
        Button btn = new()
        {
            Content = text,
            Padding = new Thickness(7, 2, 7, 2),
            MinHeight = 22,
            MinWidth = 0,
            FontSize = 10.5,
            CornerRadius = new CornerRadius(6),
        };
        IslandThemeResources.ApplyControlButtonTheme(btn, palette, isPrimary);
        return btn;
    }

    private void OnActionTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            ActionInvoked?.Invoke(this, tag);
        }
    }
}
