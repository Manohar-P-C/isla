using ISLA.Core.Modules;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class EventBusTests
{
    private sealed record TestPingEvent(string Message);

    [Fact]
    public async Task PublishDeliversTypedEventsAndRespectsUnsubscribe()
    {
        InMemoryIslaEventBus bus = new(NullLogger<InMemoryIslaEventBus>.Instance);
        List<string> received = [];

        IDisposable sub = bus.Subscribe<TestPingEvent>((evt, _) =>
        {
            received.Add(evt.Message);
            return Task.CompletedTask;
        });

        await bus.PublishAsync(new TestPingEvent("first"));
        sub.Dispose();
        sub.Dispose(); // idempotent dispose
        await bus.PublishAsync(new TestPingEvent("second"));

        Assert.Equal(["first"], received);
    }

    [Fact]
    public async Task FailingSubscriberDoesNotPreventDeliveryToHealthySubscribers()
    {
        InMemoryIslaEventBus bus = new(NullLogger<InMemoryIslaEventBus>.Instance);
        List<string> delivered = [];

        using IDisposable failingSub = bus.Subscribe<TestPingEvent>((_, _) =>
            throw new InvalidOperationException("Subscriber crash"));
        using IDisposable healthySub = bus.Subscribe<TestPingEvent>((evt, _) =>
        {
            delivered.Add(evt.Message);
            return Task.CompletedTask;
        });

        await bus.PublishAsync(new TestPingEvent("resilient"));

        Assert.Equal(["resilient"], delivered);
    }
}
