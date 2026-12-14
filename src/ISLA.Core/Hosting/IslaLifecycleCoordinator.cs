using Microsoft.Extensions.Logging;

namespace ISLA.Core.Hosting;

public sealed record LifecycleFailure(string ParticipantName, string ErrorMessage);

public sealed record LifecycleSummary(
    IReadOnlyList<string> Succeeded,
    IReadOnlyList<LifecycleFailure> Failed)
{
    public bool HasFailures => Failed.Count > 0;
}

/// <summary>
/// Coordinates startup and shutdown across participants while isolating individual failures (NFR-003).
/// </summary>
public sealed partial class IslaLifecycleCoordinator
{
    private readonly IReadOnlyList<IIslaLifecycleParticipant> _participants;
    private readonly ILogger<IslaLifecycleCoordinator> _logger;

    public IslaLifecycleCoordinator(
        IEnumerable<IIslaLifecycleParticipant> participants,
        ILogger<IslaLifecycleCoordinator> logger)
    {
        ArgumentNullException.ThrowIfNull(participants);
        ArgumentNullException.ThrowIfNull(logger);

        _participants = [.. participants];
        _logger = logger;
    }

    public async Task<LifecycleSummary> InitializeAllAsync(CancellationToken cancellationToken = default)
    {
        List<string> succeeded = [];
        List<LifecycleFailure> failed = [];

        foreach (IIslaLifecycleParticipant participant in _participants)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await participant.InitializeAsync(cancellationToken).ConfigureAwait(false);
                succeeded.Add(participant.Name);
                LogParticipantInitialized(_logger, participant.Name);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogParticipantFailed(_logger, ex, participant.Name, "initialize");
                failed.Add(new LifecycleFailure(participant.Name, ex.Message));
            }
        }

        return new LifecycleSummary(succeeded, failed);
    }

    public async Task<LifecycleSummary> ShutdownAllAsync(CancellationToken cancellationToken = default)
    {
        List<string> succeeded = [];
        List<LifecycleFailure> failed = [];

        for (int i = _participants.Count - 1; i >= 0; i--)
        {
            IIslaLifecycleParticipant participant = _participants[i];
            try
            {
                await participant.ShutdownAsync(cancellationToken).ConfigureAwait(false);
                succeeded.Add(participant.Name);
                LogParticipantShutdown(_logger, participant.Name);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogParticipantFailed(_logger, ex, participant.Name, "shut down");
                failed.Add(new LifecycleFailure(participant.Name, ex.Message));
            }
        }

        return new LifecycleSummary(succeeded, failed);
    }

    [LoggerMessage(EventId = 1001, Level = LogLevel.Information, Message = "Initialized lifecycle participant {ParticipantName}.")]
    private static partial void LogParticipantInitialized(ILogger logger, string participantName);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Information, Message = "Shut down lifecycle participant {ParticipantName}.")]
    private static partial void LogParticipantShutdown(ILogger logger, string participantName);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Error, Message = "Lifecycle participant {ParticipantName} failed to {Phase}.")]
    private static partial void LogParticipantFailed(ILogger logger, Exception exception, string participantName, string phase);
}
