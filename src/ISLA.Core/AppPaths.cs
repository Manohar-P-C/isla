namespace ISLA.Core;

/// <summary>
/// Resolves per-user data, log, and update staging directories for ISLA.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string? rootDirectory = null)
    {
        string resolvedRoot = string.IsNullOrWhiteSpace(rootDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ISLA")
            : rootDirectory;

        RootDirectory = Path.GetFullPath(resolvedRoot);
        DataDirectory = Path.Combine(RootDirectory, "data");
        LogsDirectory = Path.Combine(RootDirectory, "logs");
        UpdatesDirectory = Path.Combine(RootDirectory, "updates");
        DatabasePath = Path.Combine(DataDirectory, "isla.db");
    }

    public string RootDirectory { get; }
    public string DataDirectory { get; }
    public string LogsDirectory { get; }
    public string UpdatesDirectory { get; }
    public string DatabasePath { get; }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(UpdatesDirectory);
    }
}
