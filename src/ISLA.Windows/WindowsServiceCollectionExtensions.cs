using Microsoft.Extensions.DependencyInjection;

namespace ISLA.Windows;

public static class WindowsServiceCollectionExtensions
{
    public static IServiceCollection AddIslaWindows(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IDisplayMonitorService, DisplayMonitorService>();
        services.AddSingleton<IFullscreenDetector, FullscreenDetector>();
        services.AddSingleton<Win32ClipboardBridge>();
        services.AddSingleton<IClipboardMonitorBridge>(sp => sp.GetRequiredService<Win32ClipboardBridge>());
        services.AddSingleton<ISystemPowerBatteryService, Win32PowerBatteryService>();
        services.AddSingleton<IWindowsNotificationBridge, WindowsNotificationListenerBridge>();
        services.AddSingleton<ISystemControlService, Win32SystemControlService>();
        services.AddSingleton<IPerformanceMetricsService, Win32PerformanceMetricsService>();
        services.AddSingleton<INetworkDiscoveryService, LocalNetworkDiscoveryService>();
        services.AddSingleton<ISecretProtector, Win32SecretProtector>();
        services.AddSingleton<IRemoteInputService, Win32RemoteInputService>();
        services.AddSingleton<IAppLauncherService, Win32AppLauncherService>();
        return services;
    }
}
