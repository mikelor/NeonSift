namespace NeonSift.Engine.Ingestion;

/// <summary>
/// When to act on a run of changes: once they have been quiet for a while, so a copy of a
/// thousand photos is one scan and not a thousand, but not later than a limit after the first,
/// so a copy that takes an hour shows what has arrived so far. Safe from any thread.
/// </summary>
internal sealed class Settling(TimeSpan quiet, TimeSpan longest)
{
    private readonly Lock _gate = new();
    private long? _first;
    private long _last;

    /// <summary>A change was reported at <paramref name="now"/>, a <see cref="TimeProvider"/> timestamp.</summary>
    public void Changed(long now)
    {
        lock (_gate)
        {
            _first ??= now;
            _last = now;
        }
    }

    /// <summary>True once for each run of changes, when it is time to act on it.</summary>
    public bool Due(long now, TimeProvider time)
    {
        lock (_gate)
        {
            if (_first is not { } first || (time.GetElapsedTime(_last, now) < quiet && time.GetElapsedTime(first, now) < longest))
            {
                return false;
            }

            _first = null;
            return true;
        }
    }
}
