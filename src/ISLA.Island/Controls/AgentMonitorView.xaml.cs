using System.Globalization;
using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace ISLA.Island.Controls;

/// <summary>
/// Rich presentation panel for <see cref="AgentMonitorViewPayload"/> displaying authorized agent statuses,
/// source attribution, freshness age, missing/stale/malformed degradation, and loopback script webhook controls.
/// </summary>
public sealed partial class AgentMonitorView : UserControl
{
    private string? _lastEndpoint;
    private string? _lastToken;

    public AgentMonitorView()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? ActionInvoked;

    public event EventHandler? TextInputInteractionStarted;

    public void Render(AgentMonitorViewPayload payload, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(palette);

        SolidColorBrush primary = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondary = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush controlBg = IslandThemeResources.ToBrush(palette.ControlBackground);
        SolidColorBrush controlBorder = IslandThemeResources.ToBrush(palette.ControlBorder);
        SolidColorBrush accent = IslandThemeResources.ToBrush(palette.Accent);
        SolidColorBrush errorBrush = IslandThemeResources.ToBrush(palette.StatusError);

        IslandThemeResources.ApplyControlButtonTheme(RefreshButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(SampleButton, palette, isPrimary: false);

        WebhookButton.Content = payload.IsWebhookEnabled ? "Webhook: On" : "Webhook: Off";
        IslandThemeResources.ApplyControlButtonTheme(WebhookButton, palette, isPrimary: payload.IsWebhookEnabled);

        HintsButton.Content = payload.EnableProcessHints ? "Hints: On" : "Hints: Off";
        IslandThemeResources.ApplyControlButtonTheme(HintsButton, palette, isPrimary: payload.EnableProcessHints);

        IslandThemeResources.ApplyControlButtonTheme(AddFileButton, palette, isPrimary: false);

        _lastEndpoint = payload.WebhookEndpoint;
        _lastToken = payload.WebhookToken;
        if (payload.IsWebhookEnabled && !string.IsNullOrWhiteSpace(payload.WebhookEndpoint))
        {
            WebhookBanner.Visibility = Visibility.Visible;
            WebhookBanner.Background = controlBg;
            WebhookBanner.BorderBrush = controlBorder;
            WebhookInfoText.Foreground = secondary;
            WebhookInfoText.Text = string.Create(CultureInfo.InvariantCulture, $"POST {payload.WebhookEndpoint} (Bearer token protected)");
            IslandThemeResources.ApplyControlButtonTheme(CopySnippetButton, palette, isPrimary: false);
        }
        else
        {
            WebhookBanner.Visibility = Visibility.Collapsed;
        }

        EntriesStack.Children.Clear();
        if (payload.Entries.Count == 0)
        {
            EntriesStack.Children.Add(new Border
            {
                Background = controlBg,
                BorderBrush = controlBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8),
                Child = new TextBlock
                {
                    Text = "No authorized agent statuses detected. Click 'Sample' to emit a demo file, enable Webhook, or authorize a local .json path above.",
                    Foreground = secondary,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                },
            });
        }
        else
        {
            Style chipStyle = (Style)Resources["IslaActionChipButtonStyle"];
            foreach (AgentStatusEntry entry in payload.Entries)
            {
                SolidColorBrush healthBrush = entry.HealthKind switch
                {
                    AgentHealthKind.Live => accent,
                    AgentHealthKind.Malformed or AgentHealthKind.Missing => errorBrush,
                    _ => secondary,
                };

                Border card = new()
                {
                    Background = controlBg,
                    BorderBrush = entry.HealthKind == AgentHealthKind.Live && entry.RunState is AgentRunState.Running or AgentRunState.Completed
                        ? accent
                        : entry.HealthKind is AgentHealthKind.Malformed or AgentHealthKind.Missing ? errorBrush : controlBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(9, 7, 9, 7),
                };

                StackPanel body = new() { Spacing = 3 };
                Grid top = new() { ColumnSpacing = 6 };
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock title = new()
                {
                    Text = string.Create(CultureInfo.InvariantCulture, $"{entry.AgentName} · {entry.RunState}"),
                    Foreground = primary,
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(title, 0);
                top.Children.Add(title);

                TextBlock freshness = new()
                {
                    Text = entry.FreshnessText,
                    Foreground = healthBrush,
                    FontSize = 10.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(freshness, 1);
                top.Children.Add(freshness);
                body.Children.Add(top);

                body.Children.Add(new TextBlock
                {
                    Text = entry.ErrorDetail is null ? entry.Summary : $"{entry.Summary} ({entry.ErrorDetail})",
                    Foreground = primary,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                });

                Grid bottom = new() { ColumnSpacing = 6 };
                bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                bottom.Children.Add(new TextBlock
                {
                    Text = string.Create(CultureInfo.InvariantCulture, $"Source: {entry.SourceLabel} ({entry.SourceKind})"),
                    Foreground = secondary,
                    FontSize = 10,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });

                if (entry.SourceKind is AgentSourceKind.AuthorizedFile or AgentSourceKind.LocalWebhook or AgentSourceKind.ProcessHint)
                {
                    Button rmBtn = new()
                    {
                        Content = "Remove",
                        Tag = $"remove-source:{entry.SourceId}",
                        Style = chipStyle,
                        Padding = new Thickness(6, 2, 6, 2),
                        FontSize = 10,
                        MinHeight = 20,
                    };
                    IslandThemeResources.ApplyControlButtonTheme(rmBtn, palette, isPrimary: false);
                    rmBtn.Click += OnActionTagClick;
                    Grid.SetColumn(rmBtn, 1);
                    bottom.Children.Add(rmBtn);
                }

                body.Children.Add(bottom);
                card.Child = body;
                EntriesStack.Children.Add(card);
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

    private void OnActionTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string actionId } && !string.IsNullOrWhiteSpace(actionId))
        {
            ActionInvoked?.Invoke(this, actionId);
        }
    }

    private void OnAddAuthorizedFileClick(object sender, RoutedEventArgs e)
    {
        string path = AddFileBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        AddFileBox.Text = string.Empty;
        ActionInvoked?.Invoke(this, $"add-file:{path}");
    }

    private void OnCopyWebhookSnippetClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastEndpoint) || string.IsNullOrWhiteSpace(_lastToken))
        {
            return;
        }

        string snippet = $"Invoke-RestMethod -Method Post -Uri '{_lastEndpoint}' -Headers @{{ Authorization = 'Bearer {_lastToken}' }} -ContentType 'application/json' -Body '{{{{\"agent\":\"My Agent\",\"state\":\"completed\",\"summary\":\"Task finished\"}}}}'";
        DataPackage pkg = new();
        pkg.SetText(snippet);
        Clipboard.SetContent(pkg);
    }

    private void OnTextBoxGotFocus(object sender, RoutedEventArgs e) =>
        TextInputInteractionStarted?.Invoke(this, EventArgs.Empty);
}
