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

    [Fact]
    public void A_machine_that_cannot_have_the_npu_is_shown_nothing()
    {
        Use(new NpuSetup(NpuSetupState.Unavailable, "The Hexagon NPU is only reachable from an ARM64 build."));

        Assert.Empty(Card().Markup.Trim());
    }

    [Fact]
    public void The_offer_says_whose_software_it_is_what_pressing_agrees_to_and_where_the_licence_is()
    {
        var client = Use(new NpuSetup(NpuSetupState.Offered));

        var card = Card();

        Assert.Contains("Qualcomm's", card.Markup, StringComparison.Ordinal);
        Assert.Contains("not open source", card.Markup, StringComparison.Ordinal);
        Assert.Contains("Windows downloads it from Microsoft", card.Markup, StringComparison.Ordinal);
        Assert.Contains("you agree to use it under that licence", card.Markup, StringComparison.Ordinal);
        Assert.Contains("LICENSE.pdf", card.Markup, StringComparison.Ordinal);       // where the text is, since it cannot be shown
        Assert.Equal([NpuSetupCard.QualcommSdk, NpuSetupCard.LicenceNotices], card.FindAll("a").Select(link => link.GetAttribute("href")));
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

    private sealed class Npu(NpuSetup state, string backend) : FakeNeonSiftClient
    {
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
            Task.FromResult(new SystemInfo("1.2.3", "Windows 11", "Arm64", ".NET 11", true, backend, ["jpeg"], DateTimeOffset.UtcNow));

        public override Task<NpuSetup> GetNpuSetupAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _reads);
            return Task.FromResult(OnRead?.Invoke() ?? State);
        }

        public override Task<NpuSetup> AcceptNpuLicenceAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _accepts);
            return Task.FromResult(State = OnAccept?.Invoke() ?? State);
        }

        public override Task<NpuSetup> WithdrawNpuLicenceAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _withdrawals);
            return Task.FromResult(State = OnWithdraw?.Invoke() ?? State);
        }
    }
}
