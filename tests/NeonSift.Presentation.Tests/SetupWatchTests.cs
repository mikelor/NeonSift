using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class SetupWatchTests
{
    private const string Offered = "offered";
    private const string Working = "working";
    private const string Ready = "ready";
    private const string Done = "done";

    private sealed record Answer(string State);

    private sealed class Engine
    {
        private readonly Queue<Func<Answer>> _answers = new();

        public int Looks { get; private set; }

        public int Restarts { get; private set; }

        public string? RestartSays { get; set; }

        /// <summary>What it answers once the queue is empty.</summary>
        public Answer Then { get; set; } = new(Done);

        public Engine Says(params string[] states)
        {
            foreach (var state in states)
            {
                _answers.Enqueue(() => new Answer(state));
            }

            return this;
        }

        public Engine Fails()
        {
            _answers.Enqueue(() => throw new HttpRequestException("refused"));
            return this;
        }

        public Task<Answer> LookAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Looks++;
            return Task.FromResult(_answers.TryDequeue(out var next) ? next() : Then);
        }

        public Task<string?> RestartAsync(CancellationToken ct)
        {
            Restarts++;
            return Task.FromResult(RestartSays);
        }
    }

    private static SetupWatch<Answer> Watch(Engine engine, bool canRestart = true) => new(
        engine.LookAsync,
        answer => answer.State == Working,
        answer => answer.State == Ready,
        canRestart ? engine.RestartAsync : null,
        ex => $"Said: {ex.Message}",
        TimeProvider.System,
        TimeSpan.FromMilliseconds(1));

    [Fact]
    public async Task Looking_shows_where_the_setup_stands()
    {
        var engine = new Engine().Says(Offered);
        using var watch = Watch(engine);
        var changes = 0;
        watch.Changed += () => changes++;

        await watch.LookAsync();

        Assert.Equal(Offered, watch.Setup!.State);
        Assert.Null(watch.Error);
        Assert.False(watch.IsBusy);
        Assert.Equal(1, engine.Looks);
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task While_the_engine_works_it_is_asked_again_and_started_again_when_what_was_watched_is_ready()
    {
        var engine = new Engine().Says(Offered);
        using var watch = Watch(engine);
        await watch.LookAsync();

        engine.Says(Working, Working, Working, Ready);
        await watch.ChangeAsync(engine.LookAsync);

        Assert.Equal(1, engine.Restarts);
        Assert.Equal(Done, watch.Setup!.State);      // asked once more, of the engine that started
        Assert.False(watch.IsRestarting);
    }

    [Fact]
    public async Task What_is_found_ready_when_the_screen_opens_is_left_for_the_person_to_start()
    {
        var engine = new Engine().Says(Ready);
        using var watch = Watch(engine);

        await watch.LookAsync();

        Assert.Equal(0, engine.Restarts);
        Assert.Equal(Ready, watch.Setup!.State);

        await watch.RestartAsync();
        Assert.Equal(1, engine.Restarts);
    }

    [Fact]
    public async Task A_change_answered_with_ready_starts_the_engine_again_at_once()
    {
        var engine = new Engine().Says(Ready);
        using var watch = Watch(engine);

        await watch.ChangeAsync(engine.LookAsync);

        Assert.Equal(1, engine.Restarts);
    }

    [Fact]
    public async Task A_change_can_name_another_answer_that_needs_the_engine_started_again()
    {
        var engine = new Engine().Says(Offered);
        using var watch = Watch(engine);

        await watch.ChangeAsync(engine.LookAsync, answer => answer.State == Offered);

        Assert.Equal(1, engine.Restarts);
    }

    [Fact]
    public async Task Where_the_app_did_not_start_the_engine_it_is_not_started_again()
    {
        var engine = new Engine().Says(Working, Ready);
        using var watch = Watch(engine, canRestart: false);

        await watch.ChangeAsync(engine.LookAsync);

        Assert.False(watch.CanRestart);
        Assert.Equal(0, engine.Restarts);
        Assert.Equal(Ready, watch.Setup!.State);
    }

    [Fact]
    public async Task An_engine_that_stops_answering_mid_way_is_not_asked_on_and_on()
    {
        var engine = new Engine().Says(Working).Fails();
        using var watch = Watch(engine);

        await watch.ChangeAsync(engine.LookAsync);

        Assert.Null(watch.Setup);
        Assert.Equal("Said: refused", watch.Error);
        Assert.Equal(2, engine.Looks);
        Assert.Equal(0, engine.Restarts);

        engine.Says(Offered);
        await watch.LookAsync();
        Assert.Equal(Offered, watch.Setup!.State);
        Assert.Null(watch.Error);
    }

    [Fact]
    public async Task A_change_that_fails_keeps_what_was_shown_and_says_why()
    {
        var engine = new Engine().Says(Offered);
        using var watch = Watch(engine);
        await watch.LookAsync();

        engine.Fails();
        await watch.ChangeAsync(engine.LookAsync);

        Assert.Equal(Offered, watch.Setup!.State);
        Assert.Equal("Said: refused", watch.Error);
        Assert.Equal(0, engine.Restarts);
    }

    [Fact]
    public async Task Why_the_engine_could_not_be_started_again_is_said()
    {
        var engine = new Engine { RestartSays = "Another program starts the engine here." }.Says(Ready);
        using var watch = Watch(engine);
        await watch.LookAsync();

        await watch.RestartAsync();

        Assert.Equal("Another program starts the engine here.", watch.Error);
        Assert.Equal(1, engine.Looks);       // nothing new to ask about
    }

    [Fact]
    public async Task A_second_change_is_not_taken_while_the_first_is_unanswered()
    {
        var engine = new Engine();
        var held = new TaskCompletionSource<Answer>();
        using var watch = Watch(engine);

        var first = watch.ChangeAsync(_ => held.Task);
        Assert.True(watch.IsBusy);
        await watch.ChangeAsync(engine.LookAsync);
        Assert.Equal(0, engine.Looks);

        held.SetResult(new Answer(Offered));
        await first;
        Assert.False(watch.IsBusy);
        Assert.Equal(Offered, watch.Setup!.State);
    }

    [Fact]
    public async Task A_watch_that_was_let_go_of_stops_asking_and_says_nothing_more()
    {
        var engine = new Engine { Then = new Answer(Working) };
        var watch = Watch(engine);
        var following = watch.ChangeAsync(engine.LookAsync);
        var changes = 0;
        watch.Changed += () => changes++;

        watch.Dispose();
        await following.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var looks = engine.Looks;
        var heard = changes;
        await Task.Delay(20, TestContext.Current.CancellationToken);

        Assert.Equal(looks, engine.Looks);
        Assert.Equal(heard, changes);
        Assert.Equal(0, engine.Restarts);
    }
}

public sealed class SharedRestartTests
{
    private static readonly TimeSpan s_every = TimeSpan.FromMilliseconds(1);

    [Fact]
    public async Task With_nothing_at_work_the_engine_starts_again_at_once()
    {
        var restarts = 0;
        var shared = new SharedRestart(() => { restarts++; return null; }, TimeProvider.System, s_every);
        shared.Protect(() => false);

        Assert.Null(await shared.WhenFreeAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task What_is_ready_waits_for_what_is_still_being_installed_and_the_engine_starts_again_once_for_both()
    {
        var restarts = 0;
        var installing = true;
        var shared = new SharedRestart(() => { restarts++; return null; }, TimeProvider.System, s_every);
        shared.Protect(() => installing);

        // The model has arrived while Windows is still installing the NPU's software.
        var model = shared.WhenFreeAsync(TestContext.Current.CancellationToken);
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.False(model.IsCompleted);
        Assert.True(shared.IsWaiting);
        Assert.Equal(0, restarts);

        // The NPU is ready too, and asks as well.
        installing = false;
        var npu = shared.WhenFreeAsync(TestContext.Current.CancellationToken);
        Assert.Null(await npu);
        Assert.Null(await model.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(1, restarts);
        Assert.False(shared.IsWaiting);
    }

    [Fact]
    public async Task A_start_that_could_not_be_done_is_said_and_can_be_asked_for_again()
    {
        string? says = "Another program starts the engine here.";
        var restarts = 0;
        var shared = new SharedRestart(() => { restarts++; return says; }, TimeProvider.System, s_every);

        Assert.Equal(says, await shared.WhenFreeAsync(TestContext.Current.CancellationToken));
        says = null;
        Assert.Null(await shared.WhenFreeAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, restarts);
    }

    [Fact]
    public async Task A_screen_that_is_left_stops_waiting_and_starts_nothing()
    {
        var restarts = 0;
        var shared = new SharedRestart(() => { restarts++; return null; }, TimeProvider.System, s_every);
        shared.Protect(() => true);
        using var left = new CancellationTokenSource();

        var waiting = shared.WhenFreeAsync(left.Token);
        await left.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(0, restarts);
    }

    [Fact]
    public async Task A_screen_left_just_as_the_work_ends_does_not_start_the_engine_again()
    {
        // The wait is over (nothing is at work) and the screen is gone: the race the wait alone does not see.
        var restarts = 0;
        var shared = new SharedRestart(() => { restarts++; return null; }, TimeProvider.System, s_every);
        shared.Protect(() => false);
        using var left = new CancellationTokenSource();
        await left.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shared.WhenFreeAsync(left.Token));
        Assert.Equal(0, restarts);
    }

    [Fact]
    public async Task Two_setups_followed_at_once_do_not_interrupt_each_other()
    {
        // The model and the NPU as the Engine screen follows them: each with its own watch, one engine.
        var restarts = 0;
        var shared = new SharedRestart(() => { restarts++; return null; }, TimeProvider.System, s_every);
        var npuLeft = 40;
        var restartsWhileInstalling = 0;

        Task<string> Model(CancellationToken ct) => Task.FromResult(restarts > 0 ? "done" : "ready");
        Task<string> Npu(CancellationToken ct)
        {
            if (restarts > 0)
            {
                return Task.FromResult("done");
            }

            if (Interlocked.Decrement(ref npuLeft) > 0)
            {
                return Task.FromResult("working");
            }

            return Task.FromResult("ready");
        }

        SetupWatch<string> Watch(Func<CancellationToken, Task<string>> look) => new(
            look, state => state == "working", state => state == "ready", shared.WhenFreeAsync, ex => ex.Message, TimeProvider.System, s_every);

        using var model = Watch(Model);
        using var npu = Watch(Npu);
        shared.Protect(() => model.IsWorking);
        shared.Protect(() =>
        {
            if (npu.IsWorking && restarts > 0)
            {
                restartsWhileInstalling++;
            }

            return npu.IsWorking;
        });

        var installing = npu.ChangeAsync(Npu);
        var downloaded = model.ChangeAsync(Model);       // ready at once, while the NPU is still being installed
        await Task.WhenAll(installing, downloaded).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, restarts);
        Assert.Equal(0, restartsWhileInstalling);
        Assert.True(npuLeft <= 0);       // the installation ran to its end first
        Assert.Equal("done", model.Setup);
        Assert.Equal("done", npu.Setup);
    }
}

public sealed class SetupOffersTests
{
    [Fact]
    public async Task Not_now_on_an_offer_that_still_stands_is_told_to_the_engine()
    {
        var declined = 0;
        Assert.True(await SetupOffers.NotNowAsync(() => Task.FromResult("offered"), state => state == "offered", () => { declined++; return Task.CompletedTask; }));
        Assert.Equal(1, declined);
    }

    [Fact]
    public async Task Not_now_on_an_offer_left_on_the_screen_does_not_stop_a_download_started_from_Settings()
    {
        // The strip was drawn while the model was offered; the person went to Settings, started
        // the download, came back and pressed "Not now" on the strip. To the engine that is "stop".
        var declined = 0;
        var told = await SetupOffers.NotNowAsync(
            () => Task.FromResult(new NeonSift.Contracts.ModelSetup(NeonSift.Contracts.ModelSetupState.Downloading, Progress: 0.3)),
            setup => EngineText.ModelOffer(setup) is not null,
            () => { declined++; return Task.CompletedTask; });

        Assert.False(told);
        Assert.Equal(0, declined);
        Assert.Null(EngineText.NpuOffer(new NeonSift.Contracts.NpuSetup(NeonSift.Contracts.NpuSetupState.Installing)));
    }
}
