using Xunit;

namespace ISLA.Windows.Tests;

public sealed class AppLauncherTests
{
    [Fact]
    public void LauncherRejectsUnsafeUrlsMissingPathsAndShellMetacharacters()
    {
        Win32AppLauncherService launcher = new();

        Assert.False(launcher.TryOpenWebUrl("javascript:alert(1)", out string? jsErr));
        Assert.Contains("Blocked unsupported URL scheme", jsErr, StringComparison.Ordinal);

        Assert.False(launcher.TryOpenWebUrl("file:///C:/Windows/win.ini", out _));

        Assert.False(launcher.TryLaunchShortcutTarget("notepad.exe && calc.exe", out string? shellErr));
        Assert.Contains("forbidden shell metacharacters", shellErr, StringComparison.OrdinalIgnoreCase);

        Assert.False(launcher.TryLaunchShortcutTarget(@"C:\NonExistent\MissingApp12345.exe", out string? missErr));
        Assert.Contains("does not exist", missErr, StringComparison.OrdinalIgnoreCase);

        Assert.True(Win32AppLauncherService.TryResolveBareExecutable("notepad", out string? notepadPath));
        Assert.True(File.Exists(notepadPath));

        IReadOnlyList<string> active = launcher.QueryRunningProcessStems(["definitely_not_running_isla_xyz"]);
        Assert.Empty(active);
    }
}
