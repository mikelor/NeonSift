namespace NeonSift.Presentation;

/// <summary>
/// Which photos of a list are selected, by position. Kept as stretches, so that all of
/// 100,000 photos are selected, counted and asked about at once, and nothing here grows with
/// how many are selected, only with how many stretches they are in.
/// <para>
/// A click or Space on one photo while Ctrl is held is <see cref="Toggle"/>; with Shift it is
/// <see cref="ExtendTo"/>, from the photo last toggled.
/// </para>
/// </summary>
public sealed class PhotoSelection
{
    // In order, apart, and never touching: (2,4) and (5,9) are kept as (2,9).
    private readonly List<(int From, int To)> _stretches = [];

    /// <summary>How many photos are selected.</summary>
    public int Count { get; private set; }

    /// <summary>Where a stretch made with Shift begins: the photo last selected or unselected by itself.</summary>
    public int? Anchor { get; private set; }

    /// <summary>The first selected photo.</summary>
    public int? First => _stretches.Count == 0 ? null : _stretches[0].From;

    /// <summary>The selected photos as stretches, each from its first to its last, in order.</summary>
    public IReadOnlyList<(int From, int To)> Stretches => _stretches;

    /// <summary>The selection is another one now.</summary>
    public event Action? Changed;

    public bool IsSelected(int index) => Find(index) >= 0;

    /// <summary>
    /// What a click on a photo does, or Enter on it: it opens the photo; with Ctrl it selects
    /// or unselects it; with Shift it selects from the photo last ticked to it, and with both,
    /// keeps what was selected before.
    /// </summary>
    public static PhotoClick Click(bool ctrl, bool shift) =>
        shift ? ctrl ? PhotoClick.ExtendKeeping : PhotoClick.Extend : ctrl ? PhotoClick.Toggle : PhotoClick.Open;

    /// <summary>
    /// The photos a command is for: the one it was asked on when that one is not selected
    /// (a right-click beside the selection means that photo), and otherwise the selection, the
    /// first <paramref name="most"/> of it.
    /// </summary>
    /// <param name="at">The photo the command was asked on, or null when it was asked for the selection.</param>
    public IReadOnlyList<int> Targets(int? at, int most)
    {
        if (at is { } index && !IsSelected(index))
        {
            return [index];
        }

        return Indexes().Take(most).ToArray();
    }

    /// <summary>The selected photos in order. Take only as many as are needed: there may be very many.</summary>
    public IEnumerable<int> Indexes()
    {
        foreach (var (from, to) in _stretches.ToArray())
        {
            for (var index = from; index <= to; index++)
            {
                yield return index;
            }
        }
    }

    /// <summary>Selects a photo that is not selected and unselects one that is.</summary>
    public void Toggle(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        Anchor = index;
        if (Find(index) is >= 0 and var at)
        {
            var (from, to) = _stretches[at];
            _stretches.RemoveAt(at);
            if (index < to)
            {
                _stretches.Insert(at, (index + 1, to));
            }

            if (index > from)
            {
                _stretches.Insert(at, (from, index - 1));
            }

            Count--;
        }
        else
        {
            Add(index, index);
        }

        Changed?.Invoke();
    }

    /// <summary>Selects everything from the anchor to a photo, both included.</summary>
    /// <param name="from">Where the stretch begins when nothing was selected by itself yet.</param>
    /// <param name="keep">Whether what is selected elsewhere stays so (Ctrl held with Shift).</param>
    public void ExtendTo(int index, int from, bool keep = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        var anchor = Anchor ??= from;
        if (!keep)
        {
            _stretches.Clear();
            Count = 0;
        }

        Add(Math.Min(anchor, index), Math.Max(anchor, index));
        Changed?.Invoke();
    }

    /// <summary>Selects every photo of a list of <paramref name="total"/>.</summary>
    public void All(int total)
    {
        _stretches.Clear();
        Count = 0;
        if (total > 0)
        {
            _stretches.Add((0, total - 1));
            Count = total;
        }

        Changed?.Invoke();
    }

    public void Clear()
    {
        Anchor = null;
        if (Count > 0)
        {
            _stretches.Clear();
            Count = 0;
            Changed?.Invoke();
        }
    }

    /// <summary>The stretch a photo is in, or a negative number.</summary>
    private int Find(int index)
    {
        var (low, high) = (0, _stretches.Count - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var (from, to) = _stretches[middle];
            if (index < from)
            {
                high = middle - 1;
            }
            else if (index > to)
            {
                low = middle + 1;
            }
            else
            {
                return middle;
            }
        }

        return -1;
    }

    private void Add(int from, int to)
    {
        // Everything it overlaps or touches becomes part of it.
        var at = 0;
        while (at < _stretches.Count && _stretches[at].To < from - 1)
        {
            at++;
        }

        while (at < _stretches.Count && _stretches[at].From <= to + 1)
        {
            var (otherFrom, otherTo) = _stretches[at];
            (from, to) = (Math.Min(from, otherFrom), Math.Max(to, otherTo));
            Count -= otherTo - otherFrom + 1;
            _stretches.RemoveAt(at);
        }

        _stretches.Insert(at, (from, to));
        Count += to - from + 1;
    }
}

/// <summary>What a click on a photo does (<see cref="PhotoSelection.Click"/>).</summary>
public enum PhotoClick
{
    /// <summary>Opens the photo large.</summary>
    Open,

    /// <summary>Selects it, or unselects it.</summary>
    Toggle,

    /// <summary>Selects from the photo last ticked to this one, in place of what was selected.</summary>
    Extend,

    /// <summary>The same, keeping what was selected.</summary>
    ExtendKeeping,
}
