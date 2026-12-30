namespace NeonSift.Presentation;

/// <summary>
/// One engine, and more than one thing that wants it started again: the search model that
/// has arrived, the NPU's software that is ready. Starting it again ends whatever the engine
/// is still doing, so the start waits until nothing that was registered here is at work, and
/// then happens once for all who asked.
/// </summary>
public sealed class SharedRestart
{
    private readonly Func<string?> _restart;
    private readonly TimeProvider _time;
    private readonly TimeSpan _every;
    private readonly List<Func<bool>> _working = [];
    private readonly Lock _gate = new();
    private volatile bool _asked;
    private string? _said;

    /// <param name="restart">Starts the engine again and says why not when it could not.</param>
    /// <param name="every">How long between two looks at whether the engine is still at work.</param>
    public SharedRestart(Func<string?> restart, TimeProvider time, TimeSpan every)
    {
        ArgumentNullException.ThrowIfNull(restart);
        ArgumentNullException.ThrowIfNull(time);
        (_restart, _time, _every) = (restart, time, every);
    }

    /// <summary>Whether someone has asked and the start is being held back for work in progress.</summary>
    public bool IsWaiting { get; private set; }

    /// <summary>Names something a restart must not interrupt.</summary>
    /// <param name="isWorking">Whether the engine is at it right now.</param>
    public void Protect(Func<bool> isWorking)
    {
        ArgumentNullException.ThrowIfNull(isWorking);
        _working.Add(isWorking);
    }

    /// <summary>
    /// Starts the engine again once nothing protected is at work. Whoever asks while another
    /// is already waiting waits with it, and gets the answer of the one start there was.
    /// </summary>
    /// <returns>Why the engine could not be started again; null when it was.</returns>
    public async Task<string?> WhenFreeAsync(CancellationToken cancellationToken)
    {
        while (!_asked && _working.Exists(isWorking => isWorking()))
        {
            IsWaiting = true;
            try
            {
                await Task.Delay(_every, _time, cancellationToken).ConfigureAwait(true);
            }
            finally
            {
                IsWaiting = false;
            }
        }

        // The screen may have been left, or the window closed, between the last look and now:
        // nobody is there to want the engine started again.
        cancellationToken.ThrowIfCancellationRequested();

        // Two that waited may wake together where waits do not come back to one thread.
        lock (_gate)
        {
            if (!_asked)
            {
                _said = _restart();

                // One that could not be done may be asked for again; one that was done was done for everyone.
                _asked = _said is null;
            }

            return _said;
        }
    }
}
