using System.Runtime.InteropServices;

namespace ISLA.Windows;

/// <summary>
/// Reports host Windows version and architecture compatibility for ISLA.
/// </summary>
public static class WindowsEnvironmentInfo
{
    public static bool IsWindows64Bit =>
        OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture == Architecture.X64;

    public static Version CurrentOsVersion => Environment.OSVersion.Version;

    public static uint CurrentProcessId => global::Windows.Win32.PInvoke.GetCurrentProcessId();
}
