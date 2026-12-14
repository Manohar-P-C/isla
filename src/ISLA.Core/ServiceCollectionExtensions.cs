using ISLA.Core.Diagnostics;
using ISLA.Core.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ISLA.Core;

/// <summary>
/// Registers core ISLA metadata, paths, privacy-safe diagnostics, and lifecycle services.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIslaCore(
        this IServiceCollection services,
        string? rootDirectory = null,
        LogLevel minimumLogLevel = LogLevel.Information)
    {
        ArgumentNullException.ThrowIfNull(services);

        AppPaths paths = new(rootDirectory);
        paths.EnsureDirectoriesExist();

        services.AddSingleton(AppInfo.FromEntryAssembly());
        services.AddSingleton(paths);
        services.AddSingleton(TimeProvider.System);
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(minimumLogLevel);
            builder.AddProvider(new JsonLinesFileLoggerProvider(paths));
        });
        services.AddSingleton<IslaLifecycleCoordinator>();

        return services;
    }
}
