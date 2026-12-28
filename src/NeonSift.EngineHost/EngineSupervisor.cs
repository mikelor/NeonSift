using System.Diagnostics;
using Microsoft.Extensions.Logging;
using NeonSift.Contracts;

namespace NeonSift.EngineHost;

/// <summary>How patient the supervisor is. The defaults are what the app uses; tests shorten them.</summary>
public sealed record SupervisorOptions
{
    /// <summary>How long a started engine has to say where it listens and then answer its health check.</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How often a running engine is asked whether it is well.</summary>
    public TimeSpan HealthInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How many checks in a row may go unanswered before the engine is ended and started again.</summary>
    public int MissedChecksBeforeRestart { get; init; } = 3;

    /// <summary>The pause before the first restart; it doubles with each failure in a row, up to <see cref="LongestPause"/>.</summary>
    public TimeSpan FirstPause { get; init; } = TimeSpan.FromMilliseconds(500);

    public TimeSpan LongestPause { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>After this many failures in a row the supervisor stops trying and says why.</summary>
    public int FailuresBeforeGivingUp { get; init; } = 5;

    /// <summary>An engine that ran this long before stopping was working: its stopping starts the count afresh.</summary>
    public TimeSpan WorkedIfItRan { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long an engine asked to stop is given to finish its writes before it is ended.</summary>
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How often a starting engine's health is asked for.</summary>
    public TimeSpan StartPoll { get; init; } = TimeSpan.FromMilliseconds(100);
}

/// <summary>The engine is not running and will not be until the user does something; the message says what happened.</summary>
public sealed class EngineUnavailableException(string message) : Exception(message);

/// <summary>
/// Starts the engine and keeps it running for as long as the app is open (design 6.4):
/// a fresh token for every start, a wait for it to answer, a watch on the process and on its
/// health check, a restart with a growing pause when it goes, and a stop that lets it
/// finish its writes when the app closes. In production this stands where the Aspire
/// AppHost stands in development.
/// </summary>
/// <param name="isHealthy">Asks the engine at an address whether it is well. False or an exception means no.</param>
public sealed partial class EngineSupervisor(
    IEngineLauncher launcher,
    Func<Uri, CancellationToken, Task<bool>> isHealthy,
    TimeProvider time,
    ILogger<EngineSupervisor> logger,
    SupervisorOptions? options = null,
    string? logPath = null) : IEngineWatch, IAsyncDisposable
{
    public string? LogPath => logPath;

    private readonly SupervisorOptions _options = options ?? new SupervisorOptions();
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _closing = new();

    private EngineState _state = new EngineState.Stopped();
    private TaskCompletionSource<EngineConnection> _running = NewWait();
    private Task? _loop;
    private bool _disposed;
    private TaskCompletionSource _restartAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Returned by <see cref="SuperviseAsync"/> when the engine is to be replaced because someone asked.</summary>
    private const string RestartAsked = "restart asked for";

    /// <summary>What the engine is doing now.</summary>
    public EngineState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>Raised on every change of <see cref="State"/>, on whichever thread noticed it.</summary>
    public event Action<EngineState>? Changed;

    /// <summary>Starts the engine if it has not been started. Returns at once; watch <see cref="State"/>.</summary>
    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _loop ??= Task.Run(() => RunGuardedAsync(_closing.Token));
        }
    }

    /// <summary>Starts over after the supervisor gave up. Does nothing in any other state.</summary>
    public void Retry()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_state is not EngineState.Failed)
            {
                return;
            }

            _running = NewWait();
            _loop = Task.Run(() => RunGuardedAsync(_closing.Token));
        }
    }

    /// <summary>
    /// Replaces the engine with a new one because something it reads only when it starts has
    /// changed. The running engine is asked to stop and given time to finish its writes; this
    /// is not a failure and is not counted as one. After the supervisor gave up it is the
    /// same as <see cref="Retry"/>; before the engine has been started it does nothing.
    /// </summary>
    public void Restart()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_state is EngineState.Failed)
            {
                _running = NewWait();
                _loop = Task.Run(() => RunGuardedAsync(_closing.Token));
                return;
            }

            if (_loop is not null)
            {
                _restartAsked.TrySetResult();
            }
        }
    }

    /// <summary>
    /// The running engine, waiting for it while it starts or restarts. This is what lets a
    /// screen that asked for something during a restart get its answer a moment later
    /// instead of an error.
    /// </summary>
    /// <exception cref="EngineUnavailableException">The supervisor has given up, or the engine did not come up within <paramref name="patience"/>.</exception>
    public async Task<EngineConnection> ConnectionAsync(TimeSpan patience, CancellationToken cancellationToken)
    {
        Task<EngineConnection> running;
        lock (_gate)
        {
            running = _running.Task;
        }

        try
        {
            return await running.WaitAsync(patience, time, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new EngineUnavailableException("The engine is still starting.");
        }
    }

    /// <summary>
    /// The loop, with a floor under it: whatever goes wrong in the supervision itself is
    /// logged and shown as a failure the person can retry, never a loop that has quietly
    /// ended while the window still says "starting".
    /// </summary>
    private async Task RunGuardedAsync(CancellationToken closing)
    {
        try
        {
            await RunAsync(closing).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !closing.IsCancellationRequested)
        {
            LogFault(ex);
            Set(new EngineState.Failed($"NeonSift could not look after its engine: {ex.Message}"));
        }
    }

    private async Task RunAsync(CancellationToken closing)
    {
        var failures = 0;
        for (var attempt = 1; !closing.IsCancellationRequested; attempt++)
        {
            if (launcher.Problem is { } problem)
            {
                Set(new EngineState.Failed(problem));
                return;
            }

            Set(new EngineState.Starting(attempt));
            var started = time.GetTimestamp();
            IEngineProcess? process = null;
            string reason;
            var asked = false;
            try
            {
                var token = EngineToken.Create();
                process = launcher.Start(new EngineLaunch(token));
                reason = await SuperviseAsync(process, token, closing).ConfigureAwait(false);
                asked = ReferenceEquals(reason, RestartAsked);
            }
            catch (EngineStartException ex)
            {
                reason = ex.Message;
            }
            catch (OperationCanceledException) when (closing.IsCancellationRequested)
            {
                reason = "";
            }
            catch (Exception ex)
            {
                // Not a failure anyone planned for. It counts as this start having failed,
                // so it is retried, and shown if it keeps happening.
                LogFault(ex);
                reason = $"The engine could not be started or watched: {ex.Message}";
            }
            finally
            {
                if (process is not null)
                {
                    await EndAsync(process, politely: asked || closing.IsCancellationRequested).ConfigureAwait(false);
                }
            }

            if (closing.IsCancellationRequested)
            {
                break;
            }

            if (asked)
            {
                // Asked for, not a failure: no pause, and the count of failures starts again.
                lock (_gate)
                {
                    _restartAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                LogRestartAsked();
                failures = 0;
                attempt = 0;
                continue;
            }

            // An engine that had been working and then went is a first failure, not one more
            // in a row: it gets a quick restart and a full set of tries.
            failures = time.GetElapsedTime(started) >= _options.WorkedIfItRan ? 1 : failures + 1;
            LogStopped(reason, failures);
            if (failures >= _options.FailuresBeforeGivingUp)
            {
                Set(new EngineState.Failed(reason));
                return;
            }

            var pause = TimeSpan.FromTicks(Math.Min(_options.FirstPause.Ticks << (failures - 1), _options.LongestPause.Ticks));
            Set(new EngineState.Waiting(reason, pause));
            try
            {
                await Task.Delay(pause, time, closing).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        Set(new EngineState.Stopped());
    }

    /// <summary>Follows one engine from its start until it has gone or stopped answering; returns why.</summary>
    private async Task<string> SuperviseAsync(IEngineProcess process, string token, CancellationToken closing)
    {
        var startedAt = time.GetTimestamp();
        using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(closing))
        {
            var timeout = Task.Delay(_options.StartTimeout, time, waiting.Token);
            var first = await Task.WhenAny(process.Listening, process.Exited, timeout).ConfigureAwait(false);
            await waiting.CancelAsync().ConfigureAwait(false);
            closing.ThrowIfCancellationRequested();

            if (first == timeout)
            {
                return $"The engine did not start listening within {_options.StartTimeout.TotalSeconds:N0} seconds.";
            }

            if (first == process.Exited || !process.Listening.IsCompletedSuccessfully)
            {
                return Gone(process, "The engine stopped while it was starting");
            }
        }

        var address = await process.Listening.ConfigureAwait(false);
        while (!await AskAsync(address, closing).ConfigureAwait(false))
        {
            if (process.Exited.IsCompleted)
            {
                return Gone(process, "The engine stopped while it was starting");
            }

            if (time.GetElapsedTime(startedAt) >= _options.StartTimeout)
            {
                return $"The engine started but did not answer within {_options.StartTimeout.TotalSeconds:N0} seconds.";
            }

            await Task.Delay(_options.StartPoll, time, closing).ConfigureAwait(false);
        }

        Set(new EngineState.Running(new EngineConnection(address, token)));
        LogRunning(address, time.GetElapsedTime(startedAt).TotalMilliseconds);

        Task restartAsked;
        lock (_gate)
        {
            restartAsked = _restartAsked.Task;
        }

        var missed = 0;
        while (true)
        {
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(closing);
            var first = await Task.WhenAny(process.Exited, restartAsked, Task.Delay(_options.HealthInterval, time, waiting.Token)).ConfigureAwait(false);
            await waiting.CancelAsync().ConfigureAwait(false);
            closing.ThrowIfCancellationRequested();

            if (first == restartAsked && !process.Exited.IsCompleted)
            {
                return RestartAsked;
            }

            if (first == process.Exited)
            {
                return Gone(process, "The engine stopped unexpectedly");
            }

            missed = await AskAsync(address, closing).ConfigureAwait(false) ? 0 : missed + 1;
            if (missed >= _options.MissedChecksBeforeRestart)
            {
                return "The engine stopped answering.";
            }
        }
    }

    private async Task<bool> AskAsync(Uri address, CancellationToken closing)
    {
        try
        {
            return await isHealthy(address, closing).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !closing.IsCancellationRequested)
        {
            // Refused, timed out, reset: all of them are "no".
            return false;
        }
    }

    private static string Gone(IEngineProcess process, string what)
    {
        var code = process.Exited.IsCompletedSuccessfully ? $" (exit code {process.Exited.Result})" : "";
        var words = process.LastWords.Trim();
        return words.Length > 0 ? $"{what}{code}: {words}" : $"{what}{code}.";
    }

    /// <summary>Politely when the app is closing: the engine finishes its database write. Otherwise it is already gone or not answering.</summary>
    private async Task EndAsync(IEngineProcess process, bool politely)
    {
        try
        {
            if (politely && !process.Exited.IsCompleted)
            {
                process.RequestStop();
                try
                {
                    await process.Exited.WaitAsync(_options.StopTimeout, time).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    LogHadToEnd(_options.StopTimeout.TotalSeconds);
                }
            }

            if (!process.Exited.IsCompleted)
            {
                process.Kill();
            }
        }
        finally
        {
            await process.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void Set(EngineState state)
    {
        lock (_gate)
        {
            if (_state is EngineState.Running && state is not EngineState.Running)
            {
                // Whoever asks next waits for the next engine, not for the one that has gone.
                _running = NewWait();
            }

            _state = state;
            switch (state)
            {
                case EngineState.Running running:
                    _running.TrySetResult(running.Connection);
                    break;
                case EngineState.Failed failed:
                    _running.TrySetException(new EngineUnavailableException(failed.Reason));
                    break;
                case EngineState.Stopped:
                    _running.TrySetException(new EngineUnavailableException("The engine has been stopped."));
                    break;
            }
        }

        // One screen failing to take the news must not stop the others hearing it, nor
        // end the loop that is looking after the engine.
        foreach (var listener in Changed?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action<EngineState>)listener)(state);
            }
            catch (Exception ex)
            {
                LogListenerFailed(ex);
            }
        }
    }

    private static TaskCompletionSource<EngineConnection> NewWait()
    {
        var wait = new TaskCompletionSource<EngineConnection>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Nobody may be waiting when it fails; that is not an unobserved error.
        wait.Task.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return wait;
    }

    /// <summary>Stops the engine, giving it time to finish its writes, and ends supervision.</summary>
    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            loop = _loop;
        }

        await _closing.CancelAsync().ConfigureAwait(false);
        if (loop is not null)
        {
            await loop.ConfigureAwait(false);
        }

        _closing.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The engine is running at {Address} after {Milliseconds:F0} ms")]
    private partial void LogRunning(Uri address, double milliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Reason} (failure {Failures} in a row)")]
    private partial void LogStopped(string reason, int failures);

    [LoggerMessage(Level = LogLevel.Error, Message = "Looking after the engine failed in a way that was not expected")]
    private partial void LogFault(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Something told of the engine's state failed while being told")]
    private partial void LogListenerFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The engine is being started again because a setting it reads at start was changed")]
    private partial void LogRestartAsked();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The engine did not stop within {Seconds:F0} s of being asked and was ended")]
    private partial void LogHadToEnd(double seconds);
}
