using System.Threading.Channels;

namespace BookmarksReader.Services;

/// <summary>Event published to the job streams: either the active jobs or the history changed.</summary>
/// <param name="Kind"><c>snapshot</c> for progress, <c>history</c> when runs appear, finish or are deleted.</param>
/// <param name="Jobs">Active jobs at the moment of the event.</param>
public sealed record JobEvent(string Kind, IReadOnlyList<JobSnapshot> Jobs);

/// <summary>
/// Fan-out for job events: every subscriber gets its own bounded channel, so a slow reader cannot
/// block the job and simply misses intermediate progress frames.
/// </summary>
public sealed class JobEventBus
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, Channel<JobEvent>> _subscribers = new();

    /// <summary>Creates a subscription; dispose it to unsubscribe.</summary>
    public JobSubscription Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<JobEvent>(new BoundedChannelOptions(8)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

        lock (_sync)
        {
            _subscribers[id] = channel;
        }

        return new JobSubscription(this, id);
    }

    /// <summary>Sends the event to every active subscription.</summary>
    public void Publish(JobEvent value)
    {
        lock (_sync)
        {
            foreach (var channel in _subscribers.Values)
            {
                channel.Writer.TryWrite(value);
            }
        }
    }

    private void Unsubscribe(Guid id)
    {
        Channel<JobEvent>? channel;

        lock (_sync)
        {
            if (!_subscribers.Remove(id, out channel))
            {
                return;
            }
        }

        channel.Writer.TryComplete();
    }

    /// <summary>Lifetime of one stream subscription.</summary>
    public sealed class JobSubscription : IDisposable
    {
        private readonly JobEventBus _bus;
        private readonly Guid _id;

        internal JobSubscription(JobEventBus bus, Guid id)
        {
            _bus = bus;
            _id = id;
            Reader = bus._subscribers[id].Reader;
        }

        /// <summary>Events published after the subscription was created.</summary>
        public ChannelReader<JobEvent> Reader { get; }

        public void Dispose() => _bus.Unsubscribe(_id);
    }
}
