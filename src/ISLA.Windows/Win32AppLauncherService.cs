using System.Buffers;
using System.Diagnostics;
using ISLA.Core.Modules;

namespace ISLA.Windows;

/// <summary>
/// Safely launches validated web URLs, existing local application shortcuts, and reads opt-in process presence hints.
/// Never invokes shell command-line interpolation or arbitrary network commands.
/// </summary>
public interface IAppLauncherService
{
    bool TryOpenWebUrl(string url, out string? errorMessage);

    bool TryLaunchShortcutTarget(string targetPath, out string? errorMessage);

    IReadOnlyList<string> QueryRunningProcessStems(IEnumerable<string> allowlistedStems);
}

public sealed class Win32AppLauncherService : IAppLauncherService
{
    private static readonly SearchValues<char> ForbiddenShellChars = SearchValues.Create("&|;<>`\n\r");

    public bool TryOpenWebUrl(string url, out string? errorMessage)
    {
        if (!WebDestinationValidator.TryValidateWebUrl(url, out string normalized, out errorMessage))
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            errorMessage = "Desktop browser launcher is only active on Windows hosts.";
            return false;
        }

        return StartDirectTarget(normalized, out errorMessage);
    }

    public bool TryLaunchShortcutTarget(string targetPath, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            errorMessage = "Shortcut target path is empty.";
            return false;
        }

        string trimmed = targetPath.Trim();
        if (trimmed.IndexOfAny(ForbiddenShellChars) >= 0)
        {
            errorMessage = "Rejected shortcut target containing forbidden shell metacharacters.";
            return false;
        }

        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return TryOpenWebUrl(trimmed, out errorMessage);
        }

        if (trimmed.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
        {
            return StartDirectTarget(trimmed, out errorMessage);
        }

        string unquoted = trimmed.Trim('"');
        if (File.Exists(unquoted) || Directory.Exists(unquoted))
        {
            return StartDirectTarget(Path.GetFullPath(unquoted), out errorMessage);
        }

        // Resolve documented standard Windows executable names strictly from System32/WindowsApps/PATH if single safe filename
        if (TryResolveBareExecutable(unquoted, out string? resolvedExe))
        {
            return StartDirectTarget(resolvedExe!, out errorMessage);
        }

        errorMessage = $"Shortcut target '{unquoted}' does not exist.";
        return false;
    }

    public IReadOnlyList<string> QueryRunningProcessStems(IEnumerable<string> allowlistedStems)
    {
        ArgumentNullException.ThrowIfNull(allowlistedStems);

        List<string> active = [];
        foreach (string rawStem in allowlistedStems)
        {
            string stem = Path.GetFileNameWithoutExtension(rawStem.Trim());
            if (string.IsNullOrWhiteSpace(stem))
            {
                continue;
            }

            Process[] procs = Process.GetProcessesByName(stem);
            try
            {
                if (procs.Length > 0)
                {
                    active.Add(stem);
                }
            }
            finally
            {
                foreach (Process p in procs)
                {
                    p.Dispose();
                }
            }
        }

        return active;
    }

    internal static bool TryResolveBareExecutable(string candidate, out string? resolvedPath)
    {
        resolvedPath = null;
        if (candidate.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            candidate.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal) ||
            candidate.Contains(' ', StringComparison.Ordinal))
        {
            return false;
        }

        string exeName = candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? candidate
            : $"{candidate}.exe";

        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string sysCandidate = Path.Combine(sys32, exeName);
        if (File.Exists(sysCandidate))
        {
            resolvedPath = sysCandidate;
            return true;
        }

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string winCandidate = Path.Combine(winDir, exeName);
        if (File.Exists(winCandidate))
        {
            resolvedPath = winCandidate;
            return true;
        }

        return false;
    }

    private static bool StartDirectTarget(string target, out string? errorMessage)
    {
        errorMessage = null;
        if (!OperatingSystem.IsWindows())
        {
            errorMessage = "Windows process launch requires a Windows host.";
            return false;
        }

        try
        {
            ProcessStartInfo startInfo = new(target)
            {
                UseShellExecute = true,
            };
            Process.Start(startInfo)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }
}
