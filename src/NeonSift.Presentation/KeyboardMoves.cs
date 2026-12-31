namespace NeonSift.Presentation;

/// <summary>
/// Which arrivals of the keyboard at a photo are moves made with an arrow key, and what was
/// held when the key was pressed. A grid moves the keyboard some time after the key: on a busy
/// machine after the keys were let go, so asking what is held when the keyboard arrives is
/// too late, and so is forgetting the move when the key comes up. A press is remembered here
/// with what was held, and the arrival it leads to takes it.
/// <para>
/// A press may lead nowhere: an arrow at the edge of the grid. It is forgotten when anything
/// else is done (<see cref="Forget"/>) and by its age, so that an arrival by a click is not
/// taken for it.
/// </para>
/// </summary>
public sealed class KeyboardMoves
{
    /// <summary>How long after a press an arrival is still that press's, in milliseconds.</summary>
    public const long Longest = 2000;

    private readonly Queue<(bool Ctrl, bool Shift, long At)> _pressed = new();

    /// <summary>An arrow key (or Home, End, Page Up, Page Down) was pressed on the grid.</summary>
    /// <param name="ctrl">Whether Ctrl was held then.</param>
    /// <param name="shift">Whether Shift was held then.</param>
    /// <param name="now">The time, in milliseconds on any steady clock.</param>
    public void Pressed(bool ctrl, bool shift, long now)
    {
        Drop(now);
        _pressed.Enqueue((ctrl, shift, now));
    }

    /// <summary>
    /// Something else was done: a pointer was pressed on the grid, or another key. No arrival
    /// from here on is a move by the keys pressed before.
    /// </summary>
    public void Forget() => _pressed.Clear();

    /// <summary>
    /// The keyboard arrived at a photo. What was held when the key that moved it was pressed,
    /// or null when no key moved it: a click, or the keyboard coming in from elsewhere. Each
    /// press answers for one arrival, the oldest first, so two presses before the first
    /// arrival are two moves.
    /// </summary>
    public (bool Ctrl, bool Shift)? Arrived(long now)
    {
        Drop(now);
        return _pressed.TryDequeue(out var press) ? (press.Ctrl, press.Shift) : null;
    }

    private void Drop(long now)
    {
        while (_pressed.TryPeek(out var oldest) && now - oldest.At >= Longest)
        {
            _pressed.Dequeue();
        }
    }
}
