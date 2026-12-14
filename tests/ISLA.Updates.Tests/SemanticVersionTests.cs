using Xunit;

namespace ISLA.Updates.Tests;

public sealed class SemanticVersionTests
{
    [Theory]
    [InlineData("0.2.0", "0.1.9", true)]
    [InlineData("v1.0.0", "0.9.9", true)]
    [InlineData("0.2.0", "0.2.0-beta.1", true)]
    [InlineData("0.2.0-beta.2", "0.2.0-beta.1", true)]
    [InlineData("0.1.0", "0.1.0", false)]
    [InlineData("0.1.0", "0.2.0", false)]
    public void IsNewerThanFollowsSemVerPrecedence(string candidate, string current, bool expectedNewer)
    {
        Assert.True(SemanticVersion.TryParse(candidate, out SemanticVersion? candidateVer));
        Assert.True(SemanticVersion.TryParse(current, out SemanticVersion? currentVer));
        Assert.Equal(expectedNewer, candidateVer!.IsNewerThan(currentVer!));
    }
}
