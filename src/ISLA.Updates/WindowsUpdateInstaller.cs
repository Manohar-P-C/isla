using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using ISLA.Core;
using Microsoft.Win32;

namespace ISLA.Updates;

/// <summary>
/// Coordinates in-place Windows Installer (.msi) upgrades once ISLA exits cleanly.
/// </summary>
public sealed class WindowsUpdateInstaller
{
    private const string UpdaterScriptName = "isla-apply-update.ps1";
    private const string TargetExecutableName = "ISLA.exe";

    private static readonly string[] UninstallRegistryRoots =
    [
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
        @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    private readonly AppPaths _paths;

    public WindowsUpdateInstaller(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    public void CleanupStaleArtifacts()
    {
        if (!Directory.Exists(_paths.UpdatesDirectory))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(_paths.UpdatesDirectory))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, UpdaterScriptName, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    public static string? ResolvePackagedExecutable(string? processPath = null)
    {
        string? candidate = processPath ?? Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        string fullPath = Path.GetFullPath(candidate);
        string fileName = Path.GetFileName(fullPath);
        if (!string.Equals(fileName, TargetExecutableName, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(fullPath))
        {
            return null;
        }

        return fullPath;
    }

    public static bool SupportsAutomaticMsiUpgrade()
    {
        string? exePath = ResolvePackagedExecutable();
        if (exePath is null)
        {
            return false;
        }

        string? installDir = Path.GetDirectoryName(exePath);
        bool registered = OperatingSystem.IsWindows() && HasMatchingMsiUninstallEntry(installDir);
        string? defaultPerUserInstallDir = ResolveDefaultPerUserInstallDir();

        return IsInstalledPackage(
            OperatingSystem.IsWindows(),
            exePath,
            defaultPerUserInstallDir,
            registered);
    }

    public static bool IsInstalledPackage(
        bool isWindows,
        string? currentExePath,
        string? defaultPerUserInstallDir,
        bool msiUninstallRegistered)
    {
        if (!isWindows || string.IsNullOrWhiteSpace(currentExePath))
        {
            return false;
        }

        string fullExePath = Path.GetFullPath(currentExePath);
        string fileName = Path.GetFileName(fullExePath);
        if (!string.Equals(fileName, TargetExecutableName, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(fullExePath))
        {
            return false;
        }

        if (msiUninstallRegistered)
        {
            return true;
        }

        string? exeDir = Path.GetDirectoryName(fullExePath);
        if (string.IsNullOrWhiteSpace(exeDir) || string.IsNullOrWhiteSpace(defaultPerUserInstallDir))
        {
            return false;
        }

        string normalizedExeDir = Path.GetFullPath(exeDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedDefaultDir = Path.GetFullPath(defaultPerUserInstallDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(normalizedExeDir, normalizedDefaultDir, StringComparison.OrdinalIgnoreCase);
    }

    public void StartUpgradeAndQuit(string verifiedMsiPath, Action requestAppExit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verifiedMsiPath);
        ArgumentNullException.ThrowIfNull(requestAppExit);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Automatic MSI upgrades are only supported on Windows.");
        }

        if (!File.Exists(verifiedMsiPath))
        {
            throw new FileNotFoundException("Verified installer not found.", verifiedMsiPath);
        }

        string exePath = ResolvePackagedExecutable()
            ?? throw new InvalidOperationException("Automatic upgrade requires running from installed ISLA.exe.");

        string installDir = Path.GetDirectoryName(exePath)
            ?? throw new InvalidOperationException("Cannot resolve ISLA installation directory.");

        Directory.CreateDirectory(_paths.UpdatesDirectory);
        string scriptPath = Path.Combine(_paths.UpdatesDirectory, UpdaterScriptName);
        string scriptContent = BuildPowerShellUpdaterScript(
            installDir,
            Path.GetFullPath(verifiedMsiPath),
            exePath);

        WriteUtf8WithBom(scriptPath, scriptContent);

        ProcessStartInfo psi = new()
        {
            FileName = "powershell.exe",
            WorkingDirectory = _paths.UpdatesDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-WindowStyle");
        psi.ArgumentList.Add("Hidden");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);

        Process.Start(psi);
        requestAppExit();
    }

    public static string BuildPowerShellUpdaterScript(
        string installDir,
        string msiPath,
        string relaunchExePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(msiPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(relaunchExePath);

        string installDirStr = EnsureTrailingSlash(Path.GetFullPath(installDir));
        string msiStr = Path.GetFullPath(msiPath);
        string exeStr = Path.GetFullPath(relaunchExePath);

        return string.Join("\r\n",
            "$ErrorActionPreference = 'Stop'",
            $"$installPrefix = '{EscapeSingleQuotes(installDirStr)}'",
            $"$msiPath = '{EscapeSingleQuotes(msiStr)}'",
            $"$relaunchExe = '{EscapeSingleQuotes(exeStr)}'",
            string.Empty,
            "for ($i = 0; $i -lt 120; $i++) {",
            "    $running = Get-CimInstance Win32_Process -Filter \"Name = 'ISLA.exe'\" -ErrorAction SilentlyContinue | Where-Object {",
            "        $_.ExecutablePath -and (",
            "            $_.ExecutablePath.StartsWith($installPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or",
            "            $_.ExecutablePath.Equals($relaunchExe, [System.StringComparison]::OrdinalIgnoreCase)",
            "        )",
            "    }",
            "    if (-not $running) { break }",
            "    Start-Sleep -Milliseconds 250",
            "}",
            string.Empty,
            "$proc = Start-Process -FilePath 'msiexec.exe' -ArgumentList @('/i', $msiPath, '/passive', '/norestart') -Wait -PassThru",
            "if ($proc.ExitCode -eq 0 -or $proc.ExitCode -eq 3010) {",
            "    Remove-Item -LiteralPath $msiPath -Force -ErrorAction SilentlyContinue",
            "    if (Test-Path -LiteralPath $relaunchExe) {",
            "        Start-Process -FilePath $relaunchExe",
            "    }",
            "} elseif ($proc.ExitCode -ne 1602) {",
            "    try {",
            "        Add-Type -AssemblyName System.Windows.Forms",
            "        [System.Windows.Forms.MessageBox]::Show(",
            "            \"ISLA update installer exited with code $($proc.ExitCode). You can run the installer manually from:`n$msiPath\",",
            "            'ISLA Update',",
            "            [System.Windows.Forms.MessageBoxButtons]::OK,",
            "            [System.Windows.Forms.MessageBoxIcon]::Warning",
            "        ) | Out-Null",
            "    } catch {}",
            "}",
            string.Empty);
    }

    private static string? ResolveDefaultPerUserInstallDir()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(localAppData)
            ? null
            : Path.Combine(localAppData, "ISLA");
    }

    [SupportedOSPlatform("windows")]
    private static bool HasMatchingMsiUninstallEntry(string? installDir)
    {
        if (string.IsNullOrWhiteSpace(installDir))
        {
            return false;
        }

        string normalizedInstallDir = Path.GetFullPath(installDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            foreach (string rootPath in UninstallRegistryRoots)
            {
                using RegistryKey? uninstallRoot = baseKey.OpenSubKey(rootPath, writable: false);
                if (uninstallRoot is null)
                {
                    continue;
                }

                foreach (string subKeyName in uninstallRoot.GetSubKeyNames())
                {
                    using RegistryKey? entry = uninstallRoot.OpenSubKey(subKeyName, writable: false);
                    string? displayName = entry?.GetValue("DisplayName") as string;
                    string? location = entry?.GetValue("InstallLocation") as string;
                    if (string.IsNullOrWhiteSpace(displayName) ||
                        !displayName.Contains("ISLA", StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(location))
                    {
                        continue;
                    }

                    string normalizedLocation = Path.GetFullPath(location)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                    if (string.Equals(normalizedLocation, normalizedInstallDir, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static void WriteUtf8WithBom(string targetPath, string content)
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        byte[] body = Encoding.UTF8.GetBytes(content);
        byte[] combined = new byte[bom.Length + body.Length];
        bom.CopyTo(combined, 0);
        body.CopyTo(combined, bom.Length);
        File.WriteAllBytes(targetPath, combined);
    }

    private static string EscapeSingleQuotes(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static string EnsureTrailingSlash(string dir) =>
        dir.EndsWith('\\') || dir.EndsWith('/') ? dir : dir + "\\";
}
