using System.Numerics;
using ISLA.Core;
using ISLA.Core.Design;
using ISLA.Core.Island;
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
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

using WinRT.Interop;

namespace ISLA.Island;

/// <summary>
/// Floating top-edge WinUI 3 island shell window with design-system tokens, interruptible motion,
/// non-activating Win32 styles, multi-monitor DPI placement, and reduced-motion compliance.
/// </summary>
public sealed partial class IslandWindow : Window, IDisposable
{
    private const double ExpandedContentThresholdDip = 310.0;

    private readonly AppInfo _appInfo;
    private readonly IDisplayMonitorService _monitorService;
    private readonly IFullscreenDetector _fullscreenDetector;
    private readonly IslandStateController _stateController;
    private readonly ILogger<IslandWindow> _logger;

    private readonly NativeIslandWindowController _nativeController;
    private readonly IslandMotionDriver _motionDriver = new();
    private readonly DispatcherQueueTimer _hoverOpenTimer;
    private readonly DispatcherQueueTimer _hoverCloseTimer;
    private readonly DispatcherQueueTimer _environmentMonitorTimer;
    private readonly DispatcherQueueTimer _pointerHoverPollTimer;

    private IslandShellSettings _settings;
    private IslandThemePalette _activePalette;
    private PixelRect _lastPlacedBounds;
    private IslandStateSnapshot _renderedSnapshot;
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
        IslandShellSettings? initialSettings = null)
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
        Closed += OnWindowClosed;

        CompactBadgeText.Text = $"v{_appInfo.VersionText}";
        ExpandedVersionText.Text = $"v{_appInfo.VersionText}";

        ApplyThemePalette();
        ApplySnapshot(_stateController.Current, snapImmediately: true);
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
    }

    public void SetStatus(IslandStatusKind kind, string compactLabel, string detailSubtitle)
    {
        _stateController.SetStatus(kind, compactLabel, detailSubtitle);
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
        _nativeController.EnvironmentChanged -= OnNativeEnvironmentChanged;
        _nativeController.ToggleHotKeyPressed -= OnToggleHotKeyPressed;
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
        ExpandedVersionText.Foreground = mutedText;
        ExpandedInnerCard.Background = IslandThemeResources.ToBrush(palette.ElevatedCardBackground);
        ExpandedHeadlineText.Foreground = primaryText;
        ExpandedDetailText.Foreground = secondaryText;
        DisplayMetaText.Foreground = mutedText;
        ExpandedHintText.Foreground = mutedText;
        ExpandedLoadingBar.Foreground = accentBrush;

        IslandThemeResources.ApplyControlButtonTheme(PinButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(DismissButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(SwitchModeButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(OpenSettingsButton, palette, isPrimary: true);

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
        ExpandedHeadlineText.Text = snapshot.CompactLabel;
        ExpandedDetailText.Text = snapshot.DetailSubtitle;
        DisplayMetaText.Text = $"{targetMonitor.FriendlyLabel} • {(_settings.PlacementMode == IslandPlacementMode.TopEdgeNotch ? "Notch" : "Floating")}";

        PinButton.Content = snapshot.IsPinnedExpanded ? "Pinned" : "Pin";
        SwitchModeButton.Content = _settings.PlacementMode == IslandPlacementMode.TopEdgeNotch
            ? "Float Mode"
            : "Notch Mode";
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

        if (_settings.FullscreenBehavior != FullscreenBehavior.KeepVisible)
        {
            ForegroundWindowAssessment assessment = _fullscreenDetector.EvaluateCurrentState(_hwnd);
            _stateController.UpdateFullscreenState(assessment.IsFullscreenAppActive);
        }
        else
        {
            _stateController.UpdateFullscreenState(false);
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

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Dispose();
    }

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information, Message = "Display, DPI, or power state changed; recalculating island placement.")]
    private static partial void LogEnvironmentChange(ILogger logger);
}
