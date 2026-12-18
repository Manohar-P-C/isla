using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace ISLA.Core.Modules;

public sealed record ModuleRegisteredEvent(ModuleDescriptor Descriptor);
public sealed record ModuleActivatedEvent(string ModuleId);
public sealed record ModuleDeactivatedEvent(string ModuleId);
public sealed record ModuleFaultedEvent(string ModuleId, string Stage, string ErrorMessage);
public sealed record ModuleStateChangedEvent(ModulePresentationSnapshot Snapshot);
public sealed record ActiveModuleChangedEvent(string? ModuleId, ModulePresentationSnapshot? Snapshot);

/// <summary>
/// Strongly typed asynchronous publish/subscribe event bus decoupling ISLA modules and the island shell.
/// </summary>
public interface IIslaEventBus
{
    IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler) where TEvent : class;

    Task PublishAsync<TEvent>(TEvent evt, CancellationToken cancellationToken = default) where TEvent : class;
}

/// <summary>
/// Thread-safe in-process event bus with per-subscriber exception containment.
/// </summary>
public sealed partial class InMemoryIslaEventBus : IIslaEventBus
{
    private readonly ConcurrentDictionary<Type, SubscriptionCollection> _channels = new();
    private readonly ILogger<InMemoryIslaEventBus> _logger;

    public InMemoryIslaEventBus(ILogger<InMemoryIslaEventBus> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler) where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(handler);

        SubscriptionCollection collection = _channels.GetOrAdd(typeof(TEvent), static _ => new SubscriptionCollection());
        SubscriptionToken token = collection.Add(async (evt, ct) =>
        {
            if (evt is TEvent typed)
            {
                await handler(typed, ct).ConfigureAwait(false);
            }
        });

        return token;
    }

    public async Task PublishAsync<TEvent>(TEvent evt, CancellationToken cancellationToken = default) where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(evt);

        if (!_channels.TryGetValue(typeof(TEvent), out SubscriptionCollection? collection))
        {
            return;
        }

        Func<object, CancellationToken, Task>[] handlers = collection.GetSnapshot();
        foreach (Func<object, CancellationToken, Task> handler in handlers)
        {
            try
            {
                await handler(evt, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogSubscriberFailed(_logger, typeof(TEvent).Name, ex);
            }
        }
    }

    [LoggerMessage(EventId = 5001, Level = LogLevel.Error, Message = "Isolated event bus subscriber failure for {EventType}.")]
    private static partial void LogSubscriberFailed(ILogger logger, string eventType, Exception exception);

    private sealed class SubscriptionCollection
    {
        private readonly object _sync = new();
        private readonly List<SubscriptionToken> _entries = [];

        public SubscriptionToken Add(Func<object, CancellationToken, Task> callback)
        {
            SubscriptionToken token = new(this, callback);
            lock (_sync)
            {
                _entries.Add(token);
            }

            return token;
        }

        public void Remove(SubscriptionToken token)
        {
            lock (_sync)
            {
                _entries.Remove(token);
            }
        }

        public Func<object, CancellationToken, Task>[] GetSnapshot()
        {
            lock (_sync)
            {
                Func<object, CancellationToken, Task>[] copy = new Func<object, CancellationToken, Task>[_entries.Count];
                for (int i = 0; i < _entries.Count; i++)
                {
                    copy[i] = _entries[i].Callback;
                }

                return copy;
            }
        }
    }

    private sealed class SubscriptionToken(
        SubscriptionCollection owner,
        Func<object, CancellationToken, Task> callback) : IDisposable
    {
        private int _disposed;

        public Func<object, CancellationToken, Task> Callback { get; } = callback;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Remove(this);
            }
        }
    }
}
