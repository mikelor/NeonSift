namespace NeonSift.Presentation;

/// <summary>
/// A late answer never replaces a newer one. A screen that asks again before the last answer
/// is in (another folder chosen, the next photo opened) begins a new turn here: the turn
/// before is canceled, and should its answer arrive all the same, it is no longer the latest
/// and is dropped.
/// </summary>
public sealed class Latest : IDisposable
{
    private readonly Lock _gate = new();
    private CancellationTokenSource? _current;
    private long _number;

    /// <summary>Begins a turn and ends the one before.</summary>
    /// <param name="alsoEndedBy">Ends the turn too, for example the window closing.</param>
    public Turn Begin(CancellationToken alsoEndedBy = default)
    {
        var mine = CancellationTokenSource.CreateLinkedTokenSource(alsoEndedBy);
        CancellationTokenSource? before;
        long number;
        lock (_gate)
        {
            before = _current;
            _current = mine;
            number = ++_number;
        }

        End(before);
        return new Turn(this, number, mine.Token);
    }

    /// <summary>Ends the turn there is, without a new one: the screen went away.</summary>
    public void End()
    {
        CancellationTokenSource? before;
        lock (_gate)
        {
            before = _current;
            _current = null;
            _number++;
        }

        End(before);
    }

    public void Dispose() => End();

    private static void End(CancellationTokenSource? turn)
    {
        if (turn is not null)
        {
            turn.Cancel();
            turn.Dispose();
        }
    }

    private bool IsLatest(long number)
    {
        lock (_gate)
        {
            return number == _number;
        }
    }

    /// <summary>One asking.</summary>
    public readonly struct Turn : IEquatable<Turn>
    {
        private readonly Latest? _of;
        private readonly long _number;

        internal Turn(Latest of, long number, CancellationToken token) => (_of, _number, Token) = (of, number, token);

        /// <summary>For the request: canceled when a newer turn begins.</summary>
        public CancellationToken Token { get; }

        /// <summary>Whether the answer may still be shown. Ask after every wait.</summary>
        public bool IsLatest => _of is not null && _of.IsLatest(_number);

        public bool Equals(Turn other) => ReferenceEquals(_of, other._of) && _number == other._number;

        public override bool Equals(object? obj) => obj is Turn other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_of, _number);

        public static bool operator ==(Turn left, Turn right) => left.Equals(right);

        public static bool operator !=(Turn left, Turn right) => !left.Equals(right);
    }
}
