using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace ISLA.Updates.Tests;

public sealed class GitHubReleaseClientTests
{
    [Fact]
    public void ParseLatestReleaseJsonSelectsMatchingMsiAndChecksums()
    {
        const string json = """
            {
              "tag_name": "v0.2.0",
              "name": "ISLA 0.2.0",
              "draft": false,
              "prerelease": false,
              "html_url": "https://github.com/Manohar-P-C/isla/releases/tag/v0.2.0",
              "assets": [
                {
                  "name": "ISLA-0.2.0.msi",
                  "browser_download_url": "https://github.com/Manohar-P-C/isla/releases/download/v0.2.0/ISLA-0.2.0.msi"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://github.com/Manohar-P-C/isla/releases/download/v0.2.0/SHA256SUMS.txt"
                }
              ]
            }
            """;

        ReleaseInfo? release = GitHubReleaseClient.ParseLatestReleaseJson(
            json,
            "https://github.com/Manohar-P-C/isla/releases");

        Assert.NotNull(release);
        Assert.Equal("0.2.0", release.Version.Normalized);
        Assert.Equal("v0.2.0", release.TagName);
        Assert.Equal("ISLA-0.2.0.msi", release.MsiAssetName);
        Assert.True(release.SupportsVerifiedMsiUpgrade);
    }

    [Fact]
    public void ParseLatestReleaseJsonRejectsDraftsPrereleasesAndUntrustedHosts()
    {
        const string draftJson = """
            {
              "tag_name": "v0.2.0",
              "draft": true,
              "prerelease": false,
              "assets": []
            }
            """;
        Assert.Null(GitHubReleaseClient.ParseLatestReleaseJson(draftJson, "https://github.com/Manohar-P-C/isla/releases"));

        const string untrustedAssetJson = """
            {
              "tag_name": "v0.2.0",
              "draft": false,
              "prerelease": false,
              "html_url": "https://evil.example/fake",
              "assets": [
                {
                  "name": "ISLA-0.2.0.msi",
                  "browser_download_url": "https://evil.example/ISLA-0.2.0.msi"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://github.com/Manohar-P-C/isla/releases/download/v0.2.0/SHA256SUMS.txt"
                }
              ]
            }
            """;

        ReleaseInfo? parsed = GitHubReleaseClient.ParseLatestReleaseJson(
            untrustedAssetJson,
            "https://github.com/Manohar-P-C/isla/releases");

        Assert.NotNull(parsed);
        Assert.False(parsed.SupportsVerifiedMsiUpgrade);
        Assert.Equal("https://github.com/Manohar-P-C/isla/releases", parsed.ReleasePageUrl);
    }

    [Fact]
    public async Task DownloadVerifiedMsiAsyncVerifiesSha256AndRejectsTamperedPayload()
    {
        byte[] msiPayload = Encoding.UTF8.GetBytes("FAKE-MSI-PAYLOAD-CONTENT");
        string expectedHash = Convert.ToHexStringLower(SHA256.HashData(msiPayload));
        string checksums = $"{expectedHash}  ISLA-0.2.0.msi\n";

        ReleaseInfo release = new(
            new SemanticVersion(0, 2, 0),
            "v0.2.0",
            "https://github.com/Manohar-P-C/isla/releases/tag/v0.2.0",
            "ISLA-0.2.0.msi",
            "https://github.com/Manohar-P-C/isla/releases/download/v0.2.0/ISLA-0.2.0.msi",
            "https://github.com/Manohar-P-C/isla/releases/download/v0.2.0/SHA256SUMS.txt",
            "ISLA 0.2.0");

        string stagingDir = Path.Combine(Path.GetTempPath(), $"isla-dl-{Guid.NewGuid():N}");
        try
        {
            using StubHandler validHandler = new(req =>
            {
                string url = req.RequestUri!.AbsoluteUri;
                if (url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(checksums, Encoding.UTF8, "text/plain"),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(msiPayload),
                };
            });

            using GitHubReleaseClient validClient = new(
                validHandler,
                new Uri("https://api.github.com/repos/Manohar-P-C/isla/releases/latest"),
                "https://github.com/Manohar-P-C/isla/releases",
                "0.1.0");

            string downloaded = await validClient.DownloadVerifiedMsiAsync(release, stagingDir);
            Assert.True(File.Exists(downloaded));
            Assert.Equal(msiPayload, await File.ReadAllBytesAsync(downloaded));

            using StubHandler tamperedHandler = new(req =>
            {
                string url = req.RequestUri!.AbsoluteUri;
                if (url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(checksums, Encoding.UTF8, "text/plain"),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("TAMPERED-PAYLOAD")),
                };
            });

            using GitHubReleaseClient tamperedClient = new(
                tamperedHandler,
                new Uri("https://api.github.com/repos/Manohar-P-C/isla/releases/latest"),
                "https://github.com/Manohar-P-C/isla/releases",
                "0.1.0");

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                tamperedClient.DownloadVerifiedMsiAsync(release, stagingDir));
            Assert.False(File.Exists(Path.Combine(stagingDir, "ISLA-0.2.0.msi.part")));
        }
        finally
        {
            if (Directory.Exists(stagingDir))
            {
                Directory.Delete(stagingDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ParseHighestReleaseFromArrayJsonRespectsBetaChannelPreReleasesAndIgnoresDrafts()
    {
        const string json = """
            [
              {
                "tag_name": "v1.1.0-draft",
                "name": "Draft",
                "draft": true,
                "prerelease": true,
                "html_url": "https://github.com/Manohar-P-C/isla/releases/tag/v1.1.0-draft",
                "assets": []
              },
              {
                "tag_name": "v1.0.0-beta.2",
                "name": "ISLA 1.0.0 Beta 2",
                "draft": false,
                "prerelease": true,
                "html_url": "https://github.com/Manohar-P-C/isla/releases/tag/v1.0.0-beta.2",
                "assets": [
                  {
                    "name": "ISLA-1.0.0-beta.2.msi",
                    "browser_download_url": "https://github.com/Manohar-P-C/isla/releases/download/v1.0.0-beta.2/ISLA-1.0.0-beta.2.msi"
                  },
                  {
                    "name": "SHA256SUMS.txt",
                    "browser_download_url": "https://github.com/Manohar-P-C/isla/releases/download/v1.0.0-beta.2/SHA256SUMS.txt"
                  }
                ]
              },
              {
                "tag_name": "v0.9.0",
                "name": "ISLA 0.9.0",
                "draft": false,
                "prerelease": false,
                "html_url": "https://github.com/Manohar-P-C/isla/releases/tag/v0.9.0",
                "assets": []
              }
            ]
            """;

        ReleaseInfo? stableOnly = GitHubReleaseClient.ParseHighestReleaseFromArrayJson(
            json,
            "https://github.com/Manohar-P-C/isla/releases",
            includePreReleases: false);
        Assert.NotNull(stableOnly);
        Assert.Equal("v0.9.0", stableOnly.TagName);
        Assert.False(stableOnly.IsPreRelease);

        ReleaseInfo? betaPicked = GitHubReleaseClient.ParseHighestReleaseFromArrayJson(
            json,
            "https://github.com/Manohar-P-C/isla/releases",
            includePreReleases: true);
        Assert.NotNull(betaPicked);
        Assert.Equal("v1.0.0-beta.2", betaPicked.TagName);
        Assert.True(betaPicked.IsPreRelease);
        Assert.True(betaPicked.SupportsVerifiedMsiUpgrade);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = responder(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}
