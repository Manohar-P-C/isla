using ISLA.Core.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class IslaLifecycleCoordinatorTests
{
    [Fact]
    public async Task InitializeAndShutdownIsolateParticipantFailures()
    {
        StubParticipant first = new("First", throwOnInit: false, throwOnShutdown: false);
        StubParticipant broken = new("Broken", throwOnInit: true, throwOnShutdown: true);
        StubParticipant third = new("Third", throwOnInit: false, throwOnShutdown: false);

        IslaLifecycleCoordinator coordinator = new(
            [first, broken, third],
            NullLogger<IslaLifecycleCoordinator>.Instance);

        LifecycleSummary initSummary = await coordinator.InitializeAllAsync();
        Assert.True(initSummary.HasFailures);
        Assert.Equal(["First", "Third"], initSummary.Succeeded);
        Assert.Single(initSummary.Failed);
        Assert.Equal("Broken", initSummary.Failed[0].ParticipantName);
        Assert.True(first.Initialized);
        Assert.True(third.Initialized);

        LifecycleSummary shutdownSummary = await coordinator.ShutdownAllAsync();
        Assert.True(shutdownSummary.HasFailures);
        Assert.Equal(["Third", "First"], shutdownSummary.Succeeded);
        Assert.True(first.ShutDown);
        Assert.True(third.ShutDown);
    }

    private sealed class StubParticipant(string name, bool throwOnInit, bool throwOnShutdown) : IIslaLifecycleParticipant
    {
        public string Name => name;
        public bool Initialized { get; private set; }
        public bool ShutDown { get; private set; }

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            if (throwOnInit)
            {
                throw new InvalidOperationException("Simulated init failure.");
            }

            Initialized = true;
            return Task.CompletedTask;
        }

        public Task ShutdownAsync(CancellationToken cancellationToken)
        {
            if (throwOnShutdown)
            {
                throw new InvalidOperationException("Simulated shutdown failure.");
            }

            ShutDown = true;
            return Task.CompletedTask;
        }
    }
}
