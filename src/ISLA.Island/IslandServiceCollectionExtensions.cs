using ISLA.Core.Island;
using Microsoft.Extensions.DependencyInjection;

namespace ISLA.Island;

public static class IslandServiceCollectionExtensions
{
    public static IServiceCollection AddIslaIsland(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IslandStateController>();
        services.AddSingleton<IslandWindow>();
        return services;
    }
}
