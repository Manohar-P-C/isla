using Microsoft.Win32;

namespace ISLA.Windows;

/// <summary>
/// Manages optional per-user launch-at-sign-in registration via HKCU Run without admin privileges.
/// </summary>
public static class WindowsStartupManager
{
    private const string RunSubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string EntryName = "ISLA";

    public static bool IsSupportedExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        string fileName = Path.GetFileName(executablePath);
        return string.Equals(fileName, "ISLA.exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(executablePath);
    }

    public static string? GetConfiguredCommand()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using RegistryKey? runKey = Registry.CurrentUser.OpenSubKey(RunSubKeyPath, writable: false);
        return runKey?.GetValue(EntryName) as string;
    }

    public static bool IsEnabled() => !string.IsNullOrWhiteSpace(GetConfiguredCommand());

    public static void SetEnabled(bool enabled, string executablePath, bool startMinimized = true)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using RegistryKey runKey = Registry.CurrentUser.CreateSubKey(RunSubKeyPath, writable: true);
        if (!enabled)
        {
            runKey.DeleteValue(EntryName, throwOnMissingValue: false);
            return;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (!IsSupportedExecutable(executablePath))
        {
            throw new InvalidOperationException("Startup registration is only allowed for packaged ISLA.exe.");
        }

        string quotedPath = $"\"{Path.GetFullPath(executablePath)}\"";
        string command = startMinimized ? $"{quotedPath} --minimized" : quotedPath;
        runKey.SetValue(EntryName, command, RegistryValueKind.String);
    }
}
