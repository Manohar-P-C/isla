using ISLA.Core;
using ISLA.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ISLA.Updates;

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Busy,
    Failed,
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    SemanticVersion CurrentVersion,
    ReleaseInfo? AvailableRelease,
    bool CanSelfUpgrade,
    string Message);

/// <summary>
/// Coordinates single-flight update checks, verified downloads, and in-place MSI restarts.
/// </summary>
public sealed partial class UpdateCoordinator : IDisposable
{
    private readonly AppPaths _paths;
    private readonly SemanticVersion _currentVersion;
    private readonly GitHubReleaseClient _releaseClient;
    private readonly WindowsUpdateInstaller _installer;
    private readonly ILogger<UpdateCoordinator> _logger;
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    public UpdateCoordinator(
        AppInfo appInfo,
        AppPaths paths,
        GitHubReleaseClient releaseClient,
        WindowsUpdateInstaller installer,
        ILogger<UpdateCoordinator> logger)
    {
        ArgumentNullException.ThrowIfNull(appInfo);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(releaseClient);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(logger);

        _paths = paths;
        _releaseClient = releaseClient;
        _installer = installer;
        _logger = logger;
        _currentVersion = SemanticVersion.TryParse(appInfo.VersionText, out SemanticVersion? parsed) && parsed is not null
            ? parsed
            : new SemanticVersion(0, 1, 0);
    }

    public SemanticVersion CurrentVersion => _currentVersion;

    public static bool SupportsAutomaticMsiUpgrade => WindowsUpdateInstaller.SupportsAutomaticMsiUpgrade();

    public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
        CheckForUpdatesAsync(UpdateChannel.Stable, cancellationToken);

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        UpdateChannel channel,
        CancellationToken cancellationToken = default)
    {
        if (!await _operationGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Busy,
                _currentVersion,
                null,
                false,
                "An update check or download is already in progress.");
        }

        try
        {
            _installer.CleanupStaleArtifacts();
            ReleaseInfo? latest = await _releaseClient.FetchLatestReleaseAsync(channel, cancellationToken).ConfigureAwait(false);
            if (latest is null || !latest.Version.IsNewerThan(_currentVersion))
            {
                LogUpToDate(_logger, _currentVersion.Normalized);
                string channelNote = channel == UpdateChannel.Beta ? " on the Beta channel" : string.Empty;
                return new UpdateCheckResult(
                    UpdateCheckStatus.UpToDate,
                    _currentVersion,
                    null,
                    false,
                    $"You are running the latest version (v{_currentVersion.Normalized}){channelNote}.");
            }

            bool canSelfUpgrade = WindowsUpdateInstaller.SupportsAutomaticMsiUpgrade() && latest.SupportsVerifiedMsiUpgrade;
            LogUpdateAvailable(_logger, _currentVersion.Normalized, latest.TagName, canSelfUpgrade);

            string preReleaseTag = latest.IsPreRelease ? " [Pre-release]" : string.Empty;
            return new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable,
                _currentVersion,
                latest,
                canSelfUpgrade,
                $"ISLA {latest.TagName}{preReleaseTag} is available (installed: v{_currentVersion.Normalized}).");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUpdateCheckFailed(_logger, ex);
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                _currentVersion,
                null,
                false,
                ex.Message);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task InstallUpdateAsync(
        ReleaseInfo release,
        Action requestAppExit,
        IProgress<UpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(requestAppExit);

        if (!await _operationGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Another update operation is already in progress.");
        }

        try
        {
            string verifiedMsi = await _releaseClient
                .DownloadVerifiedMsiAsync(release, _paths.UpdatesDirectory, progress, cancellationToken)
                .ConfigureAwait(false);

            progress?.Report(new UpdateProgress(1, 1, "Launching Windows installer and restarting ISLA..."));
            LogLaunchingInstaller(_logger, release.TagName);
            _installer.StartUpgradeAndQuit(verifiedMsi, requestAppExit);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public void Dispose()
    {
        _operationGate.Dispose();
        _releaseClient.Dispose();
    }

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "Update check complete: ISLA v{CurrentVersion} is up to date.")]
    private static partial void LogUpToDate(ILogger logger, string currentVersion);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Information, Message = "Update available: {TagName} (current v{CurrentVersion}, selfUpgrade={CanSelfUpgrade}).")]
    private static partial void LogUpdateAvailable(ILogger logger, string currentVersion, string tagName, bool canSelfUpgrade);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Warning, Message = "Failed to check for updates.")]
    private static partial void LogUpdateCheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Information, Message = "Starting verified in-place MSI upgrade to {TagName}.")]
    private static partial void LogLaunchingInstaller(ILogger logger, string tagName);
}

public static class UpdateServiceCollectionExtensions
{
    public static IServiceCollection AddIslaUpdates(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<GitHubReleaseClient>();
        services.AddSingleton<WindowsUpdateInstaller>();
        services.AddSingleton<UpdateCoordinator>();
        return services;
    }
}
