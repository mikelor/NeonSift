namespace NeonSift.Presentation;

/// <summary>
/// Which of the map's pictures to ask for next: those in view, a few at a time, and one that
/// did not come again after a while, longer each time. Use it from one thread, the window's.
/// </summary>
public sealed class MapTileLine(TimeProvider time)
{
    public const int AtOnce = 6;

    private static readonly TimeSpan s_remembered = TimeSpan.FromMinutes(5);

    private readonly HashSet<MapTile> _asked = [];
    private readonly Dictionary<MapTile, (int Times, DateTimeOffset Until)> _failed = [];

    /// <summary>
    /// Whether anybody sees the map. While nobody does, no picture is asked for, and none that failed is tried again:
    /// each is a request to somebody else's server.
    /// </summary>
    public bool IsWatched { get; set; } = true;

    /// <summary>The ones to ask for now. Each has to be ended with <see cref="Came"/>, <see cref="Failed"/> or <see cref="LeftOut"/>.</summary>
    /// <param name="wanted">What is in view, the most wanted first. Copies of one tile are asked for once.</param>
    /// <param name="isHere">Whether its picture is here already.</param>
    public IReadOnlyList<MapTile> Take(IEnumerable<MapTile> wanted, Func<MapTile, bool> isHere)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(isHere);
        if (!IsWatched)
        {
            return [];
        }

        var now = time.GetUtcNow();
        List<MapTile> taken = [];
        foreach (var tile in wanted.Select(tile => tile.Wrapped))
        {
            if (_asked.Count >= AtOnce)
            {
                break;
            }

            if (!isHere(tile) && (!_failed.TryGetValue(tile, out var failure) || failure.Until <= now) && _asked.Add(tile))
            {
                taken.Add(tile);
            }
        }

        return taken;
    }

    public void Came(MapTile tile)
    {
        _asked.Remove(tile);
        _failed.Remove(tile);
    }

    public void Failed(MapTile tile)
    {
        _asked.Remove(tile);
        var now = time.GetUtcNow();
        foreach (var old in _failed.Where(each => each.Value.Until + s_remembered < now).Select(each => each.Key).ToArray())
        {
            _failed.Remove(old);        // out of view since, or it would have been asked for again
        }

        var times = _failed.GetValueOrDefault(tile).Times + 1;
        _failed[tile] = (times, now + Retries.PauseAfter(times));
    }

    /// <summary>How many are remembered as not having come.</summary>
    internal int Remembered => _failed.Count;

    /// <summary>Nobody waited for it any longer. That says nothing about whether it would have come.</summary>
    public void LeftOut(MapTile tile) => _asked.Remove(tile);

    /// <summary>How long until one of these may be asked for again; null when none of them waits for that, or nobody sees the map.</summary>
    public TimeSpan? NextTry(IEnumerable<MapTile> wanted)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        if (!IsWatched)
        {
            return null;
        }

        var now = time.GetUtcNow();
        TimeSpan? soonest = null;
        foreach (var tile in wanted.Select(tile => tile.Wrapped))
        {
            if (!_asked.Contains(tile) && _failed.TryGetValue(tile, out var failure) && (soonest is null || failure.Until - now < soonest))
            {
                soonest = failure.Until > now ? failure.Until - now : TimeSpan.Zero;
            }
        }

        return soonest;
    }

    /// <summary>Lets go of what failed: the map was turned on, or its pictures come from elsewhere now.</summary>
    public void Forget() => _failed.Clear();
}
