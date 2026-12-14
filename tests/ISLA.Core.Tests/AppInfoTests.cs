using Xunit;

namespace ISLA.Core.Tests;

public sealed class AppInfoTests
{
    [Fact]
    public void NormalizeInformationalVersionStripsBuildMetadata()
    {
        string? normalized = AppInfo.NormalizeInformationalVersion("0.1.0+abc1234");
        Assert.Equal("0.1.0", normalized);
    }

    [Fact]
    public void FromEntryAssemblyReturnsValidIslaMetadata()
    {
        AppInfo info = AppInfo.FromEntryAssembly();
        Assert.Equal("ISLA", info.ProductName);
        Assert.Equal(AppInfo.DefaultRepositorySlug, info.RepositorySlug);
        Assert.False(string.IsNullOrWhiteSpace(info.VersionText));
    }
}
