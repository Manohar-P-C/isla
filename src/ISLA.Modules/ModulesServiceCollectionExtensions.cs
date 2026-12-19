using ISLA.Core.Modules;
using ISLA.Modules.Clipboard;
using ISLA.Modules.FileShelf;
using ISLA.Modules.Media;
using Microsoft.Extensions.DependencyInjection;

namespace ISLA.Modules;

/// <summary>
/// Registers ISLA everyday modules (Media, Clipboard, File Shelf) and their platform backends into DI.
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

        services.AddSingleton<IIslaModule, MediaModule>();
        services.AddSingleton<IIslaModule, ClipboardModule>();
        services.AddSingleton<IIslaModule, FileShelfModule>();
        return services;
    }
}
