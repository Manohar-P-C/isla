using System.Diagnostics;
using ISLA.Core;
using ISLA.Updates;
using ISLA.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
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
    private readonly ILogger<MainWindow> _logger;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private ReleaseInfo? _availableRelease;
    private bool _suppressStartupToggleEvent;
    private bool _disposed;

    public MainWindow(
        AppInfo appInfo,
        AppPaths paths,
        UpdateCoordinator updateCoordinator,
        ILogger<MainWindow> logger)
    {
        ArgumentNullException.ThrowIfNull(appInfo);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(updateCoordinator);
        ArgumentNullException.ThrowIfNull(logger);

        _appInfo = appInfo;
        _paths = paths;
        _updateCoordinator = updateCoordinator;
        _logger = logger;

        InitializeComponent();
        ConfigureWindowChrome();
        PopulateInitialState();
        Closed += OnWindowClosed;
        _ = RunStartupUpdateCheckAsync();
    }

    private void ConfigureWindowChrome()
    {
        Title = $"{_appInfo.ProductName} v{_appInfo.VersionText}";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new SizeInt32(640, 520));

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "isla.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }
    }

    private void PopulateInitialState()
    {
        string mode = WindowsUpdateInstaller.SupportsAutomaticMsiUpgrade()
            ? "Installed desktop app (in-app updates ready)"
            : "Development / portable execution";

        SubtitleText.Text = $"Version v{_appInfo.VersionText}  •  {mode}";
        UpdateStatusText.Text = $"Installed version: v{_appInfo.VersionText}. Automatic update checks are enabled.";

        string? packagedExe = WindowsUpdateInstaller.ResolvePackagedExecutable();
        _suppressStartupToggleEvent = true;
        try
        {
            LaunchAtStartupToggle.IsOn = WindowsStartupManager.IsEnabled();
            LaunchAtStartupToggle.IsEnabled = WindowsStartupManager.IsSupportedExecutable(packagedExe);
            StartupNoteText.Text = LaunchAtStartupToggle.IsEnabled
                ? $"Packaged executable: {packagedExe}"
                : "Startup registration becomes active when running from installed ISLA.exe.";
        }
        finally
        {
            _suppressStartupToggleEvent = false;
        }
    }

    private async Task RunStartupUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4), _lifetimeCts.Token);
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
            UpdateStatusText.Text = "Checking GitHub Releases for a newer version of ISLA...";
        }

        try
        {
            UpdateCheckResult result = await _updateCoordinator.CheckForUpdatesAsync(_lifetimeCts.Token);
            UpdateProgressBar.Visibility = Visibility.Collapsed;

            switch (result.Status)
            {
                case UpdateCheckStatus.UpToDate:
                    _availableRelease = null;
                    if (userInitiated)
                    {
                        UpdateStatusText.Text = result.Message;
                    }
                    break;

                case UpdateCheckStatus.UpdateAvailable:
                    _availableRelease = result.AvailableRelease;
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
                requestAppExit: () => DispatcherQueue.TryEnqueue(Close),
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

    private void OnLaunchAtStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressStartupToggleEvent)
        {
            return;
        }

        string? exePath = WindowsUpdateInstaller.ResolvePackagedExecutable();
        if (exePath is null)
        {
            return;
        }

        try
        {
            WindowsStartupManager.SetEnabled(LaunchAtStartupToggle.IsOn, exePath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUiOperationFailed(_logger, ex, "toggle Windows startup");
            _suppressStartupToggleEvent = true;
            LaunchAtStartupToggle.IsOn = !LaunchAtStartupToggle.IsOn;
            _suppressStartupToggleEvent = false;
        }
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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Dispose();
    }

    [LoggerMessage(EventId = 3101, Level = LogLevel.Warning, Message = "UI action '{ActionName}' failed.")]
    private static partial void LogUiOperationFailed(ILogger logger, Exception exception, string actionName);
}
