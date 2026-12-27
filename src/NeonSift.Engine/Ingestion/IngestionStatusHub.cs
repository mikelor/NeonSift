using System.Runtime.CompilerServices;
using System.Threading.Channels;
using NeonSift.Contracts;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// Holds the current ingestion status and fans changes out to subscribers. Each subscriber
/// keeps only the newest status, so a slow client never holds up the pipeline or piles up
/// stale updates.
/// </summary>
internal sealed class IngestionStatusHub
{
    private readonly Lock _gate = new();
    private readonly List<Channel<IngestionStatus>> _subscribers = [];
    private IngestionStatus _current = new Idle(0, 0, 0);

    public IngestionStatus Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public void Publish(IngestionStatus status)
    {
        lock (_gate)
        {
            if (_current.Equals(status))
            {
                return;
            }

            _current = status;
            foreach (var subscriber in _subscribers)
            {
                // Capacity one, drop oldest: this never blocks and never fails.
                subscriber.Writer.TryWrite(status);
            }
        }
    }

    /// <summary>The current status at once, then every change until cancelled.</summary>
    public async IAsyncEnumerable<IngestionStatus> SubscribeAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<IngestionStatus>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

        lock (_gate)
        {
            channel.Writer.TryWrite(_current);
            _subscribers.Add(channel);
        }

        try
        {
            await foreach (var status in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return status;
            }
        }
        finally
        {
            lock (_gate)
            {
                _subscribers.Remove(channel);
            }
        }
    }
}
