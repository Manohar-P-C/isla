using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using ISLA.Windows;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace ISLA.Island;

/// <summary>
/// Optional, non-destructive, fully reversible floating quick-launcher strip positioned above the Windows work-area bottom.
/// Completely separated from OS shell replacement: never alters Explorer, Taskbar, or registry Winlogon settings.
/// </summary>
public sealed partial class QuickDockWindow : Window, IDisposable
{
    private readonly IDisplayMonitorService _monitorService;
    private readonly NativeIslandWindowController _nativeController;
    private bool _isVisible;
    private bool _disposed;

    public QuickDockWindow(IDisplayMonitorService monitorService)
    {
        ArgumentNullException.ThrowIfNull(monitorService);
        _monitorService = monitorService;

        InitializeComponent();
        SystemBackdrop = new WinUIEx.TransparentTintBackdrop();

        nint hwnd = WindowNative.GetWindowHandle(this);
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        _nativeController = new NativeIslandWindowController(hwnd);
        _nativeController.ConfigureTransparentOverlayStyles();
        AppWindow.Hide();
    }

    public event EventHandler<string>? ActionRequested;

    public event EventHandler? HideDockRequested;

    public void RenderDock(
        bool isEnabled,
        bool isSuppressedByFullscreen,
        IReadOnlyList<PinnedWebDestination> destinations,
        IReadOnlyList<AppShortcutItem> shortcuts,
        IslandThemePalette palette,
        string? preferredMonitorDeviceName)
    {
        if (_disposed)
        {
            return;
        }

        if (!isEnabled || isSuppressedByFullscreen)
        {
            if (_isVisible)
            {
                _isVisible = false;
                AppWindow.Hide();
            }

            return;
        }

        DockPillBorder.Background = IslandThemeResources.ToBrush(palette.SurfaceBackground);
        DockPillBorder.BorderBrush = IslandThemeResources.ToBrush(palette.SurfaceBorder);
        DockTitleText.Foreground = IslandThemeResources.ToBrush(palette.SecondaryText);

        Style chipStyle = (Style)RootCanvas.Resources["IslaActionChipButtonStyle"];
        DockItemsPanel.Children.Clear();

        foreach (PinnedWebDestination dest in destinations.Take(5))
        {
            Button btn = new()
            {
                Content = dest.Title,
                Tag = $"web:{dest.Id}",
                Style = chipStyle,
                Padding = new Thickness(9, 3, 9, 3),
            };
            IslandThemeResources.ApplyControlButtonTheme(btn, palette, isPrimary: false);
            btn.Click += OnDockItemClick;
            DockItemsPanel.Children.Add(btn);
        }

        foreach (AppShortcutItem sc in shortcuts.Take(5))
        {
            Button btn = new()
            {
                Content = sc.Name,
                Tag = $"app:{sc.Id}",
                Style = chipStyle,
                Padding = new Thickness(9, 3, 9, 3),
            };
            IslandThemeResources.ApplyControlButtonTheme(btn, palette, isPrimary: true);
            btn.Click += OnDockItemClick;
            DockItemsPanel.Children.Add(btn);
        }

        if (destinations.Count == 0 && shortcuts.Count == 0)
        {
            DockItemsPanel.Children.Add(new TextBlock
            {
                Text = "Pin sites/apps in Drawer",
                Foreground = IslandThemeResources.ToBrush(palette.SecondaryText),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0),
            });
        }

        IslandThemeResources.ApplyControlButtonTheme(HideDockButton, palette, isPrimary: false);

        DisplayMonitorInfo? monitor = _monitorService.GetTargetMonitor(preferredMonitorDeviceName);
        if (monitor is not null)
        {
            int itemCount = Math.Max(1, Math.Min(10, destinations.Count + shortcuts.Count));
            double widthDip = Math.Clamp(180 + (itemCount * 86), 280, Math.Max(320, (monitor.WorkArea.Width / monitor.ScaleFactor) - 48));
            double heightDip = 48.0;
            int widthPx = (int)Math.Round(widthDip * monitor.ScaleFactor);
            int heightPx = (int)Math.Round(heightDip * monitor.ScaleFactor);
            int x = monitor.WorkArea.X + ((monitor.WorkArea.Width - widthPx) / 2);
            int y = monitor.WorkArea.Y + monitor.WorkArea.Height - heightPx - (int)Math.Round(8 * monitor.ScaleFactor);

            _nativeController.ApplyPlacement(new PixelRect(x, y, widthPx, heightPx), ensureTopMost: true);
        }

        if (!_isVisible)
        {
            _isVisible = true;
            AppWindow.Show();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _nativeController.Dispose();
        try { Close(); } catch { }
    }

    private void OnDockItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            ActionRequested?.Invoke(this, tag);
        }
    }

    private void OnHideDockClick(object sender, RoutedEventArgs e) =>
        HideDockRequested?.Invoke(this, EventArgs.Empty);
}
