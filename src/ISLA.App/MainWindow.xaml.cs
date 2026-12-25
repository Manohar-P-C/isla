using System.Diagnostics;
using System.Globalization;
using ISLA.Core;
using ISLA.Core.Design;
using ISLA.Core.Diagnostics;
using ISLA.Core.Modules;
using ISLA.Core.Settings;
using ISLA.Island;
using ISLA.Storage;
using ISLA.Updates;
using ISLA.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace ISLA.App;

/// <summary>
/// Main settings, update, and diagnostics host window for ISLA.
/// </summary>
public sealed partial class MainWindow : Window, IDisposable
{
    private readonly AppInfo _appInfo;
    private readonly AppPaths _paths;
    private readonly UpdateCoordinator _updateCoordinator;
    private readonly IDisplayMonitorService _monitorService;
    private readonly IslandWindow _islandWindow;
    private readonly IslandSettingsCoordinator _settingsCoordinator;
    private readonly IModuleHost _moduleHost;
    private readonly SqliteStorageInitializer _storageInitializer;
    private readonly ILogger<MainWindow> _logger;
    private readonly CancellationTokenSource _lifetimeCts = new();

    private ReleaseInfo? _availableRelease;
    private string? _lastModulesRenderSignature;
    private bool _appearanceEventsWired;
    private bool _suppressEvents;
    private bool _allowClose;
    private bool _disposed;

    public MainWindow(
        AppInfo appInfo,
        AppPaths paths,
        UpdateCoordinator updateCoordinator,
        IDisplayMonitorService monitorService,
        IslandWindow islandWindow,
        IslandSettingsCoordinator settingsCoordinator,
        IModuleHost moduleHost,
        SqliteStorageInitializer storageInitializer,
        ILogger<MainWindow> logger)
    {
        ArgumentNullException.ThrowIfNull(appInfo);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(updateCoordinator);
        ArgumentNullException.ThrowIfNull(monitorService);
        ArgumentNullException.ThrowIfNull(islandWindow);
        ArgumentNullException.ThrowIfNull(settingsCoordinator);
        ArgumentNullException.ThrowIfNull(moduleHost);
        ArgumentNullException.ThrowIfNull(storageInitializer);
        ArgumentNullException.ThrowIfNull(logger);

        _appInfo = appInfo;
        _paths = paths;
        _updateCoordinator = updateCoordinator;
        _monitorService = monitorService;
        _islandWindow = islandWindow;
        _settingsCoordinator = settingsCoordinator;
        _moduleHost = moduleHost;
        _storageInitializer = storageInitializer;
        _logger = logger;

        _suppressEvents = true;
        InitializeComponent();
        ConfigureWindowChrome();
        PopulateInitialState();

        _settingsCoordinator.SettingsChanged += OnSettingsCoordinatorChanged;
        _moduleHost.ModulesUpdated += OnHostModulesUpdated;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;

        _ = RunStartupUpdateCheckAsync();
    }

    public event EventHandler<ReleaseInfo?>? UpdateAvailabilityChanged;
    public event EventHandler? ExitAppRequested;

    public void ShowAndActivate()
    {
        RefreshMonitorOptions();
        SyncUiFromSettings(_settingsCoordinator.CurrentSettings);
        RefreshModulesList();
        AppWindow.Show();
        Activate();
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settingsCoordinator.SettingsChanged -= OnSettingsCoordinatorChanged;
        _moduleHost.ModulesUpdated -= OnHostModulesUpdated;
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();
    }

    private void ConfigureWindowChrome()
    {
        Title = $"{_appInfo.ProductName} v{_appInfo.VersionText}";
        SystemBackdrop = new MicaBackdrop();

        DisplayMonitorInfo? primary = _monitorService.GetTargetMonitor(null);
        int maxWidth = primary is not null ? Math.Max(820, primary.WorkArea.Width - 40) : 1120;
        int maxHeight = primary is not null ? Math.Max(580, primary.WorkArea.Height - 40) : 900;
        AppWindow.Resize(new SizeInt32(Math.Min(1120, maxWidth), Math.Min(900, maxHeight)));

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "isla.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }
    }

    private void PopulateInitialState()
    {
        string mode = WindowsUpdateInstaller.SupportsAutomaticMsiUpgrade()
            ? "Desktop App"
            : "Portable Build";

        SubtitleText.Text = $"v{_appInfo.VersionText}  •  {mode}";
        UpdateStatusText.Text = _settingsCoordinator.CurrentSettings.AutoCheckUpdates
            ? $"Installed version: v{_appInfo.VersionText} ({_settingsCoordinator.CurrentSettings.UpdateChannel} channel). Automatic checks enabled."
            : $"Installed version: v{_appInfo.VersionText} ({_settingsCoordinator.CurrentSettings.UpdateChannel} channel). Automatic checks paused.";

        RefreshMonitorOptions();
        SyncUiFromSettings(_settingsCoordinator.CurrentSettings);
        RefreshModulesList();
        SelectSettingsSection("general");

        string? packagedExe = WindowsUpdateInstaller.ResolvePackagedExecutable();
        _suppressEvents = true;
        try
        {
            LaunchAtStartupToggle.IsOn = WindowsStartupManager.IsEnabled();
            LaunchAtStartupToggle.IsEnabled = WindowsStartupManager.IsSupportedExecutable(packagedExe);
            StartMinimizedToggle.IsEnabled = LaunchAtStartupToggle.IsEnabled;
            StartupNoteText.Text = LaunchAtStartupToggle.IsEnabled
                ? $"Requires explicit confirmation. Registers HKCU\\...\\Run\\ISLA for {packagedExe}"
                : "Startup registration becomes active when running from installed ISLA.exe.";
            DiagnosticsStatusText.Text = "Exported bundles include redacted logs, preferences, and schema migration history while excluding raw databases, clipboard data, and companion certificates.";
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void OnSettingsNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string sectionKey })
        {
            SelectSettingsSection(sectionKey);
        }
    }

    private void OnAppearanceSectionLoaded(object sender, RoutedEventArgs e)
    {
        SyncUiFromSettings(_settingsCoordinator.CurrentSettings);
        if (_appearanceEventsWired)
        {
            return;
        }

        _appearanceEventsWired = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_disposed)
            {
                return;
            }

            SyncUiFromSettings(_settingsCoordinator.CurrentSettings);
            SurfaceOpacitySlider.ValueChanged += OnSurfaceOpacityChanged;
            HoverOpenDelaySlider.ValueChanged += OnHoverTimingsChanged;
            HoverCloseDelaySlider.ValueChanged += OnHoverTimingsChanged;
        });
    }

    private void SelectSettingsSection(string sectionKey)
    {
        GeneralSectionPanel.Visibility = sectionKey == "general" ? Visibility.Visible : Visibility.Collapsed;
        AppearanceSectionPanel.Visibility = sectionKey == "appearance" ? Visibility.Visible : Visibility.Collapsed;
        ModulesSectionPanel.Visibility = sectionKey == "modules" ? Visibility.Visible : Visibility.Collapsed;
        UpdatesSectionPanel.Visibility = sectionKey == "updates" ? Visibility.Visible : Visibility.Collapsed;

        ApplyNavButtonState(NavGeneralButton, sectionKey == "general");
        ApplyNavButtonState(NavAppearanceButton, sectionKey == "appearance");
        ApplyNavButtonState(NavModulesButton, sectionKey == "modules");
        ApplyNavButtonState(NavUpdatesButton, sectionKey == "updates");
    }

    private static void ApplyNavButtonState(Button button, bool isSelected)
    {
        if (isSelected)
        {
            button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        }
        else
        {
            button.ClearValue(FrameworkElement.StyleProperty);
        }
    }

    private void RefreshMonitorOptions()
    {
        _suppressEvents = true;
        try
        {
            string? selectedTag = _settingsCoordinator.CurrentSettings.PreferredMonitorDeviceName;
            DisplayMonitorCombo.Items.Clear();
            DisplayMonitorCombo.Items.Add(new ComboBoxItem
            {
                Content = "Primary Display (Auto)",
                Tag = string.Empty,
            });

            int selectedIndex = 0;
            IReadOnlyList<DisplayMonitorInfo> monitors = _monitorService.GetMonitors();
            for (int i = 0; i < monitors.Count; i++)
            {
                DisplayMonitorInfo monitor = monitors[i];
                DisplayMonitorCombo.Items.Add(new ComboBoxItem
                {
                    Content = monitor.FriendlyLabel,
                    Tag = monitor.DeviceName,
                });

                if (!string.IsNullOrWhiteSpace(selectedTag) &&
                    string.Equals(monitor.DeviceName, selectedTag, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIndex = i + 1;
                }
            }

            DisplayMonitorCombo.SelectedIndex = selectedIndex;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void SyncUiFromSettings(IslandShellSettings settings)
    {
        _suppressEvents = true;
        try
        {
            ShowIslandToggle.IsOn = settings.IsEnabled;
            HoverToExpandToggle.IsOn = settings.HoverToExpand;
            AutoHideToggle.IsOn = settings.AutoHideWhenIdle;
            ReducedMotionToggle.IsOn = settings.ReducedMotion;

            PlacementModeCombo.SelectedIndex = settings.PlacementMode == IslandPlacementMode.TopEdgeNotch ? 1 : 0;
            FullscreenBehaviorCombo.SelectedIndex = settings.FullscreenBehavior switch
            {
                FullscreenBehavior.KeepCompact => 1,
                FullscreenBehavior.KeepVisible => 2,
                _ => 0,
            };
            IslandSizeCombo.SelectedIndex = settings.SizePreset switch
            {
                IslandSizePreset.Compact => 0,
                IslandSizePreset.Large => 2,
                _ => 1,
            };

            HoverOpenDelaySlider.Value = Math.Clamp(settings.HoverOpenDelayMs, 0, 600);
            HoverCloseDelaySlider.Value = Math.Clamp(settings.HoverCloseDelayMs, 100, 1000);
            HoverOpenDelayLabel.Text = $"Hover Expand Delay: {settings.HoverOpenDelayMs} ms";
            HoverCloseDelayLabel.Text = $"Hover Collapse Delay: {settings.HoverCloseDelayMs} ms";

            AutoCheckUpdatesToggle.IsOn = settings.AutoCheckUpdates;
            UpdateChannelCombo.SelectedIndex = settings.UpdateChannel == UpdateChannel.Beta ? 1 : 0;
            StartMinimizedToggle.IsOn = settings.StartMinimizedAtLogin;

            HorizontalOffsetSlider.Value = settings.HorizontalOffsetDip;
            TopOffsetSlider.Value = settings.TopOffsetDip;
            TopOffsetSlider.IsEnabled = settings.PlacementMode == IslandPlacementMode.Floating;
            HorizontalOffsetLabel.Text = $"Horizontal Offset: {settings.HorizontalOffsetDip:0} DIPs";
            TopOffsetLabel.Text = settings.PlacementMode == IslandPlacementMode.TopEdgeNotch
                ? "Top Margin: 0 DIPs (Notch mode)"
                : $"Top Margin: {settings.TopOffsetDip:0} DIPs";

            ThemePresetCombo.SelectedIndex = settings.ThemePreset switch
            {
                IslandThemePreset.MidnightGlass => 1,
                IslandThemePreset.SlateFrosted => 2,
                IslandThemePreset.HighContrast => 3,
                _ => 0,
            };

            double opacityPct = Math.Round(IslandDesignTokens.ClampSurfaceOpacity(settings.SurfaceOpacity) * 100.0);
            SurfaceOpacitySlider.Value = opacityPct;
            SurfaceOpacitySlider.IsEnabled = settings.ThemePreset != IslandThemePreset.HighContrast;
            SurfaceOpacityLabel.Text = settings.ThemePreset == IslandThemePreset.HighContrast
                ? "Surface Opacity: 100% (High Contrast)"
                : $"Surface Opacity: {opacityPct:0}%";

            RefreshOverlayRulesList(settings.OverlayAppRules);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void OnSettingsCoordinatorChanged(object? sender, IslandShellSettings settings)
    {
        DispatcherQueue.TryEnqueue(() => SyncUiFromSettings(settings));
    }

    private void OnHostModulesUpdated(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(RefreshModulesList);
    }

    private void RefreshModulesList()
    {
        IReadOnlyList<ModuleRuntimeInfo> modules = _moduleHost.Modules;
        string signature = BuildModulesRenderSignature(modules);
        if (string.Equals(signature, _lastModulesRenderSignature, StringComparison.Ordinal))
        {
            return;
        }

        _lastModulesRenderSignature = signature;
        _suppressEvents = true;
        try
        {
            ModulesListPanel.Children.Clear();
            if (modules.Count == 0)
            {
                ModulesListPanel.Children.Add(new TextBlock
                {
                    Text = "No modules registered yet.",
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                });
                return;
            }

            for (int idx = 0; idx < modules.Count; idx++)
            {
                ModuleRuntimeInfo info = modules[idx];
                StackPanel row = new() { Spacing = 4 };
                Grid headerGrid = new() { ColumnSpacing = 8 };
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                ToggleSwitch toggle = new()
                {
                    Header = info.Descriptor.DisplayName,
                    IsOn = info.IsEnabled,
                    Tag = info.Descriptor.Id,
                };
                toggle.Toggled += OnModuleToggleChanged;
                Grid.SetColumn(toggle, 0);
                headerGrid.Children.Add(toggle);

                Button upBtn = new()
                {
                    Content = "↑",
                    Tag = info.Descriptor.Id,
                    IsEnabled = idx > 0,
                    VerticalAlignment = VerticalAlignment.Bottom,
                };
                AutomationProperties.SetName(upBtn, $"Move {info.Descriptor.DisplayName} tab earlier");
                upBtn.Click += OnMoveModuleUpClick;
                Grid.SetColumn(upBtn, 1);
                headerGrid.Children.Add(upBtn);

                Button downBtn = new()
                {
                    Content = "↓",
                    Tag = info.Descriptor.Id,
                    IsEnabled = idx < modules.Count - 1,
                    VerticalAlignment = VerticalAlignment.Bottom,
                };
                AutomationProperties.SetName(downBtn, $"Move {info.Descriptor.DisplayName} tab later");
                downBtn.Click += OnMoveModuleDownClick;
                Grid.SetColumn(downBtn, 2);
                headerGrid.Children.Add(downBtn);

                if (info.ActivationState == ModuleActivationState.Faulted)
                {
                    Button retryBtn = new()
                    {
                        Content = "Retry",
                        Tag = info.Descriptor.Id,
                        VerticalAlignment = VerticalAlignment.Bottom,
                    };
                    retryBtn.Click += OnRetryModuleClick;
                    Grid.SetColumn(retryBtn, 3);
                    headerGrid.Children.Add(retryBtn);
                }

                string stateLine = $"{info.ActivationState} • {info.Snapshot.StateKind} — {info.Descriptor.Description}";
                TextBlock metaText = new()
                {
                    Text = stateLine,
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                };

                row.Children.Add(headerGrid);
                row.Children.Add(metaText);
                if (info.IsEnabled && info.Snapshot.DetailModel is ClipboardViewPayload clipPayload)
                {
                    row.Children.Add(BuildClipboardSettingsPanel(info.Descriptor.Id, clipPayload));
                }
                else if (info.IsEnabled && info.Snapshot.DetailModel is WidgetsViewPayload widgetsPayload)
                {
                    row.Children.Add(BuildWidgetsSettingsPanel(info.Descriptor.Id, widgetsPayload));
                }
                else if (info.IsEnabled && info.Snapshot.DetailModel is NotificationsViewPayload notificationsPayload)
                {
                    row.Children.Add(BuildNotificationsSettingsPanel(info.Descriptor.Id, notificationsPayload));
                }
                else if (info.IsEnabled && info.Snapshot.DetailModel is GamingMetricsViewPayload gamingPayload)
                {
                    row.Children.Add(BuildGamingSettingsPanel(info.Descriptor.Id, gamingPayload));
                }
                else if (info.IsEnabled && info.Snapshot.DetailModel is PhoneDeckViewPayload deckPayload)
                {
                    row.Children.Add(BuildPhoneDeckSettingsPanel(info.Descriptor.Id, deckPayload));
                }
                else if (info.IsEnabled && info.Snapshot.DetailModel is AgentMonitorViewPayload agentPayload)
                {
                    row.Children.Add(BuildAgentMonitorSettingsPanel(info.Descriptor.Id, agentPayload));
                }
                else if (info.IsEnabled && info.Snapshot.DetailModel is WebDrawerViewPayload drawerPayload)
                {
                    row.Children.Add(BuildWebDrawerSettingsPanel(info.Descriptor.Id, drawerPayload));
                }

                ModulesListPanel.Children.Add(row);
            }
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private async void OnModuleToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || sender is not ToggleSwitch { Tag: string moduleId } toggle)
        {
            return;
        }

        try
        {
            await _moduleHost.SetModuleEnabledAsync(moduleId, toggle.IsOn, _lifetimeCts.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, $"toggle module {moduleId}");
        }
    }

    private async void OnRetryModuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string moduleId })
        {
            return;
        }

        try
        {
            await _moduleHost.RetryModuleAsync(moduleId, _lifetimeCts.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, $"retry module {moduleId}");
        }
    }

    private async void OnMoveModuleUpClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string moduleId })
        {
            await MoveModuleSafeAsync(moduleId, -1);
        }
    }

    private async void OnMoveModuleDownClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string moduleId })
        {
            await MoveModuleSafeAsync(moduleId, +1);
        }
    }

    private async Task MoveModuleSafeAsync(string moduleId, int delta)
    {
        try
        {
            await _moduleHost.MoveModuleAsync(moduleId, delta, _lifetimeCts.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, $"reorder module {moduleId}");
        }
    }

    private Border BuildClipboardSettingsPanel(string moduleId, ClipboardViewPayload clip)
    {
        StackPanel body = new() { Spacing = 8 };

        ToggleSwitch consentToggle = new()
        {
            Header = "Monitor Clipboard History (Consent Required)",
            IsOn = clip.HasConsent,
        };
        consentToggle.Toggled += async (_, _) =>
        {
            if (_suppressEvents)
            {
                return;
            }

            try
            {
                string action = consentToggle.IsOn ? "grant-consent" : "revoke-consent";
                await _moduleHost.InvokeModuleActionAsync(moduleId, action, _lifetimeCts.Token);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogUiOperationFailed(_logger, ex, "toggle clipboard consent");
            }
        };
        body.Children.Add(consentToggle);

        StackPanel controlsRow = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        controlsRow.Children.Add(BuildClipboardPolicyButton(moduleId, clip.RetentionHours == 24 ? "24h (Active)" : "Retention: 24h", "set-retention:24"));
        controlsRow.Children.Add(BuildClipboardPolicyButton(moduleId, clip.RetentionHours == 168 ? "7d (Active)" : "Retention: 7d", "set-retention:168"));
        controlsRow.Children.Add(BuildClipboardPolicyButton(moduleId, clip.MaxItems == 50 ? "Max 50 (Active)" : "Max 50", "set-max-items:50"));
        controlsRow.Children.Add(BuildClipboardPolicyButton(moduleId, "Clear All History", "clear-all"));
        body.Children.Add(controlsRow);

        TextBlock excludedSummary = new()
        {
            Text = string.Create(CultureInfo.InvariantCulture, $"Excluded apps: {string.Join(", ", clip.ExcludedApps)} · Saved entries: {clip.TotalCount}"),
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        body.Children.Add(excludedSummary);

        return new Border
        {
            Margin = new Thickness(0, 6, 0, 2),
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            Child = body,
        };
    }

    private Border BuildWidgetsSettingsPanel(string moduleId, WidgetsViewPayload widgets)
    {
        StackPanel body = new() { Spacing = 8 };
        TextBlock heading = new()
        {
            Text = "Per-Widget Visibility & Clock Format",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        body.Children.Add(heading);

        StackPanel row1 = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        row1.Children.Add(BuildModulePolicyButton(moduleId, widgets.Visibility.Clock ? "Clock: On" : "Clock: Off", "toggle-widget:clock"));
        row1.Children.Add(BuildModulePolicyButton(moduleId, widgets.Visibility.Timer ? "Timer: On" : "Timer: Off", "toggle-widget:timer"));
        row1.Children.Add(BuildModulePolicyButton(moduleId, widgets.Visibility.Calendar ? "Calendar: On" : "Calendar: Off", "toggle-widget:calendar"));
        body.Children.Add(row1);

        StackPanel row2 = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        row2.Children.Add(BuildModulePolicyButton(moduleId, widgets.Visibility.Reminders ? "Reminders: On" : "Reminders: Off", "toggle-widget:reminders"));
        row2.Children.Add(BuildModulePolicyButton(moduleId, widgets.Visibility.Todo ? "To-Do: On" : "To-Do: Off", "toggle-widget:todo"));
        row2.Children.Add(BuildModulePolicyButton(moduleId, widgets.Visibility.Weather ? "Weather: On" : "Weather: Off", "toggle-widget:weather"));
        body.Children.Add(row2);

        StackPanel row3 = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        row3.Children.Add(BuildModulePolicyButton(moduleId, widgets.Visibility.Power ? "Power: On" : "Power: Off", "toggle-widget:power"));
        row3.Children.Add(BuildModulePolicyButton(moduleId, widgets.Use24HourClock ? "24h Clock" : "12h Clock", "toggle-24h"));
        body.Children.Add(row3);

        return WrapSettingsSubCard(body);
    }

    private Border BuildPhoneDeckSettingsPanel(string moduleId, PhoneDeckViewPayload deck)
    {
        StackPanel body = new() { Spacing = 8 };
        TextBlock heading = new()
        {
            Text = deck.IsServerRunning && deck.SelectedLanEndpoint is not null
                ? string.Create(CultureInfo.InvariantCulture, $"Phone Companion listening on {deck.SelectedLanEndpoint}:{deck.ListenPort} ({deck.PreferredScheme.ToUpperInvariant()}, E2EE AES-256-GCM)")
                : "Phone Companion server paused",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap,
        };
        body.Children.Add(heading);

        StackPanel topRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        topRow.Children.Add(BuildModulePolicyButton(
            moduleId,
            deck.ActivePairing is not null ? "Cancel Pairing" : "New Pairing Code",
            deck.ActivePairing is not null ? "cancel-pairing" : "start-pairing"));
        topRow.Children.Add(BuildModulePolicyButton(
            moduleId,
            deck.IsServerEnabled ? "Stop Server" : "Start Server",
            "toggle-server"));
        if (deck.IsTlsEnabled)
        {
            topRow.Children.Add(BuildModulePolicyButton(
                moduleId,
                deck.PreferredScheme == "https" ? "QR Link: HTTPS" : "QR Link: HTTP",
                "toggle-tls-links"));
        }

        body.Children.Add(topRow);

        if (deck.PairedDevices.Count > 0)
        {
            foreach (PairedCompanionDevice dev in deck.PairedDevices)
            {
                StackPanel devRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
                devRow.Children.Add(new TextBlock
                {
                    Text = string.Create(CultureInfo.InvariantCulture, $"{dev.DeviceName} ({(dev.IsConnected ? "Online" : "Offline")})"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                });
                devRow.Children.Add(BuildModulePolicyButton(moduleId, dev.AllowMedia ? "Media: On" : "Media: Off", $"toggle-media:{dev.DeviceId}"));
                devRow.Children.Add(BuildModulePolicyButton(moduleId, dev.AllowInput ? "Input: On" : "Input: Off", $"toggle-input:{dev.DeviceId}"));
                devRow.Children.Add(BuildModulePolicyButton(moduleId, dev.AllowFiles ? "Files: On" : "Files: Off", $"toggle-files:{dev.DeviceId}"));
                devRow.Children.Add(BuildModulePolicyButton(moduleId, "Revoke", $"revoke:{dev.DeviceId}"));
                body.Children.Add(devRow);
            }
        }

        return WrapSettingsSubCard(body);
    }

    private Border BuildAgentMonitorSettingsPanel(string moduleId, AgentMonitorViewPayload agents)
    {
        StackPanel body = new() { Spacing = 8 };
        TextBlock heading = new()
        {
            Text = string.Create(CultureInfo.InvariantCulture, $"Authorized Sources: {agents.Sources.Count} registered · Stale after {agents.StaleThresholdSeconds / 60}m"),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap,
        };
        body.Children.Add(heading);

        StackPanel controlsRow1 = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        controlsRow1.Children.Add(BuildModulePolicyButton(
            moduleId,
            agents.IsWebhookEnabled ? "Stop Loopback Webhook" : "Start Loopback Webhook",
            "toggle-webhook"));
        controlsRow1.Children.Add(BuildModulePolicyButton(
            moduleId,
            agents.EnableProcessHints ? "Process Hints: On" : "Process Hints: Off",
            "toggle-process-hints"));
        body.Children.Add(controlsRow1);

        StackPanel controlsRow2 = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        controlsRow2.Children.Add(BuildModulePolicyButton(
            moduleId,
            agents.StaleThresholdSeconds == 300 ? "Stale: 5m (Active)" : "Stale: 5m",
            "stale:300"));
        controlsRow2.Children.Add(BuildModulePolicyButton(
            moduleId,
            agents.StaleThresholdSeconds == 60 ? "Stale: 1m (Active)" : "Stale: 1m",
            "stale:60"));
        body.Children.Add(controlsRow2);

        return WrapSettingsSubCard(body);
    }

    private Border BuildWebDrawerSettingsPanel(string moduleId, WebDrawerViewPayload drawer)
    {
        StackPanel body = new() { Spacing = 8 };
        TextBlock heading = new()
        {
            Text = string.Create(CultureInfo.InvariantCulture, $"Pinned Sites: {drawer.Destinations.Count} · Shortcuts: {drawer.Shortcuts.Count}. Optional Quick Dock never modifies Explorer or Windows Taskbar."),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap,
        };
        body.Children.Add(heading);

        StackPanel controlsRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        controlsRow.Children.Add(BuildModulePolicyButton(
            moduleId,
            drawer.IsBottomDockEnabled ? "Disable Quick Dock (Revert)" : "Enable Optional Quick Dock",
            "toggle-dock"));
        body.Children.Add(controlsRow);

        return WrapSettingsSubCard(body);
    }

    private Border BuildNotificationsSettingsPanel(string moduleId, NotificationsViewPayload notifications)
    {
        StackPanel body = new() { Spacing = 8 };

        ToggleSwitch dndToggle = new()
        {
            Header = "Manual Do Not Disturb (Silence Island Alerts)",
            IsOn = notifications.QuietHours.ManualDoNotDisturb,
        };
        dndToggle.Toggled += async (_, _) =>
        {
            if (_suppressEvents)
            {
                return;
            }

            try
            {
                await _moduleHost.InvokeModuleActionAsync(moduleId, "toggle-dnd", _lifetimeCts.Token);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogUiOperationFailed(_logger, ex, "toggle DND");
            }
        };
        body.Children.Add(dndToggle);

        QuietHoursConfig qh = notifications.QuietHours;
        StackPanel scheduleRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        scheduleRow.Children.Add(BuildModulePolicyButton(
            moduleId,
            qh.Enabled
                ? string.Create(CultureInfo.InvariantCulture, $"Quiet Schedule On ({qh.StartHour:D2}:{qh.StartMinute:D2}–{qh.EndHour:D2}:{qh.EndMinute:D2})")
                : "Enable Quiet Schedule",
            "toggle-quiet-schedule"));
        scheduleRow.Children.Add(BuildModulePolicyButton(moduleId, "22:00–07:00", "set-quiet-hours:true|22:00|07:00"));
        scheduleRow.Children.Add(BuildModulePolicyButton(moduleId, "23:00–08:00", "set-quiet-hours:true|23:00|08:00"));
        scheduleRow.Children.Add(BuildModulePolicyButton(moduleId, "Clear History", "clear-history"));
        body.Children.Add(scheduleRow);

        if (notifications.AppRules.Count > 0)
        {
            StackPanel appsRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (NotificationAppRuleSummary rule in notifications.AppRules.Take(6))
            {
                appsRow.Children.Add(BuildModulePolicyButton(
                    moduleId,
                    rule.IsMuted ? $"{rule.DisplayName}: Muted" : $"{rule.DisplayName}: Active",
                    $"toggle-mute-app:{rule.AppKey}"));
            }

            body.Children.Add(appsRow);
        }

        return WrapSettingsSubCard(body);
    }

    private Border BuildGamingSettingsPanel(string moduleId, GamingMetricsViewPayload gaming)
    {
        StackPanel body = new() { Spacing = 8 };
        TextBlock heading = new()
        {
            Text = "Performance Telemetry Cadence (Pauses automatically when hidden or suppressed)",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap,
        };
        body.Children.Add(heading);

        StackPanel controlsRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        controlsRow.Children.Add(BuildModulePolicyButton(
            moduleId,
            gaming.IsPaused ? "Resume Sampling" : "Pause Sampling",
            gaming.IsPaused ? "resume" : "pause"));
        controlsRow.Children.Add(BuildModulePolicyButton(moduleId, gaming.SampleIntervalMs == 1000 ? "1s (Active)" : "1s", "interval:1000"));
        controlsRow.Children.Add(BuildModulePolicyButton(moduleId, gaming.SampleIntervalMs == 2000 ? "2s (Active)" : "2s", "interval:2000"));
        controlsRow.Children.Add(BuildModulePolicyButton(moduleId, gaming.SampleIntervalMs == 5000 ? "5s (Active)" : "5s", "interval:5000"));
        body.Children.Add(controlsRow);

        return WrapSettingsSubCard(body);
    }

    private static Border WrapSettingsSubCard(UIElement child) =>
        new()
        {
            Margin = new Thickness(0, 6, 0, 2),
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            Child = child,
        };

    private Button BuildModulePolicyButton(string moduleId, string label, string actionId) =>
        BuildClipboardPolicyButton(moduleId, label, actionId);

    private Button BuildClipboardPolicyButton(string moduleId, string label, string actionId)
    {
        Button btn = new() { Content = label };
        btn.Click += async (_, _) =>
        {
            try
            {
                await _moduleHost.InvokeModuleActionAsync(moduleId, actionId, _lifetimeCts.Token);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogUiOperationFailed(_logger, ex, $"clipboard action {actionId}");
            }
        };
        return btn;
    }

    private static string BuildModulesRenderSignature(IReadOnlyList<ModuleRuntimeInfo> modules)
    {
        System.Text.StringBuilder sb = new();
        foreach (ModuleRuntimeInfo m in modules)
        {
            _ = sb.Append(m.Descriptor.Id)
                .Append('|').Append(m.DisplayOrder)
                .Append('|').Append(m.IsEnabled)
                .Append('|').Append(m.ActivationState)
                .Append('|').Append(m.Snapshot.StateKind);
            if (m.Snapshot.DetailModel is ClipboardViewPayload clip)
            {
                _ = sb.Append("|clip:")
                    .Append(clip.HasConsent)
                    .Append(':').Append(clip.TotalCount)
                    .Append(':').Append(clip.RetentionHours)
                    .Append(':').Append(clip.MaxItems)
                    .Append(':').Append(string.Join(',', clip.ExcludedApps));
            }
            else if (m.Snapshot.DetailModel is WidgetsViewPayload w)
            {
                _ = sb.Append("|wid:")
                    .Append(w.Visibility.Clock)
                    .Append(':').Append(w.Visibility.Timer)
                    .Append(':').Append(w.Visibility.Calendar)
                    .Append(':').Append(w.Visibility.Reminders)
                    .Append(':').Append(w.Visibility.Todo)
                    .Append(':').Append(w.Visibility.Weather)
                    .Append(':').Append(w.Visibility.Power)
                    .Append(':').Append(w.Use24HourClock)
                    .Append(':').Append(w.ShowSeconds);
            }
            else if (m.Snapshot.DetailModel is NotificationsViewPayload n)
            {
                _ = sb.Append("|not:")
                    .Append(n.IsQuietHoursActiveNow)
                    .Append(':').Append(n.QuietHours.Enabled)
                    .Append(':').Append(n.QuietHours.ManualDoNotDisturb)
                    .Append(':').Append(n.QuietHours.StartHour).Append(n.QuietHours.EndHour)
                    .Append(':').Append(n.UnreadCount)
                    .Append(':').Append(n.Items.Count)
                    .Append(':').Append(string.Join(',', n.AppRules.Select(r => $"{r.AppKey}={r.IsMuted}")));
            }
            else if (m.Snapshot.DetailModel is GamingMetricsViewPayload g)
            {
                // Intentionally exclude transient metric counters so live sampling never tears down Settings UI controls.
                _ = sb.Append("|gam:")
                    .Append(g.IsPaused)
                    .Append(':').Append(g.SampleIntervalMs);
            }
            else if (m.Snapshot.DetailModel is PhoneDeckViewPayload pd)
            {
                _ = sb.Append("|pd:")
                    .Append(pd.IsServerEnabled)
                    .Append(':').Append(pd.IsServerRunning)
                    .Append(':').Append(pd.ListenPort)
                    .Append(':').Append(pd.PreferredScheme)
                    .Append(':').Append(pd.SelectedLanEndpoint)
                    .Append(':').Append(pd.ActivePairing?.PairingCode)
                    .Append(':').Append(pd.Transfers.Count)
                    .Append(':').Append(string.Join(',', pd.PairedDevices.Select(d => $"{d.DeviceId}={d.IsConnected}{d.AllowMedia}{d.AllowInput}{d.AllowFiles}")));
            }
            else if (m.Snapshot.DetailModel is AgentMonitorViewPayload ag)
            {
                _ = sb.Append("|ag:")
                    .Append(ag.IsWebhookEnabled)
                    .Append(':').Append(ag.EnableProcessHints)
                    .Append(':').Append(ag.StaleThresholdSeconds)
                    .Append(':').Append(ag.Sources.Count);
            }
            else if (m.Snapshot.DetailModel is WebDrawerViewPayload wd)
            {
                _ = sb.Append("|wd:")
                    .Append(wd.IsBottomDockEnabled)
                    .Append(':').Append(wd.Destinations.Count)
                    .Append(':').Append(wd.Shortcuts.Count);
            }

            _ = sb.Append(';');
        }

        return sb.ToString();
    }

    private void OnShellToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            IsEnabled = ShowIslandToggle.IsOn,
            HoverToExpand = HoverToExpandToggle.IsOn,
            AutoHideWhenIdle = AutoHideToggle.IsOn,
            ReducedMotion = ReducedMotionToggle.IsOn,
        });
    }

    private void OnPlacementModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || PlacementModeCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        IslandPlacementMode mode = string.Equals(item.Tag as string, "TopEdgeNotch", StringComparison.Ordinal)
            ? IslandPlacementMode.TopEdgeNotch
            : IslandPlacementMode.Floating;

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            PlacementMode = mode,
        });
    }

    private void OnDisplayMonitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || DisplayMonitorCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        string? deviceName = item.Tag as string;
        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            PreferredMonitorDeviceName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName,
        });
    }

    private void OnFullscreenBehaviorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || FullscreenBehaviorCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        FullscreenBehavior behavior = (item.Tag as string) switch
        {
            "KeepCompact" => FullscreenBehavior.KeepCompact,
            "KeepVisible" => FullscreenBehavior.KeepVisible,
            _ => FullscreenBehavior.Hide,
        };

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            FullscreenBehavior = behavior,
        });
    }

    private void OnIslandSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || IslandSizeCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        IslandSizePreset preset = (item.Tag as string) switch
        {
            "Compact" => IslandSizePreset.Compact,
            "Large" => IslandSizePreset.Large,
            _ => IslandSizePreset.Standard,
        };

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            SizePreset = preset,
        });
    }

    private void OnHoverTimingsChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        int openDelay = (int)Math.Round(HoverOpenDelaySlider.Value);
        int closeDelay = (int)Math.Round(HoverCloseDelaySlider.Value);
        HoverOpenDelayLabel.Text = $"Hover Expand Delay: {openDelay} ms";
        HoverCloseDelayLabel.Text = $"Hover Collapse Delay: {closeDelay} ms";

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            HoverOpenDelayMs = openDelay,
            HoverCloseDelayMs = closeDelay,
        });
    }

    private void OnUpdatePreferencesChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            AutoCheckUpdates = AutoCheckUpdatesToggle.IsOn,
        });
    }

    private void OnUpdateChannelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || UpdateChannelCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        UpdateChannel channel = string.Equals(item.Tag as string, "Beta", StringComparison.Ordinal)
            ? UpdateChannel.Beta
            : UpdateChannel.Stable;

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            UpdateChannel = channel,
        });
    }

    private void RefreshOverlayRulesList(IReadOnlyList<OverlayAppRule> rules)
    {
        OverlayRulesListPanel.Children.Clear();
        if (rules.Count == 0)
        {
            OverlayRulesListPanel.Children.Add(new TextBlock
            {
                Text = "No per-app overrides configured.",
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
            return;
        }

        foreach (OverlayAppRule rule in rules)
        {
            Grid row = new() { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock label = new()
            {
                Text = string.Create(CultureInfo.InvariantCulture, $"{rule.ProcessName}.exe -> {rule.Behavior}"),
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
            };
            Grid.SetColumn(label, 0);
            row.Children.Add(label);

            Button removeBtn = new()
            {
                Content = "Remove",
                Tag = rule.ProcessName,
            };
            removeBtn.Click += OnRemoveOverlayRuleClick;
            Grid.SetColumn(removeBtn, 1);
            row.Children.Add(removeBtn);

            OverlayRulesListPanel.Children.Add(row);
        }
    }

    private void OnAddOverlayRuleClick(object sender, RoutedEventArgs e)
    {
        string raw = OverlayRuleProcessBox.Text.Trim();
        if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[..^4].Trim();
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        FullscreenBehavior behavior = ((OverlayRuleBehaviorCombo.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "KeepCompact" => FullscreenBehavior.KeepCompact,
            "KeepVisible" => FullscreenBehavior.KeepVisible,
            _ => FullscreenBehavior.Hide,
        };

        List<OverlayAppRule> updated =
        [
            .. _settingsCoordinator.CurrentSettings.OverlayAppRules.Where(
                r => !string.Equals(r.ProcessName, raw, StringComparison.OrdinalIgnoreCase)),
            new OverlayAppRule(raw.ToLowerInvariant(), behavior),
        ];

        OverlayRuleProcessBox.Text = string.Empty;
        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            OverlayAppRules = updated,
        });
    }

    private void OnRemoveOverlayRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string targetProcess })
        {
            return;
        }

        List<OverlayAppRule> updated =
        [
            .. _settingsCoordinator.CurrentSettings.OverlayAppRules.Where(
                r => !string.Equals(r.ProcessName, targetProcess, StringComparison.OrdinalIgnoreCase)),
        ];

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            OverlayAppRules = updated,
        });
    }

    private void OnOffsetsSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        HorizontalOffsetLabel.Text = $"Horizontal Offset: {HorizontalOffsetSlider.Value:0} DIPs";
        TopOffsetLabel.Text = _settingsCoordinator.CurrentSettings.PlacementMode == IslandPlacementMode.TopEdgeNotch
            ? "Top Margin: 0 DIPs (Notch mode)"
            : $"Top Margin: {TopOffsetSlider.Value:0} DIPs";

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            HorizontalOffsetDip = HorizontalOffsetSlider.Value,
            TopOffsetDip = TopOffsetSlider.Value,
        });
    }

    private void OnThemePresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || ThemePresetCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        IslandThemePreset preset = (item.Tag as string) switch
        {
            "MidnightGlass" => IslandThemePreset.MidnightGlass,
            "SlateFrosted" => IslandThemePreset.SlateFrosted,
            "HighContrast" => IslandThemePreset.HighContrast,
            _ => IslandThemePreset.ObsidianDark,
        };

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            ThemePreset = preset,
        });
    }

    private void OnSurfaceOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        double pct = Math.Clamp(SurfaceOpacitySlider.Value, 80.0, 100.0);
        SurfaceOpacityLabel.Text = $"Surface Opacity: {pct:0}%";

        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            SurfaceOpacity = pct / 100.0,
        });
    }

    private void OnToggleIslandPreviewClick(object sender, RoutedEventArgs e)
    {
        _islandWindow.ToggleFromExternalCommand();
    }

    private void ApplyAndPersistSettings(IslandShellSettings next)
    {
        _ = _settingsCoordinator.UpdateSettingsAsync(next, _lifetimeCts.Token);
    }

    private async Task RunStartupUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4), _lifetimeCts.Token);
            if (!_settingsCoordinator.CurrentSettings.AutoCheckUpdates)
            {
                return;
            }

            await CheckForUpdatesCoreAsync(userInitiated: false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, "startup update check");
        }
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await CheckForUpdatesCoreAsync(userInitiated: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, "manual update check");
            UpdateStatusText.Text = $"Update check failed: {ex.Message}";
        }
    }

    private async Task CheckForUpdatesCoreAsync(bool userInitiated)
    {
        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        OpenReleasePageButton.Visibility = Visibility.Collapsed;

        if (userInitiated)
        {
            UpdateProgressBar.Visibility = Visibility.Visible;
            UpdateProgressBar.IsIndeterminate = true;
            UpdateStatusText.Text = $"Checking GitHub Releases ({_settingsCoordinator.CurrentSettings.UpdateChannel} channel) for ISLA updates...";
        }

        try
        {
            UpdateCheckResult result = await _updateCoordinator.CheckForUpdatesAsync(
                _settingsCoordinator.CurrentSettings.UpdateChannel,
                _lifetimeCts.Token);
            UpdateProgressBar.Visibility = Visibility.Collapsed;

            switch (result.Status)
            {
                case UpdateCheckStatus.UpToDate:
                    _availableRelease = null;
                    UpdateAvailabilityChanged?.Invoke(this, null);
                    if (userInitiated)
                    {
                        UpdateStatusText.Text = result.Message;
                    }
                    break;

                case UpdateCheckStatus.UpdateAvailable:
                    _availableRelease = result.AvailableRelease;
                    UpdateAvailabilityChanged?.Invoke(this, _availableRelease);
                    UpdateStatusText.Text = result.CanSelfUpgrade
                        ? $"{result.Message} Click 'Install Update & Restart' to upgrade automatically without uninstalling."
                        : $"{result.Message} Open the release page or install via ISLA's MSI package to enable in-app upgrades.";
                    InstallUpdateButton.Visibility = result.CanSelfUpgrade ? Visibility.Visible : Visibility.Collapsed;
                    OpenReleasePageButton.Visibility = result.AvailableRelease is not null ? Visibility.Visible : Visibility.Collapsed;
                    break;

                case UpdateCheckStatus.Busy:
                    UpdateStatusText.Text = result.Message;
                    break;

                case UpdateCheckStatus.Failed:
                    if (userInitiated)
                    {
                        UpdateStatusText.Text = $"Could not check for updates: {result.Message}";
                        OpenReleasePageButton.Visibility = Visibility.Visible;
                    }
                    break;
            }
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private async void OnInstallUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_availableRelease is null)
        {
            return;
        }

        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.IsEnabled = false;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateProgressBar.IsIndeterminate = true;

        Progress<UpdateProgress> progress = new(update =>
        {
            if (update.FractionComplete is double fraction)
            {
                UpdateProgressBar.IsIndeterminate = false;
                UpdateProgressBar.Value = fraction * 100.0;
            }
            else
            {
                UpdateProgressBar.IsIndeterminate = true;
            }

            UpdateStatusText.Text = update.StatusMessage;
        });

        try
        {
            await _updateCoordinator.InstallUpdateAsync(
                _availableRelease,
                requestAppExit: () => DispatcherQueue.TryEnqueue(() => ExitAppRequested?.Invoke(this, EventArgs.Empty)),
                progress: progress,
                cancellationToken: _lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
            UpdateProgressBar.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, "in-place update install");
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = $"Automatic update failed: {ex.Message}";
            InstallUpdateButton.IsEnabled = true;
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private async void OnOpenReleasePageClick(object sender, RoutedEventArgs e)
    {
        string targetUrl = _availableRelease?.ReleasePageUrl ?? _appInfo.ReleasesPageUrl;
        try
        {
            await Launcher.LaunchUriAsync(new Uri(targetUrl));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, "open releases page");
        }
    }

    private async void OnLaunchAtStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        string? exePath = WindowsUpdateInstaller.ResolvePackagedExecutable();
        if (exePath is null)
        {
            return;
        }

        bool targetState = LaunchAtStartupToggle.IsOn;
        if (targetState)
        {
            string modeFlag = _settingsCoordinator.CurrentSettings.StartMinimizedAtLogin ? " --minimized" : string.Empty;
            ContentDialog consentDialog = new()
            {
                XamlRoot = Content.XamlRoot,
                Title = "Launch ISLA at Windows Sign-In?",
                Content = $"Enabling startup adds a per-user Windows Run entry without administrator privileges:\n\n" +
                          $"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\\ISLA\n" +
                          $"\"{Path.GetFullPath(exePath)}\"{modeFlag}\n\n" +
                          "You can disable this at any time in Settings.",
                PrimaryButtonText = "Enable at Sign-In",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
            };

            ContentDialogResult decision = await consentDialog.ShowAsync();
            if (decision != ContentDialogResult.Primary)
            {
                _suppressEvents = true;
                LaunchAtStartupToggle.IsOn = false;
                _suppressEvents = false;
                return;
            }
        }

        try
        {
            WindowsStartupManager.SetEnabled(targetState, exePath, _settingsCoordinator.CurrentSettings.StartMinimizedAtLogin);
            StartupNoteText.Text = targetState
                ? $"Startup active: {WindowsStartupManager.GetConfiguredCommand()}"
                : $"Requires explicit confirmation. Registers HKCU\\...\\Run\\ISLA for {exePath}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, "toggle Windows startup");
            _suppressEvents = true;
            LaunchAtStartupToggle.IsOn = !targetState;
            _suppressEvents = false;
        }
    }

    private void OnStartMinimizedToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        bool startMinimized = StartMinimizedToggle.IsOn;
        ApplyAndPersistSettings(_settingsCoordinator.CurrentSettings with
        {
            StartMinimizedAtLogin = startMinimized,
        });

        string? exePath = WindowsUpdateInstaller.ResolvePackagedExecutable();
        if (exePath is not null && WindowsStartupManager.IsEnabled())
        {
            try
            {
                WindowsStartupManager.SetEnabled(true, exePath, startMinimized);
                StartupNoteText.Text = $"Startup active: {WindowsStartupManager.GetConfiguredCommand()}";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogUiOperationFailed(_logger, ex, "update startup command flags");
            }
        }
    }

    private async void OnExportDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        ExportDiagnosticsButton.IsEnabled = false;
        try
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string downloadsDir = Path.Combine(userProfile, "Downloads");
            string targetFolder = Directory.Exists(downloadsDir) ? downloadsDir : _paths.LogsDirectory;
            Directory.CreateDirectory(targetFolder);

            string archiveName = string.Create(
                CultureInfo.InvariantCulture,
                $"ISLA-diagnostics-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.zip");
            string zipPath = Path.Combine(targetFolder, archiveName);

            IReadOnlyList<SchemaMigrationSummary> migrations = await _storageInitializer
                .GetAppliedMigrationsAsync(_lifetimeCts.Token);

            DiagnosticsExportSummary summary = await DiagnosticsExporter.ExportPrivacySafeBundleAsync(
                _paths,
                _appInfo,
                _settingsCoordinator.CurrentSettings,
                zipPath,
                migrations,
                WindowsEnvironmentInfo.DescribeEnvironment(),
                cancellationToken: _lifetimeCts.Token);

            DiagnosticsStatusText.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"Exported redacted bundle ({summary.RedactedLogFilesCount} log file(s), {summary.SchemaMigrationCount} migration(s); raw DB & secrets excluded): {summary.ArchivePath}");

            _ = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{summary.ArchivePath}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, "export privacy-safe diagnostics");
            DiagnosticsStatusText.Text = $"Diagnostics export failed: {ex.Message}";
        }
        finally
        {
            ExportDiagnosticsButton.IsEnabled = true;
        }
    }

    private async void OnResetSettingsClick(object sender, RoutedEventArgs e)
    {
        ContentDialog confirmDialog = new()
        {
            XamlRoot = Content.XamlRoot,
            Title = "Reset ISLA Preferences?",
            Content = "This restores island placement, size preset, animations, theme, and update channel to defaults. Saved module history, clipboard entries, and paired phone devices are not deleted.",
            PrimaryButtonText = "Reset Preferences",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await confirmDialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await _settingsCoordinator.UpdateSettingsAsync(IslandShellSettings.CreateDefault(), _lifetimeCts.Token);
        DiagnosticsStatusText.Text = "Shell settings, appearance, and update preferences restored to defaults.";
    }

    private void OnOpenLogsClick(object sender, RoutedEventArgs e)
    {
        _paths.EnsureDirectoriesExist();
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", _paths.LogsDirectory)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, "open logs folder");
        }
    }

    private void OnExitIslaClick(object sender, RoutedEventArgs e)
    {
        ExitAppRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose)
        {
            return;
        }

        // Keep the floating island and system tray running when closing the settings window.
        args.Cancel = true;
        sender.Hide();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Dispose();
    }

    [LoggerMessage(EventId = 3101, Level = LogLevel.Warning, Message = "UI action '{ActionName}' failed.")]
    private static partial void LogUiOperationFailed(ILogger logger, Exception exception, string actionName);
}
