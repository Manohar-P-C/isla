using System.Numerics;
using ISLA.Core;
using ISLA.Core.Design;
using ISLA.Core.Island;
using ISLA.Core.Modules;
using ISLA.Core.Motion;
using ISLA.Core.Settings;
using ISLA.Island.Design;
using ISLA.Island.Motion;
using ISLA.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using WinRT.Interop;

namespace ISLA.Island;

/// <summary>
/// Floating top-edge WinUI 3 island shell window rendering host-agnostic <see cref="IModuleHost"/> snapshots
/// with design-system tokens, interruptible motion, non-activating Win32 styles, and reduced-motion support.
/// </summary>
public sealed partial class IslandWindow : Window, IDisposable
{
    private const double ExpandedContentThresholdDip = 310.0;

    private readonly AppInfo _appInfo;
    private readonly IDisplayMonitorService _monitorService;
    private readonly IFullscreenDetector _fullscreenDetector;
    private readonly IslandStateController _stateController;
    private readonly IModuleHost? _moduleHost;
    private readonly Win32ClipboardBridge? _clipboardBridge;
    private readonly IIslaEventBus? _eventBus;
    private readonly IAppLauncherService? _appLauncher;
    private readonly ILogger<IslandWindow> _logger;

    private readonly NativeIslandWindowController _nativeController;
    private readonly IslandMotionDriver _motionDriver = new();
    private readonly DispatcherQueueTimer _hoverOpenTimer;
    private readonly DispatcherQueueTimer _hoverCloseTimer;
    private readonly DispatcherQueueTimer _environmentMonitorTimer;
    private readonly DispatcherQueueTimer _pointerHoverPollTimer;

    private IDisposable? _drawerOpenSub;
    private IDisposable? _drawerCloseSub;
    private IDisposable? _dockStateSub;
    private DrawerWebWindow? _drawerWindow;
    private QuickDockWindow? _quickDockWindow;
    private WebDrawerDockStateChangedEvent? _latestDockState;

    private IslandShellSettings _settings;
    private IslandThemePalette _activePalette;
    private PixelRect _lastPlacedBounds;
    private IslandStateSnapshot _renderedSnapshot;
    private ModulePresentationSnapshot? _activeModuleSnapshot;
    private bool _hasHostStatusOverride;
    private double _lastMonitorScaleFactor = 1.0;
    private bool _hasShownOnce;
    private bool _isPointerHoverActive;
    private nint _hwnd;
    private bool _disposed;

    public IslandWindow(
        AppInfo appInfo,
        IDisplayMonitorService monitorService,
        IFullscreenDetector fullscreenDetector,
        IslandStateController stateController,
        ILogger<IslandWindow> logger,
        IModuleHost? moduleHost = null,
        IslandShellSettings? initialSettings = null,
        Win32ClipboardBridge? clipboardBridge = null,
        IIslaEventBus? eventBus = null,
        IAppLauncherService? appLauncher = null)
    {
        ArgumentNullException.ThrowIfNull(appInfo);
        ArgumentNullException.ThrowIfNull(monitorService);
        ArgumentNullException.ThrowIfNull(fullscreenDetector);
        ArgumentNullException.ThrowIfNull(stateController);
        ArgumentNullException.ThrowIfNull(logger);

        _appInfo = appInfo;
        _monitorService = monitorService;
        _fullscreenDetector = fullscreenDetector;
        _stateController = stateController;
        _moduleHost = moduleHost;
        _clipboardBridge = clipboardBridge;
        _eventBus = eventBus;
        _appLauncher = appLauncher;
        _logger = logger;
        _settings = initialSettings ?? new IslandShellSettings();
        _activePalette = IslandDesignTokens.ResolvePalette(_settings.ThemePreset, _settings.SurfaceOpacity);
        _renderedSnapshot = _stateController.Current;

        InitializeComponent();
        SystemBackdrop = new WinUIEx.TransparentTintBackdrop();

        CompactStatusGlyph.CoreDotDiameter = IslandDesignTokens.StatusDotCompactDip;
        ExpandedStatusGlyph.CoreDotDiameter = IslandDesignTokens.StatusDotExpandedDip;

        _hwnd = WindowNative.GetWindowHandle(this);
        ConfigurePresenter();

        _nativeController = new NativeIslandWindowController(_hwnd);
        _nativeController.ConfigureTransparentOverlayStyles();
        _nativeController.TryRegisterToggleHotKey();
        _nativeController.EnvironmentChanged += OnNativeEnvironmentChanged;
        _nativeController.ToggleHotKeyPressed += OnToggleHotKeyPressed;
        _clipboardBridge?.AttachController(_nativeController);

        _hoverOpenTimer = DispatcherQueue.CreateTimer();
        _hoverOpenTimer.IsRepeating = false;
        _hoverOpenTimer.Tick += (_, _) => _stateController.OnHoverOpenDelayElapsed();

        _hoverCloseTimer = DispatcherQueue.CreateTimer();
        _hoverCloseTimer.IsRepeating = false;
        _hoverCloseTimer.Tick += (_, _) => _stateController.OnHoverCloseDelayElapsed();

        _environmentMonitorTimer = DispatcherQueue.CreateTimer();
        _environmentMonitorTimer.Interval = TimeSpan.FromMilliseconds(450);
        _environmentMonitorTimer.Tick += OnEnvironmentPollTick;
        _environmentMonitorTimer.Start();

        _pointerHoverPollTimer = DispatcherQueue.CreateTimer();
        _pointerHoverPollTimer.Interval = TimeSpan.FromMilliseconds(100);
        _pointerHoverPollTimer.Tick += OnPointerHoverPollTick;
        _pointerHoverPollTimer.Start();

        _stateController.StateChanged += OnIslandStateChanged;
        if (_moduleHost is not null)
        {
            _moduleHost.ActiveSnapshotChanged += OnHostActiveSnapshotChanged;
            _moduleHost.ModulesUpdated += OnHostModulesUpdated;
            _activeModuleSnapshot = _moduleHost.ActiveSnapshot;

            ModuleRuntimeInfo? drawerInfo = _moduleHost.Modules.FirstOrDefault(
                m => string.Equals(m.Descriptor.Id, "isla.webdrawer", StringComparison.OrdinalIgnoreCase) && m.IsEnabled);
            if (drawerInfo?.Snapshot.DetailModel is WebDrawerViewPayload initialDrawer && initialDrawer.IsBottomDockEnabled)
            {
                _latestDockState = new WebDrawerDockStateChangedEvent(true, initialDrawer.Destinations, initialDrawer.Shortcuts);
            }
        }

        if (_eventBus is not null)
        {
            _drawerOpenSub = _eventBus.Subscribe<WebDrawerOpenRequestedEvent>((evt, _) =>
            {
                DispatcherQueue.TryEnqueue(() => HandleWebDrawerOpenAsync(evt));
                return Task.CompletedTask;
            });
            _drawerCloseSub = _eventBus.Subscribe<WebDrawerCloseRequestedEvent>((_, _) =>
            {
                DispatcherQueue.TryEnqueue(() => _drawerWindow?.HideDrawer());
                return Task.CompletedTask;
            });
            _dockStateSub = _eventBus.Subscribe<WebDrawerDockStateChangedEvent>((evt, _) =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _latestDockState = evt;
                    RenderQuickDock();
                });
                return Task.CompletedTask;
            });
        }

        Closed += OnWindowClosed;

        CompactBadgeText.Text = string.Empty;
        CompactBadgeText.Visibility = Visibility.Collapsed;

        ApplyThemePalette();
        SyncStateFromActiveModule();
        RefreshModuleSwitcher();
        ApplySnapshot(_stateController.Current, snapImmediately: true);
        RenderQuickDock();
    }

    public event EventHandler? OpenSettingsRequested;
    public event EventHandler<IslandPlacementMode>? TogglePlacementModeRequested;

    public void ApplySettings(IslandShellSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _activePalette = IslandDesignTokens.ResolvePalette(settings.ThemePreset, settings.SurfaceOpacity);
        _stateController.UpdateSettings(settings);
        ApplyThemePalette();
        ApplySnapshot(_stateController.Current, snapImmediately: false);
        RenderQuickDock();
    }

    public void SetStatus(IslandStatusKind kind, string compactLabel, string detailSubtitle)
    {
        _hasHostStatusOverride = kind != IslandStatusKind.Idle;
        if (_hasHostStatusOverride)
        {
            _stateController.SetStatus(kind, compactLabel, detailSubtitle);
        }
        else
        {
            SyncStateFromActiveModule();
        }
    }

    public void ToggleFromExternalCommand()
    {
        _stateController.ToggleExpanded(fromKeyboard: true);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _hoverOpenTimer.Stop();
        _hoverCloseTimer.Stop();
        _environmentMonitorTimer.Stop();
        _pointerHoverPollTimer.Stop();
        _motionDriver.Dispose();
        _stateController.StateChanged -= OnIslandStateChanged;
        if (_moduleHost is not null)
        {
            _moduleHost.ActiveSnapshotChanged -= OnHostActiveSnapshotChanged;
            _moduleHost.ModulesUpdated -= OnHostModulesUpdated;
        }

        _drawerOpenSub?.Dispose();
        _drawerCloseSub?.Dispose();
        _dockStateSub?.Dispose();
        _drawerWindow?.Dispose();
        _drawerWindow = null;
        _quickDockWindow?.Dispose();
        _quickDockWindow = null;
        _nativeController.EnvironmentChanged -= OnNativeEnvironmentChanged;
        _nativeController.ToggleHotKeyPressed -= OnToggleHotKeyPressed;
        _clipboardBridge?.DetachController(_nativeController);
        _nativeController.Dispose();
    }

    private bool IsReducedMotionActive =>
        _settings.ReducedMotion || NativeIslandWindowController.IsSystemReducedMotionEnabled();

    private void ConfigurePresenter()
    {
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }
    }

    private void OnHostActiveSnapshotChanged(object? sender, ModulePresentationSnapshot? snapshot)
    {
        if (_disposed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            _activeModuleSnapshot = snapshot;
            if (!_hasHostStatusOverride)
            {
                SyncStateFromActiveModule();
            }

            UpdateModulePresentationUi();
        });
    }

    private void OnHostModulesUpdated(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(RefreshModuleSwitcher);
    }

    private void SyncStateFromActiveModule()
    {
        if (_activeModuleSnapshot is null)
        {
            _stateController.SetStatus(IslandStatusKind.Idle, "ISLA", "Desktop companion ready");
            return;
        }

        IslandStatusKind statusKind = _activeModuleSnapshot.StateKind switch
        {
            ModuleStateKind.Loading => IslandStatusKind.Loading,
            ModuleStateKind.Error => IslandStatusKind.Error,
            ModuleStateKind.Empty or ModuleStateKind.Unavailable => IslandStatusKind.Idle,
            ModuleStateKind.Ready when !string.Equals(_activeModuleSnapshot.CompactText, "Ready", StringComparison.OrdinalIgnoreCase) => IslandStatusKind.Active,
            _ => IslandStatusKind.Idle,
        };

        string compactLabel = string.Equals(_activeModuleSnapshot.CompactText, "Ready", StringComparison.OrdinalIgnoreCase)
            ? "ISLA"
            : _activeModuleSnapshot.CompactText;

        _stateController.SetStatus(statusKind, compactLabel, _activeModuleSnapshot.DetailText);
    }

    private void OnIslandStateChanged(object? sender, IslandStateSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() => ApplySnapshot(snapshot, snapImmediately: false));
    }

    private void ApplySnapshot(IslandStateSnapshot snapshot, bool snapImmediately)
    {
        if (_disposed)
        {
            return;
        }

        IslandStateSnapshot previous = _renderedSnapshot;
        _renderedSnapshot = snapshot;

        if (previous.IsSuppressedByFullscreen != snapshot.IsSuppressedByFullscreen)
        {
            RenderQuickDock();
        }

        if (snapshot.VisualState == IslandVisualState.Hidden)
        {
            _lastPlacedBounds = default;
            _motionDriver.Cancel();
            HandlePointerExit();
            AppWindow.Hide();
            _nativeController.SetAllowActivation(false);
            return;
        }

        DisplayMonitorInfo? targetMonitor = _monitorService.GetTargetMonitor(_settings.PreferredMonitorDeviceName);
        if (targetMonitor is null)
        {
            return;
        }

        _lastMonitorScaleFactor = targetMonitor.ScaleFactor;
        PixelRect targetBounds = IslandPlacementCalculator.CalculateBounds(
            targetMonitor,
            _settings,
            snapshot.TargetWidthDip,
            snapshot.TargetHeightDip);

        UpdateStaticVisualContent(snapshot, targetMonitor);

        if (snapshot.IsKeyboardFocused)
        {
            _nativeController.SetAllowActivation(true);
            AppWindow.Show(activateWindow: true);
            _nativeController.EnsureTopMost(activate: true);
            OpenSettingsButton.Focus(FocusState.Programmatic);
        }
        else
        {
            _nativeController.SetAllowActivation(false);
            AppWindow.Show(activateWindow: false);
            _nativeController.EnsureTopMost(activate: false);
        }

        bool shouldSnap = snapImmediately || !_hasShownOnce || previous.VisualState == IslandVisualState.Hidden;
        _hasShownOnce = true;

        bool reduceMotion = IsReducedMotionActive;
        bool isCompactTransition = snapshot.VisualState == IslandVisualState.Compact || previous.VisualState == IslandVisualState.Compact;
        double fromArea = Math.Max(1.0, previous.TargetWidthDip * previous.TargetHeightDip);
        double toArea = Math.Max(1.0, snapshot.TargetWidthDip * snapshot.TargetHeightDip);

        MotionTransitionSpec spec = MotionTokens.ResolveTransition(
            fromArea,
            toArea,
            isCompactTransition,
            reduceMotion);

        _motionDriver.StartTransition(
            targetBounds,
            snapshot.CornerRadiusDip,
            spec,
            shouldSnap,
            frame => ApplyAnimatedFrame(frame, snapshot));

        if (reduceMotion && previous.VisualState != snapshot.VisualState)
        {
            RunReducedMotionCrossFade();
        }
    }

    private void ApplyAnimatedFrame(IslandAnimatedFrame frame, IslandStateSnapshot targetSnapshot)
    {
        if (_disposed)
        {
            return;
        }

        PixelRect currentRect = new(frame.X, frame.Y, frame.Width, frame.Height);
        _lastPlacedBounds = currentRect;
        _nativeController.ApplyPlacement(currentRect, ensureTopMost: true);

        double r = frame.CornerRadiusDip;
        IslandSurface.CornerRadius = _settings.PlacementMode == IslandPlacementMode.TopEdgeNotch
            ? new CornerRadius(0, 0, r, r)
            : new CornerRadius(r);

        bool targetExpanded = targetSnapshot.VisualState == IslandVisualState.Expanded;
        double swapThresholdPx = ExpandedContentThresholdDip * _lastMonitorScaleFactor;
        bool showExpandedContent = targetExpanded
            ? (!frame.IsAnimating || frame.Width >= swapThresholdPx)
            : (frame.IsAnimating && frame.Width >= swapThresholdPx);

        CompactStrip.Visibility = showExpandedContent ? Visibility.Collapsed : Visibility.Visible;
        ExpandedCard.Visibility = showExpandedContent ? Visibility.Visible : Visibility.Collapsed;

        Visual activeVisual = ElementCompositionPreview.GetElementVisual(showExpandedContent ? ExpandedCard : CompactStrip);
        if (frame.IsAnimating)
        {
            activeVisual.Opacity = showExpandedContent
                ? (float)Math.Clamp(frame.ContentOpacity, 0.25, 1.0)
                : (float)Math.Clamp(targetExpanded ? (1.0 - (frame.ContentOpacity * 0.4)) : frame.ContentOpacity, 0.65, 1.0);
            activeVisual.Offset = new Vector3(0f, (float)frame.ContentOffsetYDip, 0f);
        }
        else
        {
            activeVisual.Opacity = 1.0f;
            activeVisual.Offset = Vector3.Zero;
        }
    }

    private void ApplyThemePalette()
    {
        IslandThemePalette palette = _activePalette;

        IslandSurface.Background = IslandThemeResources.ToBrush(palette.SurfaceBackground);
        IslandSurface.BorderThickness = _settings.PlacementMode == IslandPlacementMode.TopEdgeNotch
            ? new Thickness(palette.StrokeThicknessDip, 0, palette.StrokeThicknessDip, palette.StrokeThicknessDip)
            : new Thickness(palette.StrokeThicknessDip);

        SolidColorBrush primaryText = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondaryText = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush mutedText = IslandThemeResources.ToBrush(palette.MutedText);
        SolidColorBrush accentBrush = IslandThemeResources.ToBrush(palette.Accent);

        CompactLabelText.Foreground = primaryText;
        CompactBadgeText.Foreground = mutedText;
        CompactLoadingBar.Foreground = accentBrush;

        ExpandedBrandText.Foreground = primaryText;
        ExpandedInnerCard.Background = IslandThemeResources.ToBrush(palette.ElevatedCardBackground);
        ExpandedHeadlineText.Foreground = primaryText;
        ExpandedDetailText.Foreground = secondaryText;
        RemediationHintText.Foreground = mutedText;
        ExpandedLoadingBar.Foreground = accentBrush;

        IslandThemeResources.ApplyControlButtonTheme(PinButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(DismissButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(SwitchModeButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(OpenSettingsButton, palette, isPrimary: true);
        IslandThemeResources.ApplyControlButtonTheme(ModulePrimaryActionButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(ModuleSecondaryActionButton, palette, isPrimary: false);

        RefreshModuleSwitcher();
        UpdateModulePresentationUi();
        UpdateStatusDecorations(_renderedSnapshot);
    }

    private void UpdateStaticVisualContent(IslandStateSnapshot snapshot, DisplayMonitorInfo targetMonitor)
    {
        IslandThemePalette palette = _activePalette;
        IslandSurface.BorderThickness = _settings.PlacementMode == IslandPlacementMode.TopEdgeNotch
            ? new Thickness(palette.StrokeThicknessDip, 0, palette.StrokeThicknessDip, palette.StrokeThicknessDip)
            : new Thickness(palette.StrokeThicknessDip);

        UpdateStatusDecorations(snapshot);

        CompactLabelText.Text = snapshot.CompactLabel;

        UpdateModulePresentationUi();

        PinButton.Content = snapshot.IsPinnedExpanded ? "Pinned" : "Pin";
        SwitchModeButton.Content = _settings.PlacementMode == IslandPlacementMode.TopEdgeNotch
            ? "Float Mode"
            : "Notch Mode";
    }

    private void UpdateModulePresentationUi()
    {
        ModulePresentationSnapshot? mod = _activeModuleSnapshot;
        if (_hasHostStatusOverride || mod is null)
        {
            InnerHeaderStack.Visibility = Visibility.Visible;
            ExpandedHeadlineText.Text = _renderedSnapshot.CompactLabel;
            ExpandedHeadlineText.Visibility = Visibility.Visible;
            ExpandedDetailText.Visibility = Visibility.Visible;
            ExpandedDetailText.Text = _renderedSnapshot.DetailSubtitle;
            RichModulePresenter.Visibility = Visibility.Collapsed;
            ModuleStateBadgeBorder.Visibility = Visibility.Collapsed;
            RemediationHintText.Visibility = Visibility.Collapsed;
            ModuleActionsPanel.Visibility = Visibility.Collapsed;
            ModulePrimaryActionButton.Visibility = Visibility.Collapsed;
            ModuleSecondaryActionButton.Visibility = Visibility.Collapsed;
            return;
        }

        bool hasRichView = RichModulePresenter.RenderSnapshot(mod, _activePalette);
        RichModulePresenter.Visibility = hasRichView ? Visibility.Visible : Visibility.Collapsed;
        ExpandedHeadlineText.Visibility = hasRichView ? Visibility.Collapsed : Visibility.Visible;
        ExpandedDetailText.Visibility = hasRichView ? Visibility.Collapsed : Visibility.Visible;
        ExpandedHeadlineText.Text = mod.Headline;
        ExpandedDetailText.Text = mod.DetailText;

        string? badgeLabel = mod.StateKind switch
        {
            ModuleStateKind.Loading => "LOADING",
            ModuleStateKind.PermissionRequired => "PERMISSION",
            ModuleStateKind.Error => "ERROR",
            ModuleStateKind.Unavailable => "DISABLED",
            _ => null,
        };

        if (badgeLabel is not null)
        {
            IslandStatusKind badgeStatus = mod.StateKind switch
            {
                ModuleStateKind.Loading or ModuleStateKind.PermissionRequired => IslandStatusKind.Loading,
                ModuleStateKind.Error => IslandStatusKind.Error,
                _ => IslandStatusKind.Idle,
            };

            Color statusColor = IslandThemeResources.ResolveStatusColor(_activePalette, badgeStatus);
            ModuleStateBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(42, statusColor.R, statusColor.G, statusColor.B));
            ModuleStateBadgeText.Foreground = new SolidColorBrush(statusColor);
            ModuleStateBadgeText.Text = badgeLabel;
            ModuleStateBadgeBorder.Visibility = Visibility.Visible;
        }
        else
        {
            ModuleStateBadgeBorder.Visibility = Visibility.Collapsed;
        }

        bool suppressDuplicateHint = mod.DetailModel is ClipboardViewPayload { HasConsent: false } or NotificationsViewPayload { NeedsOsPermission: true };
        if (!suppressDuplicateHint && !string.IsNullOrWhiteSpace(mod.RemediationHint))
        {
            RemediationHintText.Text = mod.RemediationHint;
            RemediationHintText.Visibility = Visibility.Visible;
        }
        else
        {
            RemediationHintText.Visibility = Visibility.Collapsed;
        }

        bool showHeader = badgeLabel is not null
            || ExpandedHeadlineText.Visibility == Visibility.Visible
            || ExpandedDetailText.Visibility == Visibility.Visible
            || RemediationHintText.Visibility == Visibility.Visible;
        InnerHeaderStack.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;

        bool hasPrimary = !string.IsNullOrWhiteSpace(mod.PrimaryActionId) && !string.IsNullOrWhiteSpace(mod.PrimaryActionLabel);
        bool hasSecondary = !string.IsNullOrWhiteSpace(mod.SecondaryActionId) && !string.IsNullOrWhiteSpace(mod.SecondaryActionLabel);

        if (hasPrimary)
        {
            ModulePrimaryActionButton.Content = mod.PrimaryActionLabel;
            ModulePrimaryActionButton.Tag = mod.PrimaryActionId;
            ModulePrimaryActionButton.IsEnabled = mod.IsPrimaryActionEnabled;
            ModulePrimaryActionButton.Visibility = Visibility.Visible;
        }
        else
        {
            ModulePrimaryActionButton.Visibility = Visibility.Collapsed;
        }

        if (hasSecondary)
        {
            ModuleSecondaryActionButton.Content = mod.SecondaryActionLabel;
            ModuleSecondaryActionButton.Tag = mod.SecondaryActionId;
            ModuleSecondaryActionButton.Visibility = Visibility.Visible;
        }
        else
        {
            ModuleSecondaryActionButton.Visibility = Visibility.Collapsed;
        }

        ModuleActionsPanel.Visibility = (!hasRichView && (hasPrimary || hasSecondary)) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshModuleSwitcher()
    {
        ModuleTabsPanel.Children.Clear();
        if (_moduleHost is null)
        {
            ModuleTabsScroll.Visibility = Visibility.Collapsed;
            return;
        }

        IReadOnlyList<ModuleRuntimeInfo> modules = [.. _moduleHost.Modules.Where(m => m.IsEnabled)];
        if (modules.Count <= 1)
        {
            ModuleTabsScroll.Visibility = Visibility.Collapsed;
            return;
        }

        Style chipStyle = (Style)RootCanvas.Resources["IslaActionChipButtonStyle"];
        Button? selectedTabButton = null;
        foreach (ModuleRuntimeInfo info in modules)
        {
            bool isSelected = string.Equals(info.Descriptor.Id, _moduleHost.ActiveModuleId, StringComparison.OrdinalIgnoreCase);
            Button tabButton = new()
            {
                Content = info.Descriptor.DisplayName,
                Tag = info.Descriptor.Id,
                Style = chipStyle,
                Padding = new Thickness(6, 3, 6, 3),
                FontSize = 11,
                MinWidth = 0,
            };
            IslandThemeResources.ApplyControlButtonTheme(tabButton, _activePalette, isPrimary: isSelected);
            tabButton.Click += OnModuleTabClick;
            ModuleTabsPanel.Children.Add(tabButton);
            if (isSelected)
            {
                selectedTabButton = tabButton;
            }
        }

        ModuleTabsScroll.Visibility = Visibility.Visible;
        if (selectedTabButton is not null)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_disposed)
                {
                    selectedTabButton.StartBringIntoView();
                }
            });
        }
    }

    private void UpdateStatusDecorations(IslandStateSnapshot snapshot)
    {
        IslandThemePalette palette = _activePalette;
        bool reduceMotion = IsReducedMotionActive;

        CompactStatusGlyph.ApplyState(snapshot.StatusKind, palette, reduceMotion);
        ExpandedStatusGlyph.ApplyState(snapshot.StatusKind, palette, reduceMotion);

        bool isLoading = snapshot.StatusKind == IslandStatusKind.Loading;
        CompactLoadingBar.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
        ExpandedLoadingBar.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;

        Color statusBorderColor = IslandThemeResources.ResolveStatusColor(palette, snapshot.StatusKind);
        IslandSurface.BorderBrush = snapshot.StatusKind == IslandStatusKind.Error
            ? new SolidColorBrush(statusBorderColor)
            : IslandThemeResources.ToBrush(palette.SurfaceBorder);

        ExpandedInnerCard.BorderBrush = snapshot.StatusKind == IslandStatusKind.Error
            ? new SolidColorBrush(statusBorderColor)
            : IslandThemeResources.ToBrush(palette.ElevatedCardBorder);
    }

    private void RunReducedMotionCrossFade()
    {
        Visual visual = ElementCompositionPreview.GetElementVisual(IslandSurface);
        Compositor compositor = visual.Compositor;

        ScalarKeyFrameAnimation fadeAnim = compositor.CreateScalarKeyFrameAnimation();
        fadeAnim.InsertKeyFrame(0f, 0.72f);
        fadeAnim.InsertKeyFrame(1f, 1.0f);
        fadeAnim.Duration = MotionTokens.ReducedMotionSpec.ContentFadeDuration;
        visual.StartAnimation(nameof(visual.Opacity), fadeAnim);
    }

    private async void OnModuleTabClick(object sender, RoutedEventArgs e)
    {
        if (_moduleHost is not null && sender is Button { Tag: string moduleId })
        {
            await _moduleHost.SelectModuleAsync(moduleId);
        }
    }

    private async void OnModulePrimaryActionClick(object sender, RoutedEventArgs e)
    {
        await InvokeModuleButtonActionAsync(sender as Button);
    }

    private async void OnModuleSecondaryActionClick(object sender, RoutedEventArgs e)
    {
        await InvokeModuleButtonActionAsync(sender as Button);
    }

    private async Task InvokeModuleButtonActionAsync(Button? button)
    {
        if (_moduleHost is null || _activeModuleSnapshot is null || button?.Tag is not string actionId)
        {
            return;
        }

        await _moduleHost.InvokeModuleActionAsync(_activeModuleSnapshot.ModuleId, actionId);
    }

    private void OnRootPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        HandlePointerEnter();
    }

    private void OnRootPointerExited(object sender, PointerRoutedEventArgs e)
    {
        HandlePointerExit();
    }

    private void OnPointerHoverPollTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed || _stateController.Current.VisualState == IslandVisualState.Hidden)
        {
            return;
        }

        bool isInside = _nativeController.IsCursorOverWindow(_lastPlacedBounds);
        if (isInside && !_isPointerHoverActive)
        {
            HandlePointerEnter();
        }
        else if (!isInside && _isPointerHoverActive)
        {
            HandlePointerExit();
        }
    }

    private void HandlePointerEnter()
    {
        if (_isPointerHoverActive)
        {
            return;
        }

        _isPointerHoverActive = true;
        _hoverCloseTimer.Stop();
        _stateController.OnPointerEntered();

        if (_stateController.Current.VisualState != IslandVisualState.Expanded)
        {
            IslandThemeResources.AnimateScaleFeedback(
                CompactStrip,
                (float)MotionTokens.ExpandSpec.HoverScaleFactor,
                IsReducedMotionActive);
        }

        if (_settings.HoverToExpand && _stateController.Current.VisualState != IslandVisualState.Expanded)
        {
            _hoverOpenTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.HoverOpenDelayMs, 0, 2000));
            _hoverOpenTimer.Start();
        }
    }

    private void HandlePointerExit()
    {
        if (!_isPointerHoverActive)
        {
            return;
        }

        _isPointerHoverActive = false;
        _hoverOpenTimer.Stop();
        _stateController.OnPointerExited();

        IslandThemeResources.AnimateScaleFeedback(CompactStrip, 1.0f, IsReducedMotionActive);
        IslandThemeResources.AnimateScaleFeedback(IslandSurface, 1.0f, IsReducedMotionActive);

        if (_stateController.Current.VisualState == IslandVisualState.Expanded && !_stateController.Current.IsPinnedExpanded)
        {
            _hoverCloseTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.HoverCloseDelayMs, 50, 3000));
            _hoverCloseTimer.Start();
        }
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        IslandThemeResources.AnimateScaleFeedback(
            IslandSurface,
            (float)MotionTokens.ExpandSpec.PressedScaleFactor,
            IsReducedMotionActive);

        if (_stateController.Current.VisualState != IslandVisualState.Expanded)
        {
            _hoverOpenTimer.Stop();
            _stateController.ToggleExpanded(fromKeyboard: false);
        }
    }

    private void OnRootPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        IslandThemeResources.AnimateScaleFeedback(IslandSurface, 1.0f, IsReducedMotionActive);
    }

    private void OnControlButtonPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is UIElement element)
        {
            IslandThemeResources.AnimateScaleFeedback(element, 1.04f, IsReducedMotionActive);
        }
    }

    private void OnControlButtonPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is UIElement element)
        {
            IslandThemeResources.AnimateScaleFeedback(element, 1.0f, IsReducedMotionActive);
        }
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        if (_stateController.Current.IsPinnedExpanded)
        {
            _stateController.Dismiss();
        }
        else
        {
            _stateController.FocusExpanded();
        }
    }

    private void OnDismissClick(object sender, RoutedEventArgs e)
    {
        _stateController.Dismiss();
    }

    private void OnEscapeInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _stateController.Dismiss();
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        _stateController.Dismiss();
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnSwitchPlacementModeClick(object sender, RoutedEventArgs e)
    {
        IslandPlacementMode nextMode = _settings.PlacementMode == IslandPlacementMode.Floating
            ? IslandPlacementMode.TopEdgeNotch
            : IslandPlacementMode.Floating;
        TogglePlacementModeRequested?.Invoke(this, nextMode);
    }

    private void OnNativeEnvironmentChanged(object? sender, EventArgs e)
    {
        LogEnvironmentChange(_logger);
        DispatcherQueue.TryEnqueue(() => ApplySnapshot(_stateController.Current, snapImmediately: true));
    }

    private void OnToggleHotKeyPressed(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() => _stateController.ToggleExpanded(fromKeyboard: true));
    }

    private void OnEnvironmentPollTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        if (_stateController.Current.VisualState != IslandVisualState.Hidden)
        {
            _nativeController.EnsureTopMostIfNeeded();
        }

        bool shouldInspectForeground =
            _settings.FullscreenBehavior != FullscreenBehavior.KeepVisible ||
            _settings.OverlayAppRules.Count > 0 ||
            string.Equals(_moduleHost?.ActiveModuleId, "isla.gaming", StringComparison.OrdinalIgnoreCase);

        if (shouldInspectForeground)
        {
            ForegroundWindowAssessment assessment = _fullscreenDetector.EvaluateCurrentState(_hwnd);
            _stateController.UpdateForegroundContext(
                assessment.IsFullscreenAppActive,
                assessment.ForegroundProcessName,
                assessment.IsProtectedProcess);
        }
        else
        {
            _stateController.UpdateForegroundContext(false, null, false);
        }

        if (_settings.AutoHideWhenIdle && NativeIslandWindowController.TryGetCursorPosition(out int cx, out int cy))
        {
            DisplayMonitorInfo? monitor = _monitorService.GetTargetMonitor(_settings.PreferredMonitorDeviceName);
            if (monitor is not null)
            {
                bool inTriggerZone = IslandPlacementCalculator.IsCursorInTopTriggerZone(cx, cy, monitor, _settings);
                _stateController.SetTopEdgeTrigger(inTriggerZone);
            }
        }
        else
        {
            _stateController.SetTopEdgeTrigger(false);
        }
    }

    private async void OnRichModuleActionInvoked(object? sender, string actionId)
    {
        if (_disposed || _moduleHost is null || _activeModuleSnapshot is null || string.IsNullOrWhiteSpace(actionId))
        {
            return;
        }

        await _moduleHost.InvokeModuleActionAsync(_activeModuleSnapshot.ModuleId, actionId);
    }

    private void OnRichModuleTextInputStarted(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _nativeController.SetAllowActivation(true);
        _stateController.FocusExpanded();
    }

    private async void OnPickFilesRequested(object? sender, EventArgs e)
    {
        if (_disposed || _moduleHost is null)
        {
            return;
        }

        _hoverCloseTimer.Stop();
        _nativeController.SetAllowActivation(true);
        _stateController.FocusExpanded();

        global::Windows.Storage.Pickers.FileOpenPicker picker = new();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        picker.FileTypeFilter.Add("*");

        IReadOnlyList<global::Windows.Storage.StorageFile> files = await picker.PickMultipleFilesAsync();
        if (files.Count == 0)
        {
            return;
        }

        List<string> paths = [];
        foreach (global::Windows.Storage.StorageFile file in files)
        {
            if (!string.IsNullOrWhiteSpace(file.Path))
            {
                paths.Add(file.Path);
            }
        }

        if (paths.Count > 0)
        {
            await _moduleHost.TryDropFilesAsync(paths);
        }
    }

    private void OnIslandDragOver(object sender, DragEventArgs e)
    {
        if (_moduleHost is not null && e.DataView.Contains(global::Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = global::Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            _hoverCloseTimer.Stop();
            _stateController.FocusExpanded();
        }
    }

    private async void OnIslandDrop(object sender, DragEventArgs e)
    {
        if (_disposed || _moduleHost is null || !e.DataView.Contains(global::Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        {
            return;
        }

        IReadOnlyList<global::Windows.Storage.IStorageItem> items = await e.DataView.GetStorageItemsAsync();
        List<string> paths = [];
        foreach (global::Windows.Storage.IStorageItem item in items)
        {
            if (!string.IsNullOrWhiteSpace(item.Path))
            {
                paths.Add(item.Path);
            }
        }

        if (paths.Count > 0 && await _moduleHost.TryDropFilesAsync(paths))
        {
            await _moduleHost.SelectModuleAsync("isla.fileshelf");
            _stateController.FocusExpanded();
        }
    }

    private async void HandleWebDrawerOpenAsync(WebDrawerOpenRequestedEvent evt)
    {
        if (_disposed || _appLauncher is null)
        {
            return;
        }

        if (_drawerWindow is null)
        {
            _drawerWindow = new DrawerWebWindow(_monitorService, _appLauncher);
            _drawerWindow.DrawerHidden += (_, _) =>
            {
                if (_moduleHost is not null && !_disposed)
                {
                    _ = _moduleHost.InvokeModuleActionAsync("isla.webdrawer", "close-drawer");
                }
            };
        }

        await _drawerWindow.OpenDestinationAsync(evt.Url, evt.Title, _activePalette, _settings.PreferredMonitorDeviceName);
    }

    private void RenderQuickDock()
    {
        if (_disposed || _latestDockState is null)
        {
            return;
        }

        if (!_latestDockState.IsBottomDockEnabled)
        {
            _quickDockWindow?.Dispose();
            _quickDockWindow = null;
            return;
        }

        if (_quickDockWindow is null)
        {
            _quickDockWindow = new QuickDockWindow(_monitorService);
            _quickDockWindow.ActionRequested += async (_, rawAction) =>
            {
                if (_moduleHost is null || _disposed)
                {
                    return;
                }

                if (rawAction.StartsWith("web:", StringComparison.Ordinal))
                {
                    await _moduleHost.InvokeModuleActionAsync("isla.webdrawer", $"open-web:{rawAction[4..]}");
                }
                else if (rawAction.StartsWith("app:", StringComparison.Ordinal))
                {
                    await _moduleHost.InvokeModuleActionAsync("isla.webdrawer", $"launch-shortcut:{rawAction[4..]}");
                }
            };
            _quickDockWindow.HideDockRequested += async (_, _) =>
            {
                if (_moduleHost is not null && !_disposed)
                {
                    await _moduleHost.InvokeModuleActionAsync("isla.webdrawer", "toggle-dock");
                }
            };
        }

        _quickDockWindow.RenderDock(
            isEnabled: _latestDockState.IsBottomDockEnabled && _settings.IsEnabled,
            isSuppressedByFullscreen: _stateController.Current.IsSuppressedByFullscreen,
            destinations: _latestDockState.Destinations,
            shortcuts: _latestDockState.Shortcuts,
            palette: _activePalette,
            preferredMonitorDeviceName: _settings.PreferredMonitorDeviceName);
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Dispose();
    }

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information, Message = "Display, DPI, or power state changed; recalculating island placement.")]
    private static partial void LogEnvironmentChange(ILogger logger);
}
