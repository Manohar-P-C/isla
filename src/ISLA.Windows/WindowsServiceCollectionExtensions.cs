using Microsoft.Extensions.DependencyInjection;

namespace ISLA.Windows;

public static class WindowsServiceCollectionExtensions
{
    public static IServiceCollection AddIslaWindows(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IDisplayMonitorService, DisplayMonitorService>();
        services.AddSingleton<IFullscreenDetector, FullscreenDetector>();
        return services;
    }
}
