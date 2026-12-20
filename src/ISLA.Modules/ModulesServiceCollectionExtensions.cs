using ISLA.Core.Modules;
using ISLA.Modules.Clipboard;
using ISLA.Modules.FileShelf;
using ISLA.Modules.Gaming;
using ISLA.Modules.AgentMonitor;
using ISLA.Modules.Media;
using ISLA.Modules.Notifications;
using ISLA.Modules.PhoneDeck;
using ISLA.Modules.SystemControls;
using ISLA.Modules.WebDrawer;
using ISLA.Modules.Widgets;
using Microsoft.Extensions.DependencyInjection;

namespace ISLA.Modules;

/// <summary>
/// Registers ISLA everyday, widget, and notification modules and their platform backends into DI.
/// </summary>
public static class ModulesServiceCollectionExtensions
{
    public static IServiceCollection AddIslaModules(
        this IServiceCollection services,
        SynchronizationContext? uiSynchronizationContext = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IWindowsMediaBackend, WindowsMediaBackend>();
        services.AddSingleton<IClipboardBackend>(_ => new WindowsClipboardBackend(uiSynchronizationContext));
        services.AddSingleton<IFileTransferService, FileTransferService>();
        services.AddSingleton<IFileShellLauncher, WindowsFileShellLauncher>();
        services.AddSingleton<ICalendarBackend, WindowsCalendarBackend>();
        services.AddSingleton<IWeatherProvider, OpenMeteoWeatherProvider>();

        services.AddSingleton<IIslaModule, MediaModule>();
        services.AddSingleton<IIslaModule, ClipboardModule>();
        services.AddSingleton<IIslaModule, FileShelfModule>();
        services.AddSingleton<IIslaModule, WidgetsModule>();
        services.AddSingleton<IIslaModule, NotificationsModule>();
        services.AddSingleton<IIslaModule, SystemControlsModule>();
        services.AddSingleton<IIslaModule, GamingPerformanceModule>();
        services.AddSingleton<IIslaModule, PhoneDeckModule>();
        services.AddSingleton<IIslaModule, AgentMonitorModule>();
        services.AddSingleton<IIslaModule, WebDrawerModule>();
        return services;
    }
}
