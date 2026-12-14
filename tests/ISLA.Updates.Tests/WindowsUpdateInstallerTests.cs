using Xunit;

namespace ISLA.Updates.Tests;

public sealed class WindowsUpdateInstallerTests
{
    [Fact]
    public void IsInstalledPackageValidatesWindowsExecutableAndInstallLocation()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-pkg-{Guid.NewGuid():N}");
        string installDir = Path.Combine(tempRoot, "ISLA");
        string exePath = Path.Combine(installDir, "ISLA.exe");
        string otherExePath = Path.Combine(tempRoot, "Other", "ISLA.exe");

        try
        {
            Directory.CreateDirectory(installDir);
            Directory.CreateDirectory(Path.GetDirectoryName(otherExePath)!);
            File.WriteAllBytes(exePath, []);
            File.WriteAllBytes(otherExePath, []);

            Assert.True(WindowsUpdateInstaller.IsInstalledPackage(true, exePath, installDir, false));
            Assert.False(WindowsUpdateInstaller.IsInstalledPackage(false, exePath, installDir, true));
            Assert.False(WindowsUpdateInstaller.IsInstalledPackage(true, otherExePath, installDir, false));
            Assert.True(WindowsUpdateInstaller.IsInstalledPackage(true, otherExePath, installDir, true));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void BuildPowerShellUpdaterScriptContainsMsiexecUpgradeAndRelaunch()
    {
        string script = WindowsUpdateInstaller.BuildPowerShellUpdaterScript(
            @"C:\Users\demo\AppData\Local\ISLA",
            @"C:\Users\demo\AppData\Local\ISLA\updates\ISLA-0.2.0.msi",
            @"C:\Users\demo\AppData\Local\ISLA\ISLA.exe");

        Assert.Contains("Name = 'ISLA.exe'", script, StringComparison.Ordinal);
        Assert.Contains("'msiexec.exe'", script, StringComparison.Ordinal);
        Assert.Contains("'/passive', '/norestart'", script, StringComparison.Ordinal);
        Assert.Contains("Start-Process -FilePath $relaunchExe", script, StringComparison.Ordinal);
    }
}
