namespace NeonSift.Presentation;

/// <summary>
/// The map's pictures that are on their way to a page that cannot give one up by itself: the phone's web view
/// says nothing when a page stops wanting a picture, and a picture nobody waits for must not be asked of the
/// map's server. So the page numbers its requests, and says which of them it has left.
/// </summary>
public sealed class MapTileRequests
{
    // A request can be left before it got here. One left just as it ended looks the same and is never heard of
    // again, so no more than this are remembered.
    private const int MostLeftEarly = 512;

    private readonly Lock _lock = new();
    private readonly Dictionary<long, CancellationTokenSource> _running = [];
    private readonly HashSet<long> _leftEarly = [];

    /// <summary>Runs a request that <see cref="Leave"/> can end.</summary>
    /// <param name="number">The page's own number for it.</param>
    public async Task<T> RunAsync<T>(long number, Func<CancellationToken, Task<T>> fetch)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        using var leaving = new CancellationTokenSource();
        lock (_lock)
        {
            if (_leftEarly.Remove(number))
            {
                throw new OperationCanceledException();
            }

            _running[number] = leaving;
        }

        try
        {
            return await fetch(leaving.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                if (_running.TryGetValue(number, out var current) && ReferenceEquals(current, leaving))
                {
                    _running.Remove(number);
                }
            }
        }
    }

    /// <summary>The page no longer wants these.</summary>
    public void Leave(IEnumerable<long> numbers)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        List<CancellationTokenSource> left = [];
        lock (_lock)
        {
            foreach (var number in numbers)
            {
                if (_running.Remove(number, out var running))
                {
                    left.Add(running);
                }
                else
                {
                    if (_leftEarly.Count >= MostLeftEarly)
                    {
                        _leftEarly.Clear();
                    }

                    _leftEarly.Add(number);
                }
            }
        }

        Cancel(left);
    }

    /// <summary>The map is gone, and with it whoever wanted any of them.</summary>
    public void LeaveAll()
    {
        List<CancellationTokenSource> left;
        lock (_lock)
        {
            left = [.. _running.Values];
            _running.Clear();
            _leftEarly.Clear();
        }

        Cancel(left);
    }

    // Outside the lock: what waits for a token goes on at once, on this thread.
    private static void Cancel(List<CancellationTokenSource> left)
    {
        foreach (var one in left)
        {
            try
            {
                one.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // It ended by itself just now.
            }
        }
    }
}
