using ISLA.Core;
using ISLA.Core.Hosting;
using ISLA.Core.Island;
using ISLA.Core.Modules;
using ISLA.Core.Settings;
using ISLA.Island;
using ISLA.Modules;
using ISLA.Storage;
using ISLA.Updates;
using ISLA.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace ISLA.App;

/// <summary>
/// Application entry point for ISLA, configuring DI, lifecycle isolation, island shell, tray icon, and host settings window.
/// </summary>
public sealed partial class App : Application, IDisposable
{
    private const string SingleInstanceMutexName = @"Local\ISLA-Desktop-SingleInstance";

    private Mutex? _singleInstanceMutex;
    private ServiceProvider? _services;
    private MainWindow? _mainWindow;
    private IslandWindow? _islandWindow;
    private TrayIconController? _trayIcon;
    private bool _isShuttingDown;
    private bool _disposed;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Exit();
            return;
        }

        ServiceCollection services = new();
        services.AddIslaCore();
        services.AddIslaStorage();
        services.AddIslaUpdates();
        services.AddIslaWindows();
        services.AddIslaModules(SynchronizationContext.Current);
        services.AddIslaIsland();
        services.AddSingleton<IIslaModule, SampleCompanionModule>();
        services.AddSingleton<IslandSettingsCoordinator>();
        services.AddSingleton<MainWindow>();

        _services = services.BuildServiceProvider();

        ILogger<App> logger = _services.GetRequiredService<ILogger<App>>();
        AppInfo info = _services.GetRequiredService<AppInfo>();
        LogAppStarting(logger, info.VersionText);

        IslaLifecycleCoordinator lifecycle = _services.GetRequiredService<IslaLifecycleCoordinator>();
        LifecycleSummary initSummary = await lifecycle.InitializeAllAsync();
        if (initSummary.HasFailures)
        {
            LogLifecycleWarning(logger, initSummary.Failed.Count);
        }

        _islandWindow = _services.GetRequiredService<IslandWindow>();
        _mainWindow = _services.GetRequiredService<MainWindow>();

        IslandSettingsCoordinator settingsCoordinator = _services.GetRequiredService<IslandSettingsCoordinator>();
        await settingsCoordinator.LoadAndApplyAsync();

        WireShellEvents(settingsCoordinator);
        InitializeTrayIcon();

        _mainWindow.ExitAppRequested += (_, _) => _ = ShutdownAndExitAsync();

        bool startMinimized = Environment.GetCommandLineArgs()
            .Any(arg => string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));

        if (!startMinimized)
        {
            _mainWindow.ShowAndActivate();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _trayIcon?.Dispose();
        _trayIcon = null;
        _islandWindow?.Dispose();
        _islandWindow = null;
        _mainWindow?.Dispose();
        _mainWindow = null;
        _services?.Dispose();
        _services = null;
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
    }

    private void WireShellEvents(IslandSettingsCoordinator settingsCoordinator)
    {
        if (_islandWindow is null || _mainWindow is null)
        {
            return;
        }

        _islandWindow.OpenSettingsRequested += (_, _) => _mainWindow.ShowAndActivate();
        _islandWindow.TogglePlacementModeRequested += (_, mode) =>
        {
            IslandShellSettings next = settingsCoordinator.CurrentSettings with
            {
                PlacementMode = mode,
            };
            _ = settingsCoordinator.UpdateSettingsAsync(next);
        };

        _mainWindow.UpdateAvailabilityChanged += (_, release) =>
        {
            if (release is not null)
            {
                _islandWindow.SetStatus(
                    IslandStatusKind.Active,
                    $"Update {release.TagName}",
                    $"ISLA {release.TagName} is ready to install in Settings.");
            }
            else
            {
                _islandWindow.SetStatus(
                    IslandStatusKind.Idle,
                    "ISLA",
                    "Desktop companion ready");
            }
        };
    }

    private void InitializeTrayIcon()
    {
        if (_mainWindow is null || _services is null)
        {
            return;
        }

        nint ownerHwnd = WindowNative.GetWindowHandle(_mainWindow);
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "isla.ico");
        _trayIcon = new TrayIconController(ownerHwnd, iconPath);

        IslandSettingsCoordinator settingsCoordinator = _services.GetRequiredService<IslandSettingsCoordinator>();
        _trayIcon.ToggleIslandRequested += (_, _) =>
        {
            _mainWindow.DispatcherQueue.TryEnqueue(() =>
            {
                IslandShellSettings current = settingsCoordinator.CurrentSettings;
                _ = settingsCoordinator.UpdateSettingsAsync(current with { IsEnabled = !current.IsEnabled });
            });
        };
        _trayIcon.OpenSettingsRequested += (_, _) =>
        {
            _mainWindow.DispatcherQueue.TryEnqueue(_mainWindow.ShowAndActivate);
        };
        _trayIcon.ExitRequested += (_, _) =>
        {
            _mainWindow.DispatcherQueue.TryEnqueue(() => _ = ShutdownAndExitAsync());
        };
    }

    private async Task ShutdownAndExitAsync()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        try
        {
            if (_services is not null)
            {
                IslaLifecycleCoordinator lifecycle = _services.GetRequiredService<IslaLifecycleCoordinator>();
                await lifecycle.ShutdownAllAsync();
            }

            _mainWindow?.ForceClose();
            _islandWindow?.Close();
        }
        finally
        {
            Dispose();
            Exit();
        }
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        if (_services is not null)
        {
            ILogger<App> logger = _services.GetRequiredService<ILogger<App>>();
            LogUnhandledException(logger, e.Exception);
        }
    }

    [LoggerMessage(EventId = 3001, Level = LogLevel.Information, Message = "Launching ISLA v{Version}.")]
    private static partial void LogAppStarting(ILogger logger, string version);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Warning, Message = "ISLA started with {FailureCount} degraded subsystem(s).")]
    private static partial void LogLifecycleWarning(ILogger logger, int failureCount);

    [LoggerMessage(EventId = 3003, Level = LogLevel.Critical, Message = "Unhandled UI exception occurred.")]
    private static partial void LogUnhandledException(ILogger logger, Exception exception);
}
