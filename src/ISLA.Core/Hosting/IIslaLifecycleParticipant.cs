namespace ISLA.Core.Hosting;

/// <summary>
/// Represents an isolated subsystem or module participating in ISLA startup and shutdown.
/// </summary>
public interface IIslaLifecycleParticipant
{
    string Name { get; }

    Task InitializeAsync(CancellationToken cancellationToken);

    Task ShutdownAsync(CancellationToken cancellationToken);
}
