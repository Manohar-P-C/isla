using Xunit;

namespace ISLA.Core.Tests;

public sealed class AppPathsTests
{
    [Fact]
    public void EnsureDirectoriesExistCreatesExpectedSubfolders()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-paths-{Guid.NewGuid():N}");
        try
        {
            AppPaths paths = new(tempRoot);
            paths.EnsureDirectoriesExist();

            Assert.True(Directory.Exists(paths.RootDirectory));
            Assert.True(Directory.Exists(paths.DataDirectory));
            Assert.True(Directory.Exists(paths.LogsDirectory));
            Assert.True(Directory.Exists(paths.UpdatesDirectory));
            Assert.Equal(Path.Combine(paths.DataDirectory, "isla.db"), paths.DatabasePath);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
