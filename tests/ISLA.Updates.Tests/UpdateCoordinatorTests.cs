using System.Net;
using System.Text;
using ISLA.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Updates.Tests;

public sealed class UpdateCoordinatorTests
{
    [Fact]
    public async Task CheckForUpdatesAsyncDetectsNewerReleaseAndUpToDateStates()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"isla-coord-{Guid.NewGuid():N}");
        try
        {
            AppPaths paths = new(tempRoot);
            paths.EnsureDirectoriesExist();

            const string releaseJson = """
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

            using StubHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(releaseJson, Encoding.UTF8, "application/json"),
            });

            using GitHubReleaseClient clientOld = new(
                handler,
                new Uri("https://api.github.com/repos/Manohar-P-C/isla/releases/latest"),
                "https://github.com/Manohar-P-C/isla/releases",
                "0.1.0");
            using UpdateCoordinator coordinatorOld = new(
                new AppInfo("ISLA", "0.1.0", AppInfo.DefaultRepositorySlug, AppInfo.DefaultUpgradeCode),
                paths,
                clientOld,
                new WindowsUpdateInstaller(paths),
                NullLogger<UpdateCoordinator>.Instance);

            UpdateCheckResult updateAvailable = await coordinatorOld.CheckForUpdatesAsync();
            Assert.Equal(UpdateCheckStatus.UpdateAvailable, updateAvailable.Status);
            Assert.NotNull(updateAvailable.AvailableRelease);
            Assert.Equal("v0.2.0", updateAvailable.AvailableRelease.TagName);

            using GitHubReleaseClient clientCurrent = new(
                handler,
                new Uri("https://api.github.com/repos/Manohar-P-C/isla/releases/latest"),
                "https://github.com/Manohar-P-C/isla/releases",
                "0.2.0");
            using UpdateCoordinator coordinatorCurrent = new(
                new AppInfo("ISLA", "0.2.0", AppInfo.DefaultRepositorySlug, AppInfo.DefaultUpgradeCode),
                paths,
                clientCurrent,
                new WindowsUpdateInstaller(paths),
                NullLogger<UpdateCoordinator>.Instance);

            UpdateCheckResult upToDate = await coordinatorCurrent.CheckForUpdatesAsync();
            Assert.Equal(UpdateCheckStatus.UpToDate, upToDate.Status);
            Assert.Null(upToDate.AvailableRelease);

            const string betaReleasesJson = """
                [
                  {
                    "tag_name": "v1.0.0-beta.1",
                    "name": "ISLA 1.0.0 Beta 1",
                    "draft": false,
                    "prerelease": true,
                    "html_url": "https://github.com/Manohar-P-C/isla/releases/tag/v1.0.0-beta.1",
                    "assets": []
                  }
                ]
                """;
            using StubHandler betaHandler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(betaReleasesJson, Encoding.UTF8, "application/json"),
            });
            using GitHubReleaseClient betaClient = new(
                betaHandler,
                new Uri("https://api.github.com/repos/Manohar-P-C/isla/releases/latest"),
                "https://github.com/Manohar-P-C/isla/releases",
                "0.9.0",
                allReleasesUri: new Uri("https://api.github.com/repos/Manohar-P-C/isla/releases?per_page=15"));
            using UpdateCoordinator coordinatorBeta = new(
                new AppInfo("ISLA", "0.9.0", AppInfo.DefaultRepositorySlug, AppInfo.DefaultUpgradeCode),
                paths,
                betaClient,
                new WindowsUpdateInstaller(paths),
                NullLogger<UpdateCoordinator>.Instance);

            UpdateCheckResult betaResult = await coordinatorBeta.CheckForUpdatesAsync(ISLA.Core.Settings.UpdateChannel.Beta);
            Assert.Equal(UpdateCheckStatus.UpdateAvailable, betaResult.Status);
            Assert.Equal("v1.0.0-beta.1", betaResult.AvailableRelease!.TagName);
            Assert.Contains("[Pre-release]", betaResult.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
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
