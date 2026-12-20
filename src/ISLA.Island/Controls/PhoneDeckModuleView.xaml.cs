using System.Globalization;
using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace ISLA.Island.Controls;

/// <summary>
/// Rich presentation panel for <see cref="PhoneDeckViewPayload"/> displaying scannable QR + pairing code,
/// LAN URL selection, device authorization toggles (Media / Input / Files), revocation, and file transfer confirmations.
/// </summary>
public sealed partial class PhoneDeckModuleView : UserControl
{
    public PhoneDeckModuleView()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? ActionInvoked;

    public void Render(PhoneDeckViewPayload payload, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(palette);

        SolidColorBrush primary = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondary = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush controlBg = IslandThemeResources.ToBrush(palette.ControlBackground);
        SolidColorBrush controlBorder = IslandThemeResources.ToBrush(palette.ControlBorder);
        SolidColorBrush accent = IslandThemeResources.ToBrush(palette.Accent);
        SolidColorBrush errorBrush = IslandThemeResources.ToBrush(palette.StatusError);

        bool hasPairing = payload.ActivePairing is not null;
        PairActionButton.Content = hasPairing ? "Cancel Pair" : "Pair Phone";
        PairActionButton.Tag = hasPairing ? "cancel-pairing" : "start-pairing";
        IslandThemeResources.ApplyControlButtonTheme(PairActionButton, palette, isPrimary: hasPairing);

        ServerToggleButton.Content = payload.IsServerEnabled ? "Server: On" : "Server: Off";
        IslandThemeResources.ApplyControlButtonTheme(ServerToggleButton, palette, isPrimary: payload.IsServerRunning);

        LinkSchemeButton.Content = string.Create(CultureInfo.InvariantCulture, $"Link: {payload.PreferredScheme.ToUpperInvariant()}");
        LinkSchemeButton.IsEnabled = payload.IsTlsEnabled;
        IslandThemeResources.ApplyControlButtonTheme(LinkSchemeButton, palette, isPrimary: payload.PreferredScheme == "https");

        EndpointSummaryText.Foreground = secondary;
        EndpointSummaryText.Text = payload.IsServerRunning && payload.SelectedLanEndpoint is not null
            ? string.Create(CultureInfo.InvariantCulture, $"{payload.SelectedLanEndpoint}:{payload.ListenPort}")
            : "Offline";

        if (payload.ActivePairing is { } pairing)
        {
            PairingCard.Visibility = Visibility.Visible;
            PairingCard.Background = controlBg;
            PairingCard.BorderBrush = controlBorder;
            PairingHeadingText.Foreground = secondary;
            PairingCodeText.Foreground = accent;
            PairingCodeText.Text = pairing.PairingCode.Length == 6
                ? $"{pairing.PairingCode[..3]} {pairing.PairingCode[3..]}"
                : pairing.PairingCode;
            PairingUrlText.Foreground = primary;
            PairingUrlText.Text = pairing.PairingUrl;
            PairingMetaText.Foreground = secondary;
            PairingMetaText.Text = string.Create(CultureInfo.InvariantCulture, $"{pairing.RemainingAttempts} attempts left · expires in 2m");

            RenderQrCode(payload.QrModules);
            RenderLanChips(payload.LanEndpoints, payload.SelectedLanEndpoint, palette);
        }
        else
        {
            PairingCard.Visibility = Visibility.Collapsed;
            QrCanvas.Children.Clear();
        }

        RenderTransfers(payload.Transfers, palette, primary, secondary, controlBg, controlBorder, accent, errorBrush);
        RenderDevices(payload.PairedDevices, palette, primary, secondary, controlBg, controlBorder, accent);

        string? feedback = !string.IsNullOrWhiteSpace(payload.ServerError) ? payload.ServerError : payload.StatusMessage;
        if (!string.IsNullOrWhiteSpace(feedback))
        {
            FeedbackStatusText.Visibility = Visibility.Visible;
            FeedbackStatusText.Foreground = !string.IsNullOrWhiteSpace(payload.ServerError) ? errorBrush : secondary;
            FeedbackStatusText.Text = feedback;
        }
        else
        {
            FeedbackStatusText.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderQrCode(bool[,]? modules)
    {
        QrCanvas.Children.Clear();
        if (modules is null)
        {
            return;
        }

        int gridSize = modules.GetLength(0);
        if (gridSize <= 0)
        {
            return;
        }

        double canvasSize = 108.0;
        double cellSize = canvasSize / gridSize;
        SolidColorBrush darkBrush = new(Colors.Black);

        for (int y = 0; y < gridSize; y++)
        {
            for (int x = 0; x < gridSize; x++)
            {
                if (!modules[x, y])
                {
                    continue;
                }

                Rectangle rect = new()
                {
                    Width = cellSize + 0.35,
                    Height = cellSize + 0.35,
                    Fill = darkBrush,
                };
                Canvas.SetLeft(rect, x * cellSize);
                Canvas.SetTop(rect, y * cellSize);
                QrCanvas.Children.Add(rect);
            }
        }
    }

    private void RenderLanChips(IReadOnlyList<string> endpoints, string? selected, IslandThemePalette palette)
    {
        LanIpChipsPanel.Children.Clear();
        if (endpoints.Count <= 1)
        {
            return;
        }

        Style chipStyle = (Style)Resources["IslaActionChipButtonStyle"];
        foreach (string ip in endpoints.Take(3))
        {
            bool isSelected = string.Equals(ip, selected, StringComparison.Ordinal);
            Button chip = new()
            {
                Content = ip,
                Tag = $"select-ip:{ip}",
                Style = chipStyle,
                Padding = new Thickness(6, 2, 6, 2),
                FontSize = 10,
                MinHeight = 20,
            };
            IslandThemeResources.ApplyControlButtonTheme(chip, palette, isPrimary: isSelected);
            chip.Click += OnActionTagClick;
            LanIpChipsPanel.Children.Add(chip);
        }
    }

    private void RenderTransfers(
        IReadOnlyList<CompanionFileTransferSummary> transfers,
        IslandThemePalette palette,
        SolidColorBrush primary,
        SolidColorBrush secondary,
        SolidColorBrush controlBg,
        SolidColorBrush controlBorder,
        SolidColorBrush accent,
        SolidColorBrush errorBrush)
    {
        TransfersStack.Children.Clear();
        if (transfers.Count == 0)
        {
            TransfersStack.Visibility = Visibility.Collapsed;
            return;
        }

        TransfersStack.Visibility = Visibility.Visible;
        Style chipStyle = (Style)Resources["IslaActionChipButtonStyle"];

        foreach (CompanionFileTransferSummary tx in transfers.Take(3))
        {
            Border card = new()
            {
                Background = controlBg,
                BorderBrush = tx.State == CompanionTransferState.PendingConfirmation ? accent : controlBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 6, 9, 6),
            };

            StackPanel stack = new() { Spacing = 4 };
            Grid row = new() { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel info = new() { Spacing = 1 };
            info.Children.Add(new TextBlock
            {
                Text = string.Create(CultureInfo.InvariantCulture, $"{tx.FileName} ({FormatBytes(tx.ByteSize)})"),
                Foreground = primary,
                FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            info.Children.Add(new TextBlock
            {
                Text = string.Create(CultureInfo.InvariantCulture, $"{tx.DeviceName} · {tx.StatusMessage ?? tx.State.ToString()}"),
                Foreground = tx.State == CompanionTransferState.Failed ? errorBrush : secondary,
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 0);
            row.Children.Add(info);

            if (tx.State == CompanionTransferState.PendingConfirmation)
            {
                StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

                Button acceptBtn = new()
                {
                    Content = "Accept",
                    Tag = $"accept-transfer:{tx.TransferId}",
                    Style = chipStyle,
                    Padding = new Thickness(8, 3, 8, 3),
                };
                IslandThemeResources.ApplyControlButtonTheme(acceptBtn, palette, isPrimary: true);
                acceptBtn.Click += OnActionTagClick;

                Button rejectBtn = new()
                {
                    Content = "Reject",
                    Tag = $"reject-transfer:{tx.TransferId}",
                    Style = chipStyle,
                    Padding = new Thickness(8, 3, 8, 3),
                };
                IslandThemeResources.ApplyControlButtonTheme(rejectBtn, palette, isPrimary: false);
                rejectBtn.Click += OnActionTagClick;

                actions.Children.Add(acceptBtn);
                actions.Children.Add(rejectBtn);
                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);
            }

            stack.Children.Add(row);

            if (tx.State == CompanionTransferState.Receiving && tx.ByteSize > 0)
            {
                stack.Children.Add(new ProgressBar
                {
                    Height = 4,
                    Minimum = 0,
                    Maximum = tx.ByteSize,
                    Value = Math.Clamp(tx.BytesReceived, 0, tx.ByteSize),
                    Foreground = accent,
                });
            }

            card.Child = stack;
            TransfersStack.Children.Add(card);
        }
    }

    private void RenderDevices(
        IReadOnlyList<PairedCompanionDevice> devices,
        IslandThemePalette palette,
        SolidColorBrush primary,
        SolidColorBrush secondary,
        SolidColorBrush controlBg,
        SolidColorBrush controlBorder,
        SolidColorBrush accent)
    {
        DevicesStack.Children.Clear();
        if (devices.Count == 0)
        {
            DevicesStack.Children.Add(new Border
            {
                Background = controlBg,
                BorderBrush = controlBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8),
                Child = new TextBlock
                {
                    Text = "No paired phones yet. Click 'Pair Phone' to generate a scannable QR & single-use pairing code for E2EE local control.",
                    Foreground = secondary,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                },
            });
            return;
        }

        Style chipStyle = (Style)Resources["IslaActionChipButtonStyle"];
        foreach (PairedCompanionDevice dev in devices)
        {
            Border card = new()
            {
                Background = controlBg,
                BorderBrush = dev.IsConnected ? accent : controlBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 7, 9, 7),
            };

            StackPanel body = new() { Spacing = 5 };
            Grid top = new() { ColumnSpacing = 6 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel titleCol = new() { Spacing = 1 };
            titleCol.Children.Add(new TextBlock
            {
                Text = dev.DeviceName,
                Foreground = primary,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            titleCol.Children.Add(new TextBlock
            {
                Text = dev.IsConnected
                    ? "Connected · E2EE Active"
                    : dev.LastSeenUtc.HasValue
                        ? string.Create(CultureInfo.InvariantCulture, $"Offline · Last seen {dev.LastSeenUtc.Value.ToLocalTime():t}")
                        : "Paired · Offline",
                Foreground = dev.IsConnected ? accent : secondary,
                FontSize = 10.5,
            });
            Grid.SetColumn(titleCol, 0);
            top.Children.Add(titleCol);

            Button revokeBtn = new()
            {
                Content = "Revoke",
                Tag = $"revoke:{dev.DeviceId}",
                Style = chipStyle,
                Padding = new Thickness(8, 3, 8, 3),
            };
            IslandThemeResources.ApplyControlButtonTheme(revokeBtn, palette, isPrimary: false);
            revokeBtn.Click += OnActionTagClick;
            Grid.SetColumn(revokeBtn, 1);
            top.Children.Add(revokeBtn);
            body.Children.Add(top);

            StackPanel scopeRow = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
            scopeRow.Children.Add(BuildScopeButton(dev.AllowMedia ? "Media: On" : "Media: Off", $"toggle-media:{dev.DeviceId}", dev.AllowMedia, chipStyle, palette));
            scopeRow.Children.Add(BuildScopeButton(dev.AllowInput ? "Input: On" : "Input: Off", $"toggle-input:{dev.DeviceId}", dev.AllowInput, chipStyle, palette));
            scopeRow.Children.Add(BuildScopeButton(dev.AllowFiles ? "Files: On" : "Files: Off", $"toggle-files:{dev.DeviceId}", dev.AllowFiles, chipStyle, palette));
            body.Children.Add(scopeRow);

            card.Child = body;
            DevicesStack.Children.Add(card);
        }
    }

    private Button BuildScopeButton(string label, string tag, bool active, Style chipStyle, IslandThemePalette palette)
    {
        Button btn = new()
        {
            Content = label,
            Tag = tag,
            Style = chipStyle,
            Padding = new Thickness(7, 2, 7, 2),
            FontSize = 10.5,
            MinHeight = 22,
        };
        IslandThemeResources.ApplyControlButtonTheme(btn, palette, isPrimary: active);
        btn.Click += OnActionTagClick;
        return btn;
    }

    private static string FormatBytes(long bytes) =>
        bytes < 1024 ? string.Create(CultureInfo.InvariantCulture, $"{bytes} B")
        : bytes < 1024 * 1024 ? string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB")
        : string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.0} MB");

    private void OnActionTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string actionId } && !string.IsNullOrWhiteSpace(actionId))
        {
            ActionInvoked?.Invoke(this, actionId);
        }
    }
}
