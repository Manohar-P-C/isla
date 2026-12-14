using System.Numerics;
using ISLA.Core;
using ISLA.Core.Island;
using ISLA.Core.Settings;
using ISLA.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace ISLA.Island;

/// <summary>
/// Floating top-edge WinUI 3 island shell window with non-activating Win32 styles, multi-monitor DPI placement, and reduced-motion support.
/// </summary>
public sealed partial class IslandWindow : Window, IDisposable
{
    private readonly AppInfo _appInfo;
    private readonly IDisplayMonitorService _monitorService;
    private readonly IFullscreenDetector _fullscreenDetector;
    private readonly IslandStateController _stateController;
    private readonly ILogger<IslandWindow> _logger;

    private readonly NativeIslandWindowController _nativeController;
    private readonly DispatcherQueueTimer _hoverOpenTimer;
    private readonly DispatcherQueueTimer _hoverCloseTimer;
    private readonly DispatcherQueueTimer _environmentMonitorTimer;
    private readonly DispatcherQueueTimer _pointerHoverPollTimer;

    private IslandShellSettings _settings;
    private PixelRect _lastPlacedBounds;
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

        InitializeComponent();
        SystemBackdrop = new WinUIEx.TransparentTintBackdrop();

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

        ApplySnapshot(_stateController.Current);
    }

    public event EventHandler? OpenSettingsRequested;
    public event EventHandler<IslandPlacementMode>? TogglePlacementModeRequested;

    public void ApplySettings(IslandShellSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _stateController.UpdateSettings(settings);
        ApplySnapshot(_stateController.Current);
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
        _stateController.StateChanged -= OnIslandStateChanged;
        _nativeController.EnvironmentChanged -= OnNativeEnvironmentChanged;
        _nativeController.ToggleHotKeyPressed -= OnToggleHotKeyPressed;
        _nativeController.Dispose();
    }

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

        DispatcherQueue.TryEnqueue(() => ApplySnapshot(snapshot));
    }

    private void ApplySnapshot(IslandStateSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        if (snapshot.VisualState == IslandVisualState.Hidden)
        {
            _lastPlacedBounds = default;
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

        PixelRect targetBounds = IslandPlacementCalculator.CalculateBounds(
            targetMonitor,
            _settings,
            snapshot.TargetWidthDip,
            snapshot.TargetHeightDip);
        _lastPlacedBounds = targetBounds;

        UpdateVisualContent(snapshot, targetMonitor);

        if (snapshot.IsKeyboardFocused)
        {
            _nativeController.SetAllowActivation(true);
            AppWindow.Show(activateWindow: true);
            _nativeController.ApplyPlacement(targetBounds, ensureTopMost: true);
            _nativeController.EnsureTopMost(activate: true);
            OpenSettingsButton.Focus(FocusState.Programmatic);
        }
        else
        {
            _nativeController.SetAllowActivation(false);
            AppWindow.Show(activateWindow: false);
            _nativeController.ApplyPlacement(targetBounds, ensureTopMost: true);
            _nativeController.EnsureTopMost(activate: false);
        }

        AnimateSurfaceEntrance(snapshot);
    }

    private void UpdateVisualContent(IslandStateSnapshot snapshot, DisplayMonitorInfo targetMonitor)
    {
        bool expanded = snapshot.VisualState == IslandVisualState.Expanded;
        CompactStrip.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        ExpandedCard.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;

        double r = snapshot.CornerRadiusDip;
        IslandSurface.CornerRadius = _settings.PlacementMode == IslandPlacementMode.TopEdgeNotch
            ? new CornerRadius(0, 0, r, r)
            : new CornerRadius(r);

        IslandSurface.BorderThickness = _settings.PlacementMode == IslandPlacementMode.TopEdgeNotch
            ? new Thickness(1, 0, 1, 1)
            : new Thickness(1);

        SolidColorBrush dotBrush = new(snapshot.StatusKind switch
        {
            IslandStatusKind.Active => ColorHelper.FromArgb(255, 56, 189, 248),
            IslandStatusKind.Loading => ColorHelper.FromArgb(255, 245, 158, 11),
            IslandStatusKind.Error => ColorHelper.FromArgb(255, 239, 68, 68),
            _ => ColorHelper.FromArgb(255, 56, 189, 248),
        });
        StatusDot.Fill = dotBrush;
        ExpandedStatusDot.Fill = dotBrush;

        CompactLabelText.Text = snapshot.CompactLabel;
        ExpandedHeadlineText.Text = snapshot.CompactLabel;
        ExpandedDetailText.Text = snapshot.DetailSubtitle;
        DisplayMetaText.Text = $"{targetMonitor.FriendlyLabel} • {(_settings.PlacementMode == IslandPlacementMode.TopEdgeNotch ? "Notch" : "Floating")}";

        PinButton.Content = snapshot.IsPinnedExpanded ? "Pinned" : "Pin";
        SwitchModeButton.Content = _settings.PlacementMode == IslandPlacementMode.TopEdgeNotch
            ? "Float Mode"
            : "Notch Mode";
    }

    private void AnimateSurfaceEntrance(IslandStateSnapshot snapshot)
    {
        bool reduceMotion = _settings.ReducedMotion || NativeIslandWindowController.IsSystemReducedMotionEnabled();
        if (reduceMotion)
        {
            return;
        }

        Microsoft.UI.Composition.Visual visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(IslandSurface);
        Compositor compositor = visual.Compositor;

        ScalarKeyFrameAnimation fadeAnim = compositor.CreateScalarKeyFrameAnimation();
        fadeAnim.InsertKeyFrame(0f, 0.85f);
        fadeAnim.InsertKeyFrame(1f, 1.0f);
        fadeAnim.Duration = TimeSpan.FromMilliseconds(140);
        visual.StartAnimation(nameof(visual.Opacity), fadeAnim);

        Vector3KeyFrameAnimation offsetAnim = compositor.CreateVector3KeyFrameAnimation();
        offsetAnim.InsertKeyFrame(0f, new Vector3(0f, snapshot.VisualState == IslandVisualState.Expanded ? -6f : 0f, 0f));
        offsetAnim.InsertKeyFrame(1f, Vector3.Zero);
        offsetAnim.Duration = TimeSpan.FromMilliseconds(160);
        visual.StartAnimation(nameof(visual.Offset), offsetAnim);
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

        if (_stateController.Current.VisualState == IslandVisualState.Expanded && !_stateController.Current.IsPinnedExpanded)
        {
            _hoverCloseTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.HoverCloseDelayMs, 50, 3000));
            _hoverCloseTimer.Start();
        }
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_stateController.Current.VisualState != IslandVisualState.Expanded)
        {
            _hoverOpenTimer.Stop();
            _stateController.ToggleExpanded(fromKeyboard: false);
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
        DispatcherQueue.TryEnqueue(() => ApplySnapshot(_stateController.Current));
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
