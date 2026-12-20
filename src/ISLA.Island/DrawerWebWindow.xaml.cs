using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using ISLA.Windows;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ISLA.Island;

/// <summary>
/// Companion WinUI 3 <see cref="Microsoft.UI.Xaml.Controls.WebView2"/> drawer window displaying validated https:// / http:// destinations
/// with safe default-browser fallback and clean window hiding/disposal.
/// </summary>
public sealed partial class DrawerWebWindow : Window, IDisposable
{
    private readonly IDisplayMonitorService _monitorService;
    private readonly IAppLauncherService _launcher;
    private string? _currentUrl;
    private bool _coreReady;
    private bool _allowClose;
    private bool _disposed;

    public DrawerWebWindow(IDisplayMonitorService monitorService, IAppLauncherService launcher)
    {
        ArgumentNullException.ThrowIfNull(monitorService);
        ArgumentNullException.ThrowIfNull(launcher);

        _monitorService = monitorService;
        _launcher = launcher;

        InitializeComponent();
        Title = "ISLA Web Drawer";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Closing += OnAppWindowClosing;
    }

    public event EventHandler? DrawerHidden;

    public async Task OpenDestinationAsync(string url, string title, IslandThemePalette palette, string? monitorDeviceName)
    {
        if (_disposed || !WebDestinationValidator.TryValidateWebUrl(url, out string normalizedUrl, out _))
        {
            return;
        }

        _currentUrl = normalizedUrl;
        TitleText.Text = string.IsNullOrWhiteSpace(title) ? "Web Drawer" : title;
        UrlText.Text = normalizedUrl;
        ApplyTheme(palette);
        PositionDrawer(monitorDeviceName);

        AppWindow.Show();
        Activate();

        try
        {
            if (!_coreReady)
            {
                await BrowserView.EnsureCoreWebView2Async();
                if (BrowserView.CoreWebView2 is not null)
                {
                    BrowserView.NavigationCompleted += OnWebNavigationCompleted;
                }

                _coreReady = true;
            }

            BrowserView.DefaultBackgroundColor = global::Windows.UI.Color.FromArgb(
                palette.SurfaceBackground.A,
                palette.SurfaceBackground.R,
                palette.SurfaceBackground.G,
                palette.SurfaceBackground.B);
            FallbackPanel.Visibility = Visibility.Collapsed;
            BrowserView.Visibility = Visibility.Visible;
            BrowserView.Source = new Uri(normalizedUrl);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            BrowserView.Visibility = Visibility.Collapsed;
            FallbackPanel.Visibility = Visibility.Visible;
            FallbackText.Text = $"Embedded WebView2 unavailable ({ex.Message}). Open safely in your default browser instead.";
        }
    }

    public void HideDrawer()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (_coreReady)
            {
                BrowserView.Source = new Uri("about:blank");
            }

            AppWindow.Hide();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _allowClose = true;
        AppWindow.Closing -= OnAppWindowClosing;
        if (_coreReady)
        {
            BrowserView.NavigationCompleted -= OnWebNavigationCompleted;
        }
        try { Close(); } catch { }
    }

    private void ApplyTheme(IslandThemePalette palette)
    {
        RootGrid.Background = IslandThemeResources.ToBrush(palette.SurfaceBackground);
        TitleText.Foreground = IslandThemeResources.ToBrush(palette.PrimaryText);
        UrlText.Foreground = IslandThemeResources.ToBrush(palette.SecondaryText);
        ContentHostBorder.BorderBrush = IslandThemeResources.ToBrush(palette.ControlBorder);
        FallbackText.Foreground = IslandThemeResources.ToBrush(palette.SecondaryText);

        IslandThemeResources.ApplyControlButtonTheme(BackButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(ReloadButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(BrowserButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(CloseButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(FallbackBrowserButton, palette, isPrimary: true);
    }

    private void PositionDrawer(string? monitorDeviceName)
    {
        DisplayMonitorInfo? monitor = _monitorService.GetTargetMonitor(monitorDeviceName);
        if (monitor is null)
        {
            AppWindow.Resize(new SizeInt32(620, 780));
            return;
        }

        // Leave clear breathing room to the right of the centered expanded Island on 1080p+/1200p+ displays.
        int width = Math.Min(556, Math.Max(380, (int)(370 * monitor.ScaleFactor)));
        int height = Math.Min(monitor.WorkArea.Height - 80, (int)(580 * monitor.ScaleFactor));
        int x = Math.Max(monitor.WorkArea.X + 16, monitor.WorkArea.X + monitor.WorkArea.Width - width - 16);
        int y = monitor.WorkArea.Y + 48;
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    private void OnWebNavigationCompleted(
        Microsoft.UI.Xaml.Controls.WebView2 sender,
        Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_disposed || args.IsSuccess)
        {
            return;
        }

        // Ignore user-initiated aborts when closing or switching URLs.
        if (args.WebErrorStatus == Microsoft.Web.WebView2.Core.CoreWebView2WebErrorStatus.OperationCanceled)
        {
            return;
        }

        FallbackPanel.Visibility = Visibility.Visible;
        FallbackText.Text = $"Could not display page inline ({args.WebErrorStatus}). Open safely in your default browser instead.";
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_coreReady && BrowserView.CanGoBack)
        {
            BrowserView.GoBack();
        }
    }

    private void OnReloadClick(object sender, RoutedEventArgs e)
    {
        if (_coreReady)
        {
            BrowserView.Reload();
        }
    }

    private void OnOpenExternalClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentUrl))
        {
            _ = _launcher.TryOpenWebUrl(_currentUrl, out _);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        HideDrawer();
        DrawerHidden?.Invoke(this, EventArgs.Empty);
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_allowClose)
        {
            args.Cancel = true;
            HideDrawer();
            DrawerHidden?.Invoke(this, EventArgs.Empty);
        }
    }
}
