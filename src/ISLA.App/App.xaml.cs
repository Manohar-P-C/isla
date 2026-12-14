using ISLA.Core;
using ISLA.Core.Hosting;
using ISLA.Storage;
using ISLA.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

namespace ISLA.App;

/// <summary>
/// Application entry point for ISLA, configuring DI, lifecycle isolation, and the host window.
/// </summary>
public sealed partial class App : Application, IDisposable
{
    private ServiceProvider? _services;
    private MainWindow? _mainWindow;
    private bool _disposed;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        ServiceCollection services = new();
        services.AddIslaCore();
        services.AddIslaStorage();
        services.AddIslaUpdates();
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

        _mainWindow = _services.GetRequiredService<MainWindow>();
        _mainWindow.Closed += OnMainWindowClosed;
        _mainWindow.Activate();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services?.Dispose();
        _services = null;
    }

    private async void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        if (_services is null)
        {
            return;
        }

        try
        {
            IslaLifecycleCoordinator lifecycle = _services.GetRequiredService<IslaLifecycleCoordinator>();
            await lifecycle.ShutdownAllAsync();
        }
        finally
        {
            Dispose();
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
