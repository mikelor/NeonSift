using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Contracts;
using NeonSift.EngineHost;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>The supervisor's decisions, against an engine that is played: no process is started here.</summary>
/// <remarks>
/// These run on the real clock with short intervals and wait for states, so they run while
/// no other test does: among a few hundred others a wait could run out with nothing wrong.
/// </remarks>
[Collection(ProcessWideMeasurements.Name)]
public sealed class EngineSupervisorTests : IAsyncDisposable
{
    private static readonly SupervisorOptions s_quick = new()
    {
        StartTimeout = TimeSpan.FromSeconds(5),
        HealthInterval = TimeSpan.FromMilliseconds(20),
        MissedChecksBeforeRestart = 2,
        FirstPause = TimeSpan.FromMilliseconds(10),
        LongestPause = TimeSpan.FromMilliseconds(45),
        FailuresBeforeGivingUp = 4,
        WorkedIfItRan = TimeSpan.FromSeconds(30),
        StopTimeout = TimeSpan.FromMilliseconds(300),
        StartPoll = TimeSpan.FromMilliseconds(5),
    };

    private readonly PlayedLauncher _launcher = new();
    private readonly ConcurrentQueue<EngineState> _states = new();
    private EngineSupervisor? _supervisor;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_supervisor is not null)
        {
            await _supervisor.DisposeAsync();
        }
    }

    private EngineSupervisor Create(SupervisorOptions? options = null)
    {
        _supervisor = new EngineSupervisor(
            _launcher, (address, _) => Task.FromResult(_launcher.Healthy(address)), TimeProvider.System, NullLogger<EngineSupervisor>.Instance, options ?? s_quick);
        _supervisor.Changed += _states.Enqueue;
        return _supervisor;
    }

    private async Task<T> UntilAsync<T>(Func<T, bool>? when = null)
        where T : EngineState
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (_supervisor!.State is T state && (when is null || when(state)))
            {
                return state;
            }

            await Task.Delay(5, Token);
        }

        throw new Xunit.Sdk.XunitException($"Still {_supervisor!.State} after 10 s; wanted {typeof(T).Name}. Seen: {string.Join(", ", _states)}");
    }

    [Fact]
    public async Task Starting_gives_the_engine_a_fresh_token_and_reports_where_it_is_once_it_answers()
    {
        var supervisor = Create();
        Assert.IsType<EngineState.Stopped>(supervisor.State);

        supervisor.Start();
        supervisor.Start();     // asking twice starts one engine
        var running = await UntilAsync<EngineState.Running>();

        var engine = Assert.Single(_launcher.Started);
        Assert.Equal(engine.Address, running.Connection.Address);
        Assert.Equal(engine.Launch.Token, running.Connection.Token);
        Assert.True(running.Connection.Token.Length >= EngineToken.MinimumLength);
        Assert.Equal([typeof(EngineState.Starting), typeof(EngineState.Running)], _states.Select(state => state.GetType()));
        Assert.DoesNotContain(running.Connection.Token, running.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_nobody_planned_for_is_retried_and_then_shown_not_lost()
    {
        _launcher.StartFailure = new InvalidOperationException("No process is associated with this object.");
        var supervisor = Create();
        supervisor.Start();

        var failed = await UntilAsync<EngineState.Failed>();

        Assert.Contains("No process is associated with this object.", failed.Reason, StringComparison.Ordinal);
        Assert.Equal(s_quick.FailuresBeforeGivingUp, _states.OfType<EngineState.Starting>().Count());

        // And the way out still works.
        _launcher.StartFailure = null;
        supervisor.Retry();
        await UntilAsync<EngineState.Running>();
    }

    [Fact]
    public async Task A_listener_that_throws_does_not_end_supervision_or_silence_the_others()
    {
        var supervisor = Create();
        var heard = new ConcurrentQueue<EngineState>();
        supervisor.Changed += _ => throw new InvalidOperationException("A screen that has gone.");
        supervisor.Changed += heard.Enqueue;
        supervisor.Start();
        var first = await UntilAsync<EngineState.Running>();

        _launcher.Started.Single().Exit(code: 1, lastWords: "");
        await UntilAsync<EngineState.Running>(state => state.Connection != first.Connection);

        Assert.Equal(2, heard.OfType<EngineState.Running>().Count());
    }

    [Fact]
    public async Task It_is_not_called_running_until_it_answers_its_health_check()
    {
        _launcher.HealthyFromStart = false;
        var supervisor = Create();
        supervisor.Start();

        await UntilAsync<EngineState.Starting>();
        await Task.Delay(80, Token);
        Assert.IsType<EngineState.Starting>(supervisor.State);

        _launcher.Started.Single().IsHealthy = true;
        await UntilAsync<EngineState.Running>();
    }

    [Fact]
    public async Task An_engine_that_dies_is_started_again_with_a_new_token_and_address()
    {
        var supervisor = Create();
        supervisor.Start();
        var first = await UntilAsync<EngineState.Running>();

        _launcher.Started.Single().Exit(code: -1073741819, lastWords: "Access violation");
        var second = await UntilAsync<EngineState.Running>(state => state.Connection != first.Connection);

        Assert.Equal(2, _launcher.Started.Count);
        Assert.NotEqual(first.Connection.Token, second.Connection.Token);
        Assert.NotEqual(first.Connection.Address, second.Connection.Address);
        var waiting = Assert.Single(_states.OfType<EngineState.Waiting>());
        Assert.Contains("stopped unexpectedly (exit code -1073741819): Access violation", waiting.Reason, StringComparison.Ordinal);
        Assert.Equal(s_quick.FirstPause, waiting.RetryIn);
    }

    [Fact]
    public async Task An_engine_that_stops_answering_is_ended_and_started_again()
    {
        var supervisor = Create();
        supervisor.Start();
        var first = await UntilAsync<EngineState.Running>();

        var hung = _launcher.Started.Single();
        hung.IsHealthy = false;
        await UntilAsync<EngineState.Running>(state => state.Connection != first.Connection);

        Assert.True(hung.Killed);
        Assert.False(hung.AskedToStop);        // it was not answering; asking would only wait
        Assert.Contains(_states.OfType<EngineState.Waiting>(), state => state.Reason == "The engine stopped answering.");
    }

    [Fact]
    public async Task One_missed_check_is_not_a_reason_to_restart()
    {
        var supervisor = Create(s_quick with { MissedChecksBeforeRestart = 1000 });
        supervisor.Start();
        await UntilAsync<EngineState.Running>();

        _launcher.Started.Single().IsHealthy = false;
        await Task.Delay(150, Token);

        Assert.IsType<EngineState.Running>(supervisor.State);
        Assert.Single(_launcher.Started);
    }

    [Fact]
    public async Task An_engine_that_keeps_failing_is_given_up_on_with_the_reason_after_longer_and_longer_pauses()
    {
        _launcher.ExitAtOnce = (3, "Unhandled exception. The catalog was made by a newer NeonSift.");
        var supervisor = Create();
        supervisor.Start();

        var failed = await UntilAsync<EngineState.Failed>();

        Assert.Equal(4, _launcher.Started.Count);
        Assert.Contains("stopped while it was starting (exit code 3): Unhandled exception. The catalog was made by a newer NeonSift.", failed.Reason, StringComparison.Ordinal);
        Assert.Equal(
            [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(40)],
            _states.OfType<EngineState.Waiting>().Select(state => state.RetryIn));
        Assert.Equal([1, 2, 3, 4], _states.OfType<EngineState.Starting>().Select(state => state.Attempt));

        // And it stays given up: nothing more is started behind the user's back.
        await Task.Delay(100, Token);
        Assert.Equal(4, _launcher.Started.Count);
    }

    [Fact]
    public async Task The_pause_between_restarts_stops_growing_at_its_limit()
    {
        _launcher.ExitAtOnce = (1, "");
        var supervisor = Create(s_quick with { FailuresBeforeGivingUp = 6 });
        supervisor.Start();
        await UntilAsync<EngineState.Failed>();

        Assert.Equal([10, 20, 40, 45, 45], _states.OfType<EngineState.Waiting>().Select(state => (int)state.RetryIn.TotalMilliseconds));
    }

    [Fact]
    public async Task Trying_again_after_giving_up_starts_over()
    {
        _launcher.ExitAtOnce = (1, "");
        var supervisor = Create();
        supervisor.Start();
        await UntilAsync<EngineState.Failed>();
        await Assert.ThrowsAsync<EngineUnavailableException>(() => supervisor.ConnectionAsync(TimeSpan.FromSeconds(5), Token));

        _launcher.ExitAtOnce = null;
        supervisor.Retry();
        var running = await UntilAsync<EngineState.Running>();

        Assert.Equal(running.Connection, await supervisor.ConnectionAsync(TimeSpan.FromSeconds(5), Token));
        Assert.Equal(5, _launcher.Started.Count);

        supervisor.Retry();     // only means something after giving up
        await Task.Delay(50, Token);
        Assert.Equal(5, _launcher.Started.Count);
    }

    [Fact]
    public async Task An_engine_that_had_been_working_gets_a_full_set_of_tries_when_it_goes()
    {
        var supervisor = Create(s_quick with { WorkedIfItRan = TimeSpan.FromMilliseconds(60), FailuresBeforeGivingUp = 2 });
        supervisor.Start();

        // Three engines in a row each work for a while and then die. With a limit of two
        // failures in a row that would be the end, were a working engine's death counted as one more.
        for (var i = 1; i <= 3; i++)
        {
            await UntilAsync<EngineState.Running>(_ => _launcher.Started.Count == i);
            await Task.Delay(120, Token);
            _launcher.Started[i - 1].Exit(1, "");
        }

        await UntilAsync<EngineState.Running>(_ => _launcher.Started.Count == 4);
        Assert.All(_states.OfType<EngineState.Waiting>(), state => Assert.Equal(s_quick.FirstPause, state.RetryIn));
    }

    [Fact]
    public async Task A_missing_engine_file_is_said_at_once_and_nothing_is_started()
    {
        _launcher.Problem = "The engine (NeonSift.Engine.exe) is not where the app expects it.";
        var supervisor = Create();
        supervisor.Start();

        var failed = await UntilAsync<EngineState.Failed>();

        Assert.Equal(_launcher.Problem, failed.Reason);
        Assert.Empty(_launcher.Started);
    }

    [Fact]
    public async Task An_engine_that_cannot_be_started_or_never_says_where_it_is_counts_as_a_failure()
    {
        _launcher.StartFailure = new EngineStartException("The engine could not be started: Access is denied.");
        var supervisor = Create(s_quick with { FailuresBeforeGivingUp = 1 });
        supervisor.Start();
        Assert.Equal("The engine could not be started: Access is denied.", (await UntilAsync<EngineState.Failed>()).Reason);

        _launcher.StartFailure = null;
        _launcher.Silent = true;
        await supervisor.DisposeAsync();
        var patient = Create(s_quick with { FailuresBeforeGivingUp = 1, StartTimeout = TimeSpan.FromMilliseconds(60) });
        patient.Start();
        Assert.Equal("The engine did not start listening within 0 seconds.", (await UntilAsync<EngineState.Failed>()).Reason);
        Assert.True(_launcher.Started.Single().Killed);
    }

    [Fact]
    public async Task A_request_made_during_a_restart_waits_for_the_new_engine()
    {
        var supervisor = Create(s_quick with { FirstPause = TimeSpan.FromMilliseconds(150) });
        supervisor.Start();
        var first = await supervisor.ConnectionAsync(TimeSpan.FromSeconds(5), Token);

        _launcher.Started.Single().Exit(1, "");
        await UntilAsync<EngineState.Waiting>();
        var asked = supervisor.ConnectionAsync(TimeSpan.FromSeconds(5), Token);
        Assert.False(asked.IsCompleted);

        var second = await asked;
        Assert.NotEqual(first, second);
        Assert.Equal(_launcher.Started[1].Address, second.Address);
    }

    [Fact]
    public async Task A_request_does_not_wait_for_ever_on_an_engine_that_is_slow_to_start()
    {
        _launcher.HealthyFromStart = false;
        var supervisor = Create();
        supervisor.Start();

        var failure = await Assert.ThrowsAsync<EngineUnavailableException>(() => supervisor.ConnectionAsync(TimeSpan.FromMilliseconds(50), Token));

        Assert.Equal("The engine is still starting.", failure.Message);
    }

    [Fact]
    public async Task A_restart_that_was_asked_for_lets_the_engine_finish_and_is_not_a_failure()
    {
        var supervisor = Create();
        supervisor.Start();
        var first = await UntilAsync<EngineState.Running>();
        var old = _launcher.Started.Single();
        old.ExitsWhenAsked = true;

        supervisor.Restart();
        var second = await UntilAsync<EngineState.Running>(state => state.Connection != first.Connection);

        Assert.True(old.AskedToStop);
        Assert.False(old.Killed);
        Assert.True(old.Disposed);
        Assert.Equal(2, _launcher.Started.Count);
        Assert.NotEqual(first.Connection.Token, second.Connection.Token);

        // No pause and no reason shown: nothing went wrong.
        Assert.Empty(_states.OfType<EngineState.Waiting>());
        Assert.Empty(_states.OfType<EngineState.Failed>());
        Assert.Equal(1, _states.OfType<EngineState.Starting>().Last().Attempt);
    }

    [Fact]
    public async Task It_can_be_restarted_again_and_again_and_an_engine_that_dies_afterwards_is_still_looked_after()
    {
        var supervisor = Create();
        supervisor.Start();
        var running = await UntilAsync<EngineState.Running>();
        for (var round = 0; round < 3; round++)
        {
            _launcher.Started[^1].ExitsWhenAsked = true;
            supervisor.Restart();
            var before = running;
            running = await UntilAsync<EngineState.Running>(state => state.Connection != before.Connection);
        }

        Assert.Equal(4, _launcher.Started.Count);

        _launcher.Started[^1].Exit(code: 1, lastWords: "gone");
        var last = running;
        await UntilAsync<EngineState.Running>(state => state.Connection != last.Connection);
        Assert.Single(_states.OfType<EngineState.Waiting>());
    }

    [Fact]
    public async Task A_request_made_during_an_asked_for_restart_gets_the_new_engine()
    {
        var supervisor = Create();
        supervisor.Start();
        var first = await UntilAsync<EngineState.Running>();
        _launcher.Started.Single().ExitsWhenAsked = true;

        supervisor.Restart();
        await UntilAsync<EngineState>(state => state is not EngineState.Running running || running.Connection != first.Connection);
        var connection = await supervisor.ConnectionAsync(TimeSpan.FromSeconds(5), Token);

        Assert.NotEqual(first.Connection, connection);
    }

    [Fact]
    public async Task Restarting_after_giving_up_starts_over_and_before_any_start_does_nothing()
    {
        var supervisor = Create();
        supervisor.Restart();
        await Task.Delay(50, Token);
        Assert.Empty(_launcher.Started);
        Assert.IsType<EngineState.Stopped>(supervisor.State);

        _launcher.ExitAtOnce = (3, "no");
        supervisor.Start();
        await UntilAsync<EngineState.Failed>();
        _launcher.ExitAtOnce = null;

        supervisor.Restart();
        await UntilAsync<EngineState.Running>();
    }

    [Fact]
    public async Task Closing_asks_the_engine_to_stop_and_lets_it_finish()
    {
        var supervisor = Create();
        supervisor.Start();
        await UntilAsync<EngineState.Running>();
        var engine = _launcher.Started.Single();
        engine.ExitsWhenAsked = true;

        await supervisor.DisposeAsync();

        Assert.True(engine.AskedToStop);
        Assert.False(engine.Killed);
        Assert.True(engine.Disposed);
        Assert.IsType<EngineState.Stopped>(supervisor.State);
        Assert.Single(_launcher.Started);
        await Assert.ThrowsAsync<EngineUnavailableException>(() => supervisor.ConnectionAsync(TimeSpan.FromSeconds(1), Token));
    }

    [Fact]
    public async Task An_engine_that_will_not_stop_when_asked_is_ended_after_a_while()
    {
        var supervisor = Create();
        supervisor.Start();
        await UntilAsync<EngineState.Running>();
        var engine = _launcher.Started.Single();

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await supervisor.DisposeAsync();

        Assert.True(engine.AskedToStop);
        Assert.True(engine.Killed);
        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public async Task Closing_while_waiting_to_restart_starts_nothing_more()
    {
        _launcher.ExitAtOnce = (1, "");
        var supervisor = Create(s_quick with { FirstPause = TimeSpan.FromSeconds(30), LongestPause = TimeSpan.FromSeconds(30) });
        supervisor.Start();
        await UntilAsync<EngineState.Waiting>();

        await supervisor.DisposeAsync();
        await supervisor.DisposeAsync();     // twice is harmless

        Assert.Single(_launcher.Started);
        Assert.IsType<EngineState.Stopped>(supervisor.State);
        Assert.Throws<ObjectDisposedException>(supervisor.Start);
    }

    private sealed class PlayedLauncher : IEngineLauncher
    {
        private int _port = 40000;

        public List<PlayedEngine> Started { get; } = [];

        public string? Problem { get; set; }

        public Exception? StartFailure { get; set; }

        public bool HealthyFromStart { get; set; } = true;

        /// <summary>Never says where it listens.</summary>
        public bool Silent { get; set; }

        public (int Code, string LastWords)? ExitAtOnce { get; set; }

        public IEngineProcess Start(EngineLaunch launch)
        {
            if (StartFailure is not null)
            {
                throw StartFailure;
            }

            var engine = new PlayedEngine(launch, new Uri($"http://127.0.0.1:{Interlocked.Increment(ref _port)}/"), Silent) { IsHealthy = HealthyFromStart };
            lock (Started)
            {
                Started.Add(engine);
            }

            if (ExitAtOnce is var (code, words))
            {
                engine.Exit(code, words);
            }

            return engine;
        }

        public bool Healthy(Uri address)
        {
            lock (Started)
            {
                return Started.Any(engine => engine.Address == address && engine.IsHealthy && !engine.Exited.IsCompleted);
            }
        }
    }

    private sealed class PlayedEngine : IEngineProcess
    {
        private readonly TaskCompletionSource<Uri> _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PlayedEngine(EngineLaunch launch, Uri address, bool silent)
        {
            Launch = launch;
            Address = address;
            if (!silent)
            {
                _listening.SetResult(address);
            }
        }

        public EngineLaunch Launch { get; }

        public Uri Address { get; }

        public volatile bool IsHealthy;

        public bool ExitsWhenAsked { get; set; }

        public bool AskedToStop { get; private set; }

        public bool Killed { get; private set; }

        public bool Disposed { get; private set; }

        public Task<Uri> Listening => _listening.Task;

        public Task<int> Exited => _exited.Task;

        public string LastWords { get; private set; } = "";

        public void Exit(int code, string lastWords)
        {
            LastWords = lastWords;
            _listening.TrySetException(new EngineStartException("exited"));
            _ = _listening.Task.Exception;
            _exited.TrySetResult(code);
        }

        public void RequestStop()
        {
            AskedToStop = true;
            if (ExitsWhenAsked)
            {
                Exit(0, "");
            }
        }

        public void Kill()
        {
            Killed = true;
            Exit(-1, "");
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>The handler that points the app's HTTP client at wherever the engine is now.</summary>
public sealed class EngineConnectionHandlerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Requests_go_to_the_current_engine_with_its_token_and_only_there()
    {
        var launcher = new OneEngine();
        await using var supervisor = new EngineSupervisor(
            launcher, (_, _) => Task.FromResult(true), TimeProvider.System, NullLogger<EngineSupervisor>.Instance);
        supervisor.Start();

        var seen = new List<(Uri? Address, string? Authorization)>();
        using var http = new HttpClient(new EngineConnectionHandler(supervisor, TimeSpan.FromSeconds(5))
        {
            InnerHandler = new Recording(seen),
        })
        {
            BaseAddress = EngineConnectionHandler.Placeholder,
        };

        using var response = await http.GetAsync("api/v1/assets?skip=20&take=10", Token);

        var (address, authorization) = Assert.Single(seen);
        Assert.Equal(new Uri("http://127.0.0.1:41000/api/v1/assets?skip=20&take=10"), address);
        Assert.Equal("Bearer " + launcher.Token, authorization);

        // The token is for the engine. A request to anywhere else is a bug, and is stopped before it leaves.
        await Assert.ThrowsAsync<InvalidOperationException>(() => http.GetAsync("https://example.com/collect", Token));
        Assert.Single(seen);
    }

    [Fact]
    public async Task With_no_engine_to_be_had_a_request_fails_the_way_an_unreachable_engine_does()
    {
        var launcher = new OneEngine { Problem = "The engine is not installed." };
        await using var supervisor = new EngineSupervisor(
            launcher, (_, _) => Task.FromResult(true), TimeProvider.System, NullLogger<EngineSupervisor>.Instance);
        supervisor.Start();
        using var http = new HttpClient(new EngineConnectionHandler(supervisor, TimeSpan.FromSeconds(5)) { InnerHandler = new Recording([]) })
        {
            BaseAddress = EngineConnectionHandler.Placeholder,
        };

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("api/v1/system", Token));

        Assert.Equal("The engine is not installed.", failure.Message);
    }

    private sealed class Recording(List<(Uri?, string?)> seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen.Add((request.RequestUri, request.Headers.Authorization?.ToString()));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed class OneEngine : IEngineLauncher, IEngineProcess
    {
        public string? Problem { get; init; }

        public string Token { get; private set; } = "";

        public Task<Uri> Listening => Task.FromResult(new Uri("http://127.0.0.1:41000/"));

        public Task<int> Exited { get; } = new TaskCompletionSource<int>().Task;

        public string LastWords => "";

        public IEngineProcess Start(EngineLaunch launch)
        {
            Token = launch.Token;
            return this;
        }

        public void RequestStop()
        {
        }

        public void Kill()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class RollingLogTests : IDisposable
{
    private readonly TempFolder _folder = new("neonsift-log");

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void A_full_log_is_set_aside_once_so_the_two_files_stay_within_twice_the_limit()
    {
        var path = Path.Combine(_folder.Path, "logs", "engine.log");
        using (var log = new RollingLog(path, limitBytes: 2000))
        {
            for (var i = 0; i < 400; i++)
            {
                log.Write($"line {i:D4} of the engine's output");
            }
        }

        Assert.Equal(["engine.log", "engine.log.previous"], Directory.GetFiles(Path.GetDirectoryName(path)!).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.InRange(new FileInfo(path).Length, 1, 2100);
        Assert.InRange(new FileInfo(path + ".previous").Length, 1900, 2100);
        Assert.EndsWith("line 0399 of the engine's output", File.ReadAllLines(path)[^1], StringComparison.Ordinal);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}Z line ", File.ReadAllLines(path)[0]);
    }

    [Fact]
    public void A_log_that_cannot_be_written_is_given_up_on_quietly()
    {
        // A folder where the file should be.
        var path = Path.Combine(_folder.Path, "engine.log");
        Directory.CreateDirectory(path);
        using var log = new RollingLog(path);

        log.Write("first");
        log.Write("second");

        Assert.True(Directory.Exists(path));
    }
}

/// <summary>
/// The real thing: the engine as built beside these tests, started as a process by the
/// launcher the app uses, supervised by the supervisor the app uses. This is sprint 9's
/// "killing the engine is recovered from automatically", without the window.
/// </summary>
[Collection(ProcessWideMeasurements.Name)]
public sealed class FileLoggerTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void What_the_app_logs_is_in_the_file_with_who_said_it_and_the_error_and_no_debug_chatter()
    {
        using var log = new RollingLog(Path.Combine(_folder.Path, "app.log"));
        var logger = new FileLogger<FileLoggerTests>(log);
        logger.Log(LogLevel.Debug, default, "chatter", null, (state, _) => state);
        logger.Log(LogLevel.Warning, default, "it went wrong", new InvalidOperationException("because"), (state, _) => state);
        log.Dispose();

        var line = File.ReadAllText(log.Path);
        Assert.Contains("Warning FileLoggerTests: it went wrong System.InvalidOperationException: because", line, StringComparison.Ordinal);
        Assert.DoesNotContain("chatter", line, StringComparison.Ordinal);
    }
}

public sealed class SupervisedEngineProcessTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-supervised");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _data.Dispose();

    private static string EnginePath()
    {
        // artifacts/bin/NeonSift.Engine.Tests/{configuration}/ -> artifacts/bin/NeonSift.Engine/{configuration}/
        var here = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var path = Path.Combine(here, "..", "..", "NeonSift.Engine", Path.GetFileName(here), "NeonSift.Engine.exe");

        // A failure, not a skip: these tests build the engine (a project reference), so it is
        // always there, and a skip would let the launcher, the job object and the stop by
        // closed input go unexercised on CI without anyone seeing.
        Assert.True(File.Exists(path), $"The engine has not been built where these tests look for it: {Path.GetFullPath(path)}");
        return Path.GetFullPath(path);
    }

    [Fact]
    public async Task Switching_access_from_other_devices_restarts_the_engine_with_and_then_without_its_network_listener()
    {
        int lanPort;
        using (var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            lanPort = ((IPEndPoint)free.LocalEndpoint).Port;
        }

        using var log = new RollingLog(Path.Combine(_data.Path, "logs", "engine.log"));
        using var http = new HttpClient();
        var settings = new HostSettings(_data.Path);
        var launcher = new EngineProcessLauncher(
            EnginePath(),
            _data.Path,
            log,
            new Dictionary<string, string>
            {
                ["Engine:ModelsDirectory"] = Path.Combine(_data.Path, "no-models"),
                ["Engine:Lan:Port"] = lanPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
            settings.ForEngine);
        await using var supervisor = new EngineSupervisor(
            launcher, new EngineHealth(http).IsHealthyAsync, TimeProvider.System, NullLogger<EngineSupervisor>.Instance,
            new SupervisorOptions { HealthInterval = TimeSpan.FromMilliseconds(200) });
        using var client = new HttpClient(new EngineConnectionHandler(supervisor, TimeSpan.FromSeconds(60)) { InnerHandler = new SocketsHttpHandler() })
        {
            BaseAddress = EngineConnectionHandler.Placeholder,
        };
        var api = new NeonSift.Client.NeonSiftHttpClient(client);

        // As installed: off, and nothing answers on the LAN port.
        supervisor.Start();
        var first = await supervisor.ConnectionAsync(TimeSpan.FromSeconds(60), Token);
        Assert.False((await api.GetLanStatusAsync(Token)).Enabled);
        Assert.False(await AnswersAsync(lanPort));

        // Switched on, as the Devices screen does through the app.
        settings.SetLanAccess(true);
        supervisor.Restart();
        var second = await NextAsync(supervisor, first);
        var on = await api.GetLanStatusAsync(Token);
        Assert.True(on.Enabled);
        Assert.Equal(lanPort, on.Port);
        Assert.NotNull(PairingLink.NormalizeFingerprint(on.CertificateFingerprint));
        Assert.True(await AnswersAsync(lanPort));
        Assert.True(second.Address.IsLoopback);

        // And off again: the listener is gone with the engine that had it.
        settings.SetLanAccess(false);
        supervisor.Restart();
        await NextAsync(supervisor, second);
        Assert.False((await api.GetLanStatusAsync(Token)).Enabled);
        Assert.False(await AnswersAsync(lanPort));
    }

    /// <summary>
    /// The phone's whole life with a real engine over its real network listener: pair with
    /// the code and the certificate fingerprint, use the library, come back after a restart
    /// of the app, and be told when the computer has removed the device.
    /// </summary>
    [Fact]
    public async Task A_device_pairs_with_the_pinned_engine_uses_it_and_learns_when_it_is_removed()
    {
        int lanPort;
        using (var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            lanPort = ((IPEndPoint)free.LocalEndpoint).Port;
        }

        using var log = new RollingLog(Path.Combine(_data.Path, "logs", "engine.log"));
        using var http = new HttpClient();
        var launcher = new EngineProcessLauncher(EnginePath(), _data.Path, log, new Dictionary<string, string>
        {
            ["Engine:ModelsDirectory"] = Path.Combine(_data.Path, "no-models"),
            ["Engine:Lan:Enabled"] = "true",
            ["Engine:Lan:Port"] = lanPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        await using var supervisor = new EngineSupervisor(
            launcher, new EngineHealth(http).IsHealthyAsync, TimeProvider.System, NullLogger<EngineSupervisor>.Instance,
            new SupervisorOptions { HealthInterval = TimeSpan.FromMilliseconds(200) });
        using var ownerHttp = new HttpClient(new EngineConnectionHandler(supervisor, TimeSpan.FromSeconds(60)) { InnerHandler = new SocketsHttpHandler() })
        {
            BaseAddress = EngineConnectionHandler.Placeholder,
        };
        var owner = new NeonSift.Client.NeonSiftHttpClient(ownerHttp);
        supervisor.Start();
        await supervisor.ConnectionAsync(TimeSpan.FromSeconds(60), Token);

        var lan = await owner.GetLanStatusAsync(Token);
        var fingerprint = PairingLink.NormalizeFingerprint(lan.CertificateFingerprint)!;
        string[] here = ["127.0.0.1"];

        // What the phone reads before a hand-typed pairing is the engine's own fingerprint.
        Assert.Equal(fingerprint, await NeonSift.Client.ServerPin.ReadAsync("127.0.0.1", lanPort, Token));

        var store = new MemoryStore();
        using var phone = new NeonSift.Client.RemoteConnection(store);
        await phone.StartAsync(Token);
        Assert.IsType<NeonSift.Client.RemoteState.Unpaired>(phone.State);

        // A link naming another certificate: the connection is refused before the code is sent,
        // so the code is still good afterwards.
        var code = (await owner.CreatePairingCodeAsync(Token)).Code;
        var wrong = await phone.PairAsync(new PairingLink(here, lanPort, code, new string('A', 64)), "Test phone", Token);
        Assert.Contains("certificate is different", wrong, StringComparison.Ordinal);
        Assert.Null(store.Saved);

        Assert.Null(await phone.PairAsync(new PairingLink(here, lanPort, code, fingerprint), "Test phone", Token));
        var connected = Assert.IsType<NeonSift.Client.RemoteState.Connected>(phone.State);
        Assert.Equal("Test phone", connected.DeviceName);
        Assert.NotNull(store.Saved);

        // The screens' client reaches the library, as a device: it may look, and may not add folders.
        var library = new NeonSift.Client.NeonSiftHttpClient(phone.Client);
        Assert.Equal(0, (await library.GetAssetsAsync(0, 10, cancellationToken: Token)).Total);
        Assert.Equal("Test phone", (await library.GetThisDeviceAsync(Token))?.Name);
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => library.AddRootAsync(_data.Path, Token));
        Assert.True(refused is HttpRequestException or NeonSift.Client.NeonSiftApiException, refused.ToString());
        Assert.IsType<NeonSift.Client.RemoteState.Connected>(phone.State);

        // The app closed and opened again: what was saved is enough.
        using (var again = new NeonSift.Client.RemoteConnection(store))
        {
            await again.StartAsync(Token);
            Assert.IsType<NeonSift.Client.RemoteState.Connected>(again.State);
        }

        // Removed at the computer: the phone's next request says so.
        var device = Assert.Single(await owner.GetDevicesAsync(Token));
        Assert.True(await owner.RemoveDeviceAsync(device.DeviceId, Token));
        await Assert.ThrowsAsync<HttpRequestException>(() => library.GetAssetsAsync(0, 10, cancellationToken: Token));
        Assert.IsType<NeonSift.Client.RemoteState.Removed>(phone.State);

        using var afterwards = new NeonSift.Client.RemoteConnection(store);
        await afterwards.StartAsync(Token);
        Assert.IsType<NeonSift.Client.RemoteState.Removed>(afterwards.State);
    }

    private sealed class MemoryStore : NeonSift.Client.IConnectionStore
    {
        public NeonSift.Client.SavedConnection? Saved { get; private set; }

        // Through the text a real store keeps, so that what is saved is what can be read back.
        public Task<NeonSift.Client.SavedConnection?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(NeonSift.Client.SavedConnection.TryParse(Saved?.ToJson()));

        public Task SaveAsync(NeonSift.Client.SavedConnection connection, CancellationToken cancellationToken = default)
        {
            Saved = connection;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Saved = null;
            return Task.CompletedTask;
        }
    }

    private static async Task<EngineConnection> NextAsync(EngineSupervisor supervisor, EngineConnection after)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            if (supervisor.State is EngineState.Running running && running.Connection != after)
            {
                return running.Connection;
            }

            await Task.Delay(50, Token);
        }

        throw new Xunit.Sdk.XunitException($"No new engine after a minute; state {supervisor.State}.");
    }

    private static async Task<bool> AnswersAsync(int port)
    {
        using var socket = new System.Net.Sockets.TcpClient();
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, port, Token);
            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    [Fact]
    public async Task The_engine_starts_closed_is_recovered_when_killed_and_stops_cleanly_when_the_app_closes()
    {
        var logPath = Path.Combine(_data.Path, "logs", "engine.log");
        using var log = new RollingLog(logPath);
        using var http = new HttpClient();
        var launcher = new EngineProcessLauncher(EnginePath(), _data.Path, log, new Dictionary<string, string>
        {
            ["Engine:ModelsDirectory"] = Path.Combine(_data.Path, "no-models"),
        });
        var supervisor = new EngineSupervisor(
            launcher, new EngineHealth(http).IsHealthyAsync, TimeProvider.System, NullLogger<EngineSupervisor>.Instance,
            new SupervisorOptions { HealthInterval = TimeSpan.FromMilliseconds(200) });
        var tokens = new List<string>();
        try
        {
            supervisor.Start();
            EngineConnection first;
            try
            {
                first = await supervisor.ConnectionAsync(TimeSpan.FromSeconds(60), Token);
            }
            catch (EngineUnavailableException ex)
            {
                // Say what the engine said, or the failure is a riddle.
                var said = File.Exists(logPath) ? string.Join('\n', ReadLog(logPath).TakeLast(30)) : "(no log)";
                throw new Xunit.Sdk.XunitException($"{ex.Message} State: {supervisor.State}. Engine output:\n{said}");
            }

            tokens.Add(first.Token);

            // On loopback, on a port the system chose, and closed to anyone without the token.
            Assert.True(first.Address.IsLoopback);
            Assert.NotEqual(5310, first.Address.Port);
            using (var refused = await http.GetAsync(new Uri(first.Address, "api/v1/system"), Token))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            }

            using var client = new HttpClient(new EngineConnectionHandler(supervisor, TimeSpan.FromSeconds(60)) { InnerHandler = new SocketsHttpHandler() })
            {
                BaseAddress = EngineConnectionHandler.Placeholder,
            };
            var api = new NeonSift.Client.NeonSiftHttpClient(client);
            Assert.False(string.IsNullOrEmpty((await api.GetSystemInfoAsync(Token)).Version));

            // Killed from outside, as from Task Manager.
            var engines = System.Diagnostics.Process.GetProcessesByName("NeonSift.Engine")
                .Where(process => Listens(process, first.Address.Port)).ToList();
            var victim = Assert.Single(engines);
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            victim.Kill();

            // The same client, with nothing done to it, gets its answer from the new engine.
            EngineConnection second;
            do
            {
                await Task.Delay(50, Token);
                second = await supervisor.ConnectionAsync(TimeSpan.FromSeconds(60), Token);
            }
            while (second == first);

            Assert.False(string.IsNullOrEmpty((await api.GetSystemInfoAsync(Token)).Version));
            Measured.Report($"engine killed to answering again: {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms");
            tokens.Add(second.Token);
            Assert.NotEqual(first.Token, second.Token);
        }
        finally
        {
            await supervisor.DisposeAsync();
        }

        // Asked to stop, it went by itself: exit code 0, not ended.
        var lines = ReadLog(logPath);
        Assert.Contains(lines, line => line.Contains("the engine is stopping", StringComparison.Ordinal));
        Assert.EndsWith("--- engine exited with code 0", lines[^1], StringComparison.Ordinal);
        Assert.Equal(2, lines.Count(line => line.Contains("--- engine started", StringComparison.Ordinal)));
        Assert.All(tokens, token => Assert.DoesNotContain(lines, line => line.Contains(token, StringComparison.Ordinal)));

        // And it left a catalog that opens.
        Assert.True(File.Exists(Path.Combine(_data.Path, "catalog.db")));
    }

    /// <summary>Reads the log while the launcher still has it open for writing.</summary>
    private static string[] ReadLog(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Which of the machine's engine processes is ours: the one whose listener answers to our token on our port.</summary>
    private static bool Listens(System.Diagnostics.Process process, int port)
    {
        try
        {
    
            return System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(listener => listener.Port == port)
                && process.MainModule?.FileName is { } file
                && string.Equals(Path.GetFullPath(file), EnginePath(), StringComparison.OrdinalIgnoreCase)
                && process.StartTime > DateTime.Now.AddMinutes(-2)
                && OwnsPort(process.Id, port);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static bool OwnsPort(int processId, int port)
    {
        using var netstat = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("netstat", "-ano -p TCP")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        var output = netstat.StandardOutput.ReadToEnd();
        netstat.WaitForExit();
        return output.Split('\n').Any(line =>
            line.Contains($"127.0.0.1:{port} ", StringComparison.Ordinal) && line.Contains("LISTENING", StringComparison.Ordinal)
            && line.TrimEnd().EndsWith(" " + processId, StringComparison.Ordinal));
    }
}

/// <summary>The app's decisions that need no window: what to show, which drives arrived, which copy is which, what Explorer may be given.</summary>
public sealed class HostSettingsTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-data");

    public void Dispose() => _data.Dispose();

    [Fact]
    public void Access_from_other_devices_is_off_until_asked_for_and_the_engine_is_told_so()
    {
        var settings = new HostSettings(Path.Combine(_data.Path, "not-made-yet"));

        Assert.False(settings.LanAccess);
        Assert.Equal("false", settings.ForEngine()[HostSettings.LanEnabledKey]);
        Assert.False(Directory.Exists(Path.GetDirectoryName(settings.Path)));      // reading makes nothing
    }

    [Fact]
    public void The_choice_is_kept_for_the_next_time_the_app_opens_and_can_be_taken_back()
    {
        var settings = new HostSettings(_data.Path);

        settings.SetLanAccess(true);
        Assert.True(new HostSettings(_data.Path).LanAccess);
        Assert.Equal("true", new HostSettings(_data.Path).ForEngine()[HostSettings.LanEnabledKey]);
        Assert.Equal([HostSettings.FileName], Directory.GetFiles(_data.Path).Select(Path.GetFileName));

        settings.SetLanAccess(false);
        Assert.False(new HostSettings(_data.Path).LanAccess);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[true]")]
    [InlineData("{}")]
    [InlineData("{\"lanAccess\":\"true\"}")]
    [InlineData("{\"lanAccess\":1}")]
    [InlineData("{\"LanAccess\":true}")]
    public void A_file_that_does_not_plainly_say_on_means_off(string content)
    {
        File.WriteAllText(Path.Combine(_data.Path, HostSettings.FileName), content);

        Assert.False(new HostSettings(_data.Path).LanAccess);
    }
}

public sealed class HostLogicTests
{
    private static readonly EngineConnection s_connection = new(new Uri("http://127.0.0.1:40001/"), new string('t', 64));

    [Fact]
    public void Before_the_engine_has_ever_answered_the_window_shows_no_screens()
    {
        Assert.Equal(EngineView.Starting, EngineViews.For(new EngineState.Stopped(), everRan: false));
        Assert.Equal(EngineView.Starting, EngineViews.For(new EngineState.Starting(1), everRan: false));
        Assert.Equal(EngineView.Starting, EngineViews.For(new EngineState.Waiting("It stopped.", TimeSpan.FromSeconds(1)), everRan: false));
        Assert.Equal(EngineView.Screens, EngineViews.For(new EngineState.Running(s_connection), everRan: true));
    }

    [Fact]
    public void A_restart_keeps_the_screens_under_a_strip()
    {
        Assert.Equal(EngineView.ScreensWhileRestarting, EngineViews.For(new EngineState.Starting(2), everRan: true));
        Assert.Equal(EngineView.ScreensWhileRestarting, EngineViews.For(new EngineState.Waiting("It stopped.", TimeSpan.FromSeconds(1)), everRan: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Giving_up_always_shows_the_way_to_try_again(bool everRan) =>
        Assert.Equal(EngineView.GaveUp, EngineViews.For(new EngineState.Failed("It would not start."), everRan));

    [Fact]
    public void The_screens_start_afresh_with_each_new_engine_even_when_the_states_between_were_missed()
    {
        var second = new EngineState.Running(new EngineConnection(new Uri("http://127.0.0.1:40002/"), new string('u', 64)));
        var session = EngineSession.Fresh.On(new EngineState.Starting(1));
        Assert.Equal((EngineView.Starting, 0), (session.View, session.Generation));

        session = session.On(new EngineState.Running(s_connection));
        Assert.Equal((EngineView.Screens, 1), (session.View, session.Generation));
        Assert.Equal(session, session.On(new EngineState.Running(s_connection)));       // the same engine, said twice

        Assert.Equal(2, session.On(second).Generation);
        session = session.On(new EngineState.Starting(2));
        Assert.Equal((EngineView.ScreensWhileRestarting, 1), (session.View, session.Generation));
        Assert.Equal((EngineView.Screens, 2), (session.On(second).View, session.On(second).Generation));
    }

    [Fact]
    public void Each_state_without_screens_is_said_and_only_giving_up_offers_to_try_again()
    {
        var starting = EngineNotice.For(EngineSession.Fresh.On(new EngineState.Starting(1)));
        Assert.Equal(("Starting NeonSift…", true, false), (starting.Heading, starting.IsWaiting, starting.CanRetry));

        var waiting = EngineNotice.For(EngineSession.Fresh.On(new EngineState.Waiting("It stopped.", TimeSpan.FromSeconds(1))));
        Assert.Equal(("Starting again…", "It stopped.", true, false), (waiting.Heading, waiting.Detail, waiting.IsWaiting, waiting.CanRetry));

        var never = EngineSession.Fresh.On(new EngineState.Failed("No engine."));
        Assert.Equal(new EngineNotice("NeonSift could not start", "No engine.", IsWaiting: false, CanRetry: true), EngineNotice.For(never));
        var later = EngineSession.Fresh.On(new EngineState.Running(s_connection)).On(new EngineState.Failed("It stopped five times."));
        Assert.Equal("NeonSift's engine has stopped", EngineNotice.For(later).Heading);

        Assert.Equal(@"The engine's log is in C:\logs\engine.log", EngineNotice.LogLine(@"C:\logs\engine.log"));
        Assert.Null(EngineNotice.LogLine(null));
    }

    [Fact]
    public async Task Closing_goes_through_every_step_past_one_that_fails_and_one_that_hangs()
    {
        var done = new List<string>();
        var reported = new List<(string, Type)>();
        await ClosingSteps.RunAsync(
            TimeSpan.FromSeconds(3),        // for every step: on a busy machine a step can wait that long for a thread, and would count as hanging
            (name, ex) => reported.Add((name, ex.GetType())),
            ("throws at once", () => throw new InvalidOperationException()),
            ("throws later", () => Task.FromException(new IOException())),
            ("hangs", () => new TaskCompletionSource().Task),
            ("works", () =>
            {
                done.Add("works");
                return Task.CompletedTask;
            }));

        Assert.Equal(["works"], done);
        Assert.Equal([("throws at once", typeof(InvalidOperationException)), ("throws later", typeof(IOException)), ("hangs", typeof(TimeoutException))], reported);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_reaches_every_step_and_returns_when_reporting_hangs_or_fails(bool hangs)
    {
        using var stuck = new ManualResetEventSlim();
        var done = new List<string>();
        var reports = 0;
        Task Step(string name)
        {
            done.Add(name);
            return Task.CompletedTask;
        }

        try
        {
            await ClosingSteps.RunAsync(
                TimeSpan.FromSeconds(3),        // room for a busy machine, as above
                (_, _) =>
                {
                    Interlocked.Increment(ref reports);
                    if (!hangs)
                    {
                        throw new IOException("the log cannot be written");
                    }

                    stuck.Wait();       // as a write to a stalled disk does, holding its thread
                },
                ("fails", () => throw new InvalidOperationException()),
                ("stopping the engine", () => Step("engine")),
                ("fails too", () => throw new InvalidOperationException()),
                ("closing the log hangs", () =>
                {
                    stuck.Wait();
                    return Task.CompletedTask;
                }),
                ("last", () => Step("last")))
                .WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

            Assert.Equal(["engine", "last"], done);
            Assert.Equal(1, reports);       // not tried again: each try could take the whole limit
        }
        finally
        {
            stuck.Set();
        }
    }

    [Theory]
    [InlineData(96u, 2560, 1400, 1320, 880, 640, 480)]
    [InlineData(144u, 2560, 1400, 1980, 1320, 960, 720)]
    [InlineData(192u, 1920, 1040, 1920, 1040, 1280, 960)]     // a small screen at 200 percent: what there is room for
    [InlineData(0u, 1000, 400, 1000, 400, 640, 400)]
    public void The_window_opens_at_its_size_or_what_the_screen_has_room_for(uint dpi, int roomWidth, int roomHeight, int width, int height, int leastWidth, int leastHeight)
    {
        Assert.Equal((width, height), WindowSizes.Opening(dpi, roomWidth, roomHeight));
        Assert.Equal((leastWidth, leastHeight), WindowSizes.Smallest(dpi, roomWidth, roomHeight));
    }

    private static VolumeInfo Volume(Guid id, bool online) =>
        new(id, "Trips", "exFAT", IsRemovable: true, online, online ? @"E:\" : null, DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_drive_has_arrived_when_one_known_to_be_away_is_now_connected()
    {
        var card = Guid.NewGuid();
        var disk = Guid.NewGuid();
        var added = Guid.NewGuid();
        var before = new Dictionary<Guid, bool> { [card] = false, [disk] = true };

        var arrived = DriveArrivals.Arrived(before, [Volume(card, online: true), Volume(disk, online: true), Volume(added, online: true)]);

        // Not the disk that was there all along, and not the volume the person has just added.
        Assert.Equal([card], arrived.Select(volume => volume.VolumeId));
    }

    [Fact]
    public void The_first_list_and_a_drive_going_away_are_not_arrivals()
    {
        var card = Guid.NewGuid();

        Assert.Empty(DriveArrivals.Arrived(before: null, [Volume(card, online: true)]));
        Assert.Empty(DriveArrivals.Arrived(new Dictionary<Guid, bool> { [card] = true }, [Volume(card, online: false)]));
        Assert.Empty(DriveArrivals.Arrived(new Dictionary<Guid, bool> { [card] = false }, [Volume(card, online: false)]));
    }

    [Fact]
    public void Two_copies_on_one_data_folder_agree_on_a_name_however_it_is_written()
    {
        var folder = Path.Combine(Path.GetTempPath(), "NeonSift-Names");
        var name = InstanceNames.For(folder);

        Assert.Equal(name, InstanceNames.For(folder + Path.DirectorySeparatorChar));
        Assert.Equal(name, InstanceNames.For(folder.ToUpperInvariant()));
        Assert.Equal(name, InstanceNames.For(folder.ToLowerInvariant().Replace('\\', '/')));
        Assert.Equal(name, InstanceNames.For(Path.Combine(folder, "sub", "..")));
        Assert.NotEqual(name, InstanceNames.For(folder + "-Dev"));

        // A mutex name: no separators, and nothing of the path in it.
        Assert.Matches("^NeonSift-[0-9A-F]{24}$", name);
    }

    [Theory]
    [InlineData(@"E:\Photos\2026\04\IMG_0082.jpg", @"E:\Photos\2026\04\IMG_0082.jpg")]
    [InlineData(@"E:\Photos/2026/04/IMG_0082.jpg", @"E:\Photos\2026\04\IMG_0082.jpg")]      // whatever separators the catalog kept
    [InlineData(@"\\nas\photos\trip\a b.jpg", @"\\nas\photos\trip\a b.jpg")]
    [InlineData(@"E:\Photos\..\Other\a.jpg", @"E:\Other\a.jpg")]
    public void A_full_path_is_given_to_explorer_in_windows_form(string path, string expected) =>
        Assert.Equal(expected, RevealPaths.Normalize(path));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"Photos\a.jpg")]                          // relative
    [InlineData(@"\Photos\a.jpg")]                         // rooted, but on whichever drive is current
    [InlineData(@"E:a.jpg")]                               // relative to a drive's current folder
    [InlineData("E:\\Photos\\a.jpg\" /select,\"C:\\Windows")]  // a quote would end the argument
    [InlineData(@"\\?\E:\Photos\a.jpg")]
    [InlineData(@"\\.\PhysicalDrive0")]
    public void Anything_else_is_not_given_to_explorer(string? path) =>
        Assert.Null(RevealPaths.Normalize(path));
}
