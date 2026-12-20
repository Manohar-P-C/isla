using System.Globalization;
using System.Runtime.InteropServices;

namespace ISLA.Windows;

/// <summary>
/// Reports host Windows version, architecture compatibility, and OS accessibility/motion preferences for ISLA.
/// </summary>
public static class WindowsEnvironmentInfo
{
    private static readonly Version MinimumSupportedBuild = new(10, 0, 19041);

    public static bool IsWindows64Bit =>
        OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture == Architecture.X64;

    public static Version CurrentOsVersion => Environment.OSVersion.Version;

    public static bool IsSupportedWindowsBuild =>
        OperatingSystem.IsWindows() && CurrentOsVersion >= MinimumSupportedBuild;

    public static uint CurrentProcessId => global::Windows.Win32.PInvoke.GetCurrentProcessId();

    /// <summary>
    /// Returns true when Windows has client-area animations disabled (Settings > Accessibility > Visual effects > Animation effects = Off).
    /// </summary>
    public static unsafe bool IsSystemReducedMotionPreferred()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        int animationsEnabled = 1;
        bool queried = global::Windows.Win32.PInvoke.SystemParametersInfo(
            global::Windows.Win32.UI.WindowsAndMessaging.SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETCLIENTAREAANIMATION,
            0,
            &animationsEnabled,
            0);

        return queried && animationsEnabled == 0;
    }

    public static string DescribeEnvironment() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"Windows {CurrentOsVersion} ({RuntimeInformation.OSArchitecture}), SupportedBuild={IsSupportedWindowsBuild}, SystemReducedMotion={IsSystemReducedMotionPreferred()}, PID={CurrentProcessId}");
}
