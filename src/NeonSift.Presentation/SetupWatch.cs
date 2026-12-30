namespace NeonSift.Presentation;

/// <summary>
/// Follows something the engine sets up over time: the search model being downloaded, the
/// NPU's software being installed. It asks where the setup stands, asks again while the
/// engine works, and has the engine started again when what it watched arriving is ready.
/// A screen shows <see cref="Setup"/> and <see cref="Error"/> whenever <see cref="Changed"/>
/// says so. Used from one thread, the screen's: every wait comes back to it.
/// </summary>
/// <typeparam name="T">What the engine answers with.</typeparam>
public sealed class SetupWatch<T> : IDisposable
    where T : class
{
    private readonly Func<CancellationToken, Task<T>> _look;
    private readonly Func<T, bool> _isWorking;
    private readonly Func<T, bool> _needsRestart;
    private readonly Func<CancellationToken, Task<string?>>? _restart;
    private readonly Func<Exception, string> _explain;
    private readonly TimeProvider _time;
    private readonly TimeSpan _every;
    private readonly CancellationTokenSource _gone = new();

    // Counts what has been followed, so that each loop knows whether it is still the one.
    private int _following;
    private bool _disposed;

    /// <param name="look">Asks the engine where the setup stands.</param>
    /// <param name="isWorking">Whether the engine is still at it, so that it is worth asking again.</param>
    /// <param name="needsRestart">Whether what was asked for has arrived and waits for the engine's next start.</param>
    /// <param name="restart">Starts the engine again and says why not when it could not; null where this app did not start the engine.</param>
    /// <param name="explain">Puts what went wrong in words for the person, and in the log where it belongs there.</param>
    /// <param name="every">How long between two looks while the engine works.</param>
    public SetupWatch(
        Func<CancellationToken, Task<T>> look,
        Func<T, bool> isWorking,
        Func<T, bool> needsRestart,
        Func<CancellationToken, Task<string?>>? restart,
        Func<Exception, string> explain,
        TimeProvider time,
        TimeSpan every)
    {
        ArgumentNullException.ThrowIfNull(look);
        ArgumentNullException.ThrowIfNull(isWorking);
        ArgumentNullException.ThrowIfNull(needsRestart);
        ArgumentNullException.ThrowIfNull(explain);
        ArgumentNullException.ThrowIfNull(time);
        (_look, _isWorking, _needsRestart, _restart, _explain, _time, _every) = (look, isWorking, needsRestart, restart, explain, time, every);
    }

    /// <summary>What the engine last said; null before it has, and when it stopped answering mid-way.</summary>
    public T? Setup { get; private set; }

    /// <summary>Why the last asking did not work; null when it did.</summary>
    public string? Error { get; private set; }

    /// <summary>A change was asked for and its answer is not in: nothing else is taken meanwhile.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>The engine is being started again from here.</summary>
    public bool IsRestarting { get; private set; }

    /// <summary>Whether the engine is at it right now, as last heard: a restart would end that.</summary>
    public bool IsWorking => Setup is { } now && _isWorking(now);

    /// <summary>Whether this app can start the engine again.</summary>
    public bool CanRestart => _restart is not null;

    /// <summary>Something a screen shows is different now.</summary>
    public event Action? Changed;

    /// <summary>Asks where the setup stands, and goes on asking while the engine works. For when the screen opens, and for "Ask again".</summary>
    public async Task LookAsync()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        IsBusy = true;
        Raise();
        _following++;
        await DoAsync(async () => Setup = await _look(_gone.Token).ConfigureAwait(true)).ConfigureAwait(true);
        IsBusy = false;
        Raise();
        await FollowAsync().ConfigureAwait(true);
    }

    /// <summary>Asks the engine for a change (download, stop, accept, withdraw) and follows what it started.</summary>
    /// <param name="alsoRestartsAfter">An answer, other than "ready", after which the engine has to start again as well.</param>
    public async Task ChangeAsync(Func<CancellationToken, Task<T>> change, Func<T, bool>? alsoRestartsAfter = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (IsBusy || _disposed)
        {
            return;
        }

        IsBusy = true;
        Raise();

        // Whatever was being followed is over: an answer still on its way to the loop that
        // followed it is about the time before this click, and must not be taken for news.
        _following++;
        var changed = await DoAsync(async () => Setup = await change(_gone.Token).ConfigureAwait(true)).ConfigureAwait(true);

        // Asked for with everything already here: it was ready before the answer came back.
        if (changed && Setup is { } now && (_needsRestart(now) || alsoRestartsAfter?.Invoke(now) == true))
        {
            await StartAgainAsync().ConfigureAwait(true);
        }

        IsBusy = false;
        Raise();
        await FollowAsync().ConfigureAwait(true);
    }

    /// <summary>Starts the engine again, for the button that offers it.</summary>
    public async Task RestartAsync()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        IsBusy = true;
        await StartAgainAsync().ConfigureAwait(true);
        IsBusy = false;
        Raise();
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _gone.Cancel();
            _gone.Dispose();
        }
    }

    // The engine reads what it has when it starts. Where this app started the engine it starts
    // it again itself; elsewhere the card says what to do.
    private async Task StartAgainAsync()
    {
        if (_restart is null || _disposed)
        {
            return;
        }

        IsRestarting = true;
        Raise();
        try
        {
            string? why = null;
            var asked = await DoAsync(async () => why = await _restart(_gone.Token).ConfigureAwait(true)).ConfigureAwait(true);
            if (why is not null)
            {
                Error = why;
            }
            else if (asked)
            {
                // Waits for the engine that is starting. An app that shows its screens anew
                // for each engine has let go of this watch before the answer is used.
                await DoAsync(async () => Setup = await _look(_gone.Token).ConfigureAwait(true)).ConfigureAwait(true);
            }
        }
        finally
        {
            IsRestarting = false;
            Raise();
        }
    }

    // The engine keeps count of what has arrived and this asks for it.
    private async Task FollowAsync()
    {
        var mine = ++_following;
        var watched = Setup is { } first && _isWorking(first);
        while (mine == _following && !_disposed && Setup is { } now && _isWorking(now))
        {
            try
            {
                await Task.Delay(_every, _time, _gone.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (mine != _following || _disposed)
            {
                return;
            }

            // Stopped, or stopped and started again, from the screen meanwhile: the answer to
            // that click is the news, and another loop follows what it started.
            await DoAsync(
                async () =>
                {
                    var answer = await _look(_gone.Token).ConfigureAwait(true);
                    if (mine == _following)
                    {
                        Setup = answer;
                    }
                },
                mine).ConfigureAwait(true);
            if (mine != _following)
            {
                return;
            }

            Raise();
        }

        // Only what this watch saw arriving: one that finds it already here (the screen was
        // opened later) leaves the engine alone, and the screen asks first.
        if (mine == _following && watched && Setup is { } ready && _needsRestart(ready))
        {
            await StartAgainAsync().ConfigureAwait(true);
        }
    }

    /// <param name="loop">Given by a loop that follows: what it learns counts only while it is still the one following.</param>
    /// <returns>True when the engine answered.</returns>
    private async Task<bool> DoAsync(Func<Task> work, int? loop = null)
    {
        try
        {
            await work().ConfigureAwait(true);
            if (loop is null || loop == _following)
            {
                Error = null;
            }

            return true;
        }
        catch (Exception) when (_disposed)
        {
            return false;       // the screen was left
        }
#pragma warning disable CA1031 // Whatever it was, the screen says so in words; explain puts it in the log.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (loop is { } following && following != _following)
            {
                return false;       // an answer that failed, to a question nobody is asking any more
            }

            Error = _explain(ex);
            if (Setup is { } now && _isWorking(now))
            {
                Setup = null;       // not known any more; do not go on asking an engine that is not answering
            }

            return false;
        }
    }

    private void Raise()
    {
        if (!_disposed)
        {
            Changed?.Invoke();
        }
    }
}
