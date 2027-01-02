using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI.Components;
using NeonSift.UI.Services;
using EnginePage = NeonSift.UI.Pages.Engine;

namespace NeonSift.UI.Tests;

/// <summary>The accept screen for the NPU's software (sprint 15).</summary>
public sealed class NpuSetupCardTests : BunitContext
{
    private static readonly DateTimeOffset s_when = new(2026, 12, 28, 9, 30, 0, TimeSpan.Zero);

    private Npu Use(NpuSetup state, string backend = "cpu")
    {
        var client = new Npu(state, backend);
        Services.AddSingleton<INeonSiftClient>(client);
        return client;
    }

    private IRenderedComponent<NpuSetupCard> Card() =>
        Render<NpuSetupCard>(parameters => parameters.Add(card => card.PollEvery, TimeSpan.FromMilliseconds(5)));

    // The card inside an app that started the engine, and so can start it again.
    private IRenderedComponent<NpuSetupCard> CardIn(FakeShell shell) =>
        Render<NpuSetupCard>(parameters => parameters
            .Add(card => card.PollEvery, TimeSpan.FromMilliseconds(5))
            .AddCascadingValue(new HostContext(IsOnEngineMachine: true, Shell: shell)));

    [Fact]
    public void A_machine_that_cannot_have_the_npu_is_shown_nothing()
    {
        Use(new NpuSetup(NpuSetupState.Unavailable, "The Hexagon NPU is only reachable from an ARM64 build."));

        Assert.Empty(Card().Markup.Trim());
    }

    [Theory]
    [InlineData("cpu", true)]
    [InlineData("qnn-htp", false)]
    public void An_engine_that_is_still_starting_is_asked_again_until_it_says_whether_the_npu_is_in_use(string then, bool again)
    {
        var client = Use(new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: s_when), SystemInfo.BackendStarting);
        var card = Render<NpuSetupCard>(parameters => parameters.Add(c => c.AskAgainAfter, TimeSpan.FromMilliseconds(5)));
        Assert.Contains("The NPU is set up.", card.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Set up again", card.Markup, StringComparison.Ordinal);

        client.Backend = then;
        card.WaitForAssertion(() => Assert.Equal(again, card.Markup.Contains("Set up again", StringComparison.Ordinal)));

        // Known now, and not asked any more.
        card.WaitForState(() => Settled(client));
        Assert.Equal(again, card.Markup.Contains("set up but not in use", StringComparison.Ordinal));

        static bool Settled(Npu client)
        {
            var reads = client.Reads;
            Thread.Sleep(60);
            return client.Reads == reads;
        }
    }

    [Fact]
    public void The_offer_says_whose_software_it_is_what_pressing_agrees_to_and_where_the_license_is()
    {
        var client = Use(new NpuSetup(NpuSetupState.Offered));

        var card = Card();

        Assert.Contains("Qualcomm's", card.Markup, StringComparison.Ordinal);
        Assert.Contains("not open source", card.Markup, StringComparison.Ordinal);
        Assert.Contains("Windows downloads it from Microsoft", card.Markup, StringComparison.Ordinal);
        Assert.Contains("you agree to use it under that license", card.Markup, StringComparison.Ordinal);
        Assert.Contains("LICENSE.pdf", card.Markup, StringComparison.Ordinal);       // where the text is, since it cannot be shown
        Assert.Equal([NpuSetupCard.QualcommSdk, NpuSetupCard.LicenseNotices], card.FindAll("a").Select(link => link.GetAttribute("href")));
        Assert.Equal("Set up the NPU", card.Find("button").TextContent);
        Assert.Equal(0, client.Accepts);
    }

    [Fact]
    public void Accepting_follows_windows_until_it_is_done_and_says_to_open_neonsift_again()
    {
        var client = Use(new NpuSetup(NpuSetupState.Offered));
        client.OnAccept = () => new NpuSetup(NpuSetupState.Installing, Progress: 0.4, AcceptedAtUtc: s_when);
        var card = Card();

        card.Find("button").Click();

        card.WaitForAssertion(() =>
        {
            Assert.Contains("Windows is installing Qualcomm's NPU software.", card.Markup, StringComparison.Ordinal);
            Assert.Equal("0.4", card.Find("progress").GetAttribute("value"));
        });
        Assert.Empty(card.FindAll("button"));

        client.State = new NpuSetup(NpuSetupState.RestartNeeded, AcceptedAtUtc: s_when);

        card.WaitForAssertion(() => Assert.Contains("Close NeonSift and open it again", card.Markup, StringComparison.Ordinal));
        Assert.Equal(1, client.Accepts);
    }

    [Fact]
    public void In_the_app_setting_up_ends_with_the_engine_started_again_and_the_npu_in_use_with_no_more_steps()
    {
        var client = Use(new NpuSetup(NpuSetupState.Offered));
        client.OnAccept = () => new NpuSetup(NpuSetupState.Installing, Progress: 0.4, AcceptedAtUtc: s_when);
        var shell = new FakeShell { CanRestartEngine = true };
        shell.OnRestart = () =>
        {
            client.State = new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: s_when);
            client.Backend = "qnn-htp";
        };
        var card = CardIn(shell);

        card.Find("button").Click();
        card.WaitForAssertion(() => Assert.Contains("Windows is installing", card.Markup, StringComparison.Ordinal));
        client.State = new NpuSetup(NpuSetupState.RestartNeeded, AcceptedAtUtc: s_when);

        card.WaitForAssertion(() => Assert.Contains("The NPU is set up.", card.Markup, StringComparison.Ordinal));
        Assert.Equal(1, shell.Restarts);
        Assert.DoesNotContain("Close NeonSift", card.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Windows_having_the_software_already_goes_straight_to_starting_the_engine_again()
    {
        var client = Use(new NpuSetup(NpuSetupState.Offered));
        client.OnAccept = () => new NpuSetup(NpuSetupState.RestartNeeded, AcceptedAtUtc: s_when);
        var shell = new FakeShell { CanRestartEngine = true };
        shell.OnRestart = () => client.State = new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: s_when);
        var card = CardIn(shell);

        card.Find("button").Click();

        card.WaitForAssertion(() => Assert.Equal(1, shell.Restarts));
    }

    [Fact]
    public void A_card_that_finds_the_software_installed_earlier_asks_before_starting_the_engine_again()
    {
        var client = Use(new NpuSetup(NpuSetupState.RestartNeeded, AcceptedAtUtc: s_when));
        var shell = new FakeShell { CanRestartEngine = true };
        shell.OnRestart = () => client.State = new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: s_when);
        var card = CardIn(shell);

        Assert.Equal(0, shell.Restarts);
        Assert.DoesNotContain("Close NeonSift", card.Markup, StringComparison.Ordinal);

        card.FindAll("button").Single(button => button.TextContent == "Start using the NPU").Click();

        card.WaitForAssertion(() => Assert.Equal(1, shell.Restarts));
    }

    [Fact]
    public void Stopping_while_the_npu_is_in_use_starts_the_engine_again_so_it_stops_at_once()
    {
        var client = Use(new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: s_when), backend: "qnn-htp");
        client.OnWithdraw = () => new NpuSetup(NpuSetupState.Declined, "The NPU stays in use until NeonSift is closed and opened again.");
        var shell = new FakeShell { CanRestartEngine = true };
        shell.OnRestart = () => client.State = new NpuSetup(NpuSetupState.Declined);
        var card = CardIn(shell);
        card.WaitForAssertion(() => Assert.Contains("The NPU is set up.", card.Markup, StringComparison.Ordinal));

        card.Find("button").Click();

        card.WaitForAssertion(() => Assert.Equal("Set up the NPU", card.Find("button").TextContent));
        Assert.Equal(1, shell.Restarts);
        Assert.DoesNotContain("stays in use", card.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void An_app_that_cannot_start_the_engine_again_says_why_and_what_to_do_instead()
    {
        var client = Use(new NpuSetup(NpuSetupState.RestartNeeded, AcceptedAtUtc: s_when));
        var shell = new FakeShell { CanRestartEngine = true, RestartProblem = "The engine could not be started again." };
        var card = CardIn(shell);

        card.FindAll("button").Single(button => button.TextContent == "Start using the NPU").Click();

        card.WaitForAssertion(() => Assert.Contains("The engine could not be started again.", card.Find(".ns-error").TextContent, StringComparison.Ordinal));
        Assert.Equal(NpuSetupState.RestartNeeded, client.State.State);
    }

    [Fact]
    public void Someone_sent_from_the_offer_is_taken_to_the_card()
    {
        Use(new NpuSetup(NpuSetupState.Offered));
        Services.GetRequiredService<NavigationManager>().NavigateTo("engine#ns-npu-heading");

        var card = Card();

        card.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke());
    }

    [Fact]
    public void A_failure_shows_what_windows_said_and_offers_another_try()
    {
        var client = Use(new NpuSetup(NpuSetupState.Failed, "Windows could not reach its store.", AcceptedAtUtc: s_when));
        var card = Card();

        Assert.Contains("The NPU was not set up. Windows could not reach its store.", card.Find(".ns-error").TextContent, StringComparison.Ordinal);

        card.Find("button").Click();

        Assert.Equal(1, client.Accepts);
    }

    [Fact]
    public void Once_set_up_it_says_when_it_was_accepted_and_the_acceptance_can_be_withdrawn()
    {
        var client = Use(new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: s_when), backend: "qnn-htp");
        client.OnWithdraw = () => new NpuSetup(NpuSetupState.Offered, "The NPU stays in use until NeonSift is closed and opened again.");
        var card = Card();

        card.WaitForAssertion(() => Assert.Contains("The NPU is set up.", card.Markup, StringComparison.Ordinal));
        Assert.Contains($"on {s_when.ToLocalTime():d}", card.Markup, StringComparison.Ordinal);
        Assert.Equal("Stop using the NPU", Assert.Single(card.FindAll("button")).TextContent);

        card.Find("button").Click();

        card.WaitForAssertion(() => Assert.Contains("stays in use until NeonSift is closed", card.Markup, StringComparison.Ordinal));
        Assert.Equal(1, client.Withdrawals);
    }

    [Fact]
    public void Accepted_but_on_the_processor_offers_to_set_it_up_again()
    {
        var client = Use(new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: s_when), backend: "cpu");
        var card = Card();

        card.WaitForAssertion(() => Assert.Contains("set up but not in use", card.Markup, StringComparison.Ordinal));
        card.FindAll("button").Single(button => button.TextContent == "Set up again").Click();

        Assert.Equal(1, client.Accepts);
    }

    [Fact]
    public void An_engine_that_refuses_is_said_in_its_own_words()
    {
        var client = Use(new NpuSetup(NpuSetupState.Offered));
        client.OnAccept = () => throw new NeonSiftApiException(new ApiError("local_only", "The NPU can only be set up from the machine the engine runs on."));
        var card = Card();

        card.Find("button").Click();

        card.WaitForAssertion(() => Assert.Contains("only be set up from the machine the engine runs on", card.Markup, StringComparison.Ordinal));
        Assert.False(card.Find("button").HasAttribute("disabled"));
    }

    [Fact]
    public void An_engine_that_does_not_answer_at_first_is_said_and_can_be_asked_again()
    {
        var client = Use(new NpuSetup(NpuSetupState.Offered));
        client.OnRead = () => throw new HttpRequestException("No connection could be made.");

        var card = Card();

        Assert.Contains("did not say whether the NPU is set up: No connection could be made.", card.Find(".ns-error").TextContent, StringComparison.Ordinal);

        client.OnRead = null;
        card.Find("button").Click();

        card.WaitForAssertion(() => Assert.Equal("Set up the NPU", card.Find("button").TextContent));
        Assert.Empty(card.Find(".ns-error").TextContent);
    }

    [Theory]
    [InlineData(typeof(HttpRequestException))]
    [InlineData(typeof(TaskCanceledException))]
    [InlineData(typeof(System.Text.Json.JsonException))]
    public void Losing_the_engine_while_windows_installs_leaves_the_reason_on_the_screen(Type failure)
    {
        var client = Use(new NpuSetup(NpuSetupState.Offered));
        client.OnAccept = () => new NpuSetup(NpuSetupState.Installing, Progress: 0.4, AcceptedAtUtc: s_when);
        var card = Card();
        card.Find("button").Click();
        card.WaitForAssertion(() => Assert.Contains("Windows is installing", card.Markup, StringComparison.Ordinal));

        client.OnRead = () => throw (Exception)Activator.CreateInstance(failure, "The engine went away.")!;

        card.WaitForAssertion(() => Assert.Contains("did not say whether the NPU is set up: The engine went away.", card.Markup, StringComparison.Ordinal));
        Assert.Equal("Ask again", card.Find("button").TextContent);
        var asked = client.Reads;
        Thread.Sleep(50);
        Assert.Equal(asked, client.Reads);          // it does not go on asking an engine that is not answering
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void The_engine_page_shows_the_card_only_at_the_engines_own_machine(bool atTheMachine, bool shown)
    {
        Use(new NpuSetup(NpuSetupState.Offered));

        var page = Render<CascadingValue<HostContext>>(parameters => parameters
            .Add(value => value.Value, new HostContext(IsOnEngineMachine: atTheMachine))
            .AddChildContent<EnginePage>());

        page.WaitForAssertion(() => Assert.Contains("Connected", page.Markup, StringComparison.Ordinal));
        Assert.Equal(shown, page.FindAll(".ns-npu").Count == 1);
    }

    internal sealed class Npu(NpuSetup state, string backend) : FakeNeonSiftClient
    {
        public string Backend { get; set; } = backend;

        private int _accepts;
        private int _withdrawals;
        private int _reads;

        public NpuSetup State { get; set; } = state;

        public Func<NpuSetup>? OnAccept { get; set; }

        /// <summary>Set to make reading the state fail.</summary>
        public Func<NpuSetup>? OnRead { get; set; }

        public int Reads => Volatile.Read(ref _reads);

        public Func<NpuSetup>? OnWithdraw { get; set; }

        public int Accepts => Volatile.Read(ref _accepts);

        public int Withdrawals => Volatile.Read(ref _withdrawals);

        public override Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemInfo("1.2.3", "Windows 11", "Arm64", ".NET 11", true, Backend, ["jpeg"], DateTimeOffset.UtcNow));

        public override Task<NpuSetup> GetNpuSetupAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _reads);
            return Task.FromResult(OnRead?.Invoke() ?? State);
        }

        public override Task<NpuSetup> AcceptNpuLicenseAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _accepts);
            return Task.FromResult(State = OnAccept?.Invoke() ?? State);
        }

        public override Task<NpuSetup> WithdrawNpuLicenseAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _withdrawals);
            return Task.FromResult(State = OnWithdraw?.Invoke() ?? State);
        }
    }
}

/// <summary>The offer on the Photos page, the first time NeonSift is opened on a Snapdragon PC.</summary>
public sealed class NpuOfferTests : BunitContext
{
    private NpuSetupCardTests.Npu Use(string state)
    {
        var client = new NpuSetupCardTests.Npu(new NpuSetup(state), "cpu");
        Services.AddSingleton<INeonSiftClient>(client);
        return client;
    }

    private IRenderedComponent<NpuOffer> Offer(bool atTheMachine = true) =>
        Render<NpuOffer>(parameters => parameters.AddCascadingValue(new HostContext(IsOnEngineMachine: atTheMachine)));

    [Fact]
    public void A_snapdragon_pc_that_has_not_answered_is_offered_the_npu_and_led_to_where_the_license_is_said()
    {
        var client = Use(NpuSetupState.Offered);

        var offer = Offer();

        Assert.Contains("This computer has a Snapdragon NPU.", offer.Markup, StringComparison.Ordinal);
        Assert.Contains("Qualcomm's software, which Windows downloads", offer.Markup, StringComparison.Ordinal);
        Assert.Equal("engine#ns-npu-heading", offer.Find("a").GetAttribute("href"));
        Assert.Equal((0, 0), (client.Accepts, client.Withdrawals));      // showing it asks for nothing
    }

    [Theory]
    [InlineData(NpuSetupState.Unavailable)]
    [InlineData(NpuSetupState.Declined)]
    [InlineData(NpuSetupState.Installing)]
    [InlineData(NpuSetupState.Failed)]
    [InlineData(NpuSetupState.RestartNeeded)]
    [InlineData(NpuSetupState.Accepted)]
    public void Anyone_who_has_answered_or_cannot_have_it_is_not_asked(string state)
    {
        Use(state);

        Assert.Empty(Offer().Markup.Trim());
    }

    [Fact]
    public void Away_from_the_engines_machine_nothing_is_offered_and_the_engine_is_not_asked()
    {
        var client = Use(NpuSetupState.Offered);

        Assert.Empty(Offer(atTheMachine: false).Markup.Trim());
        Assert.Equal(0, client.Reads);
    }

    [Fact]
    public void Not_now_is_told_to_the_engine_so_it_is_not_offered_again_and_goes_away()
    {
        var client = Use(NpuSetupState.Offered);
        client.OnWithdraw = () => new NpuSetup(NpuSetupState.Declined);
        var offer = Offer();

        offer.Find("button").Click();

        offer.WaitForAssertion(() => Assert.Empty(offer.Markup.Trim()));
        Assert.Equal(1, client.Withdrawals);
        Assert.Equal(0, client.Accepts);
    }

    [Fact]
    public void An_engine_that_does_not_answer_offers_nothing()
    {
        var client = Use(NpuSetupState.Offered);
        client.OnRead = () => throw new HttpRequestException("No connection could be made.");

        Assert.Empty(Offer().Markup.Trim());
    }
}
