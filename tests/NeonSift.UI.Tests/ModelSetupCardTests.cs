using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI.Components;
using NeonSift.UI.Services;
using EnginePage = NeonSift.UI.Pages.Engine;

namespace NeonSift.UI.Tests;

/// <summary>Asking for the search model, and what the screen says before anything is downloaded (sprint 15).</summary>
public sealed class ModelSetupCardTests : BunitContext
{
    internal const long Bytes = 1_405_312_437;

    internal static ModelSetup A(string state, string? detail = null, double? progress = null) =>
        new(state, detail, progress, Bytes, "siglip2-base-patch16-224", "Apache-2.0");

    private Model Use(string state, string? detail = null)
    {
        var client = new Model(A(state, detail));
        Services.AddSingleton<INeonSiftClient>(client);
        return client;
    }

    private IRenderedComponent<ModelSetupCard> Card(FakeShell? shell = null) =>
        Render<ModelSetupCard>(parameters => parameters
            .Add(card => card.PollEvery, TimeSpan.FromMilliseconds(5))
            .AddCascadingValue(new HostContext(IsOnEngineMachine: true, Shell: shell)));

    [Theory]
    [InlineData(ModelSetupState.Installed)]
    [InlineData(ModelSetupState.Unavailable)]
    public void A_model_that_is_in_place_or_is_not_one_neonsift_downloads_shows_nothing(string state)
    {
        Use(state, "NeonSift does not know where to download it from.");

        Assert.Empty(Card().Markup.Trim());
    }

    [Fact]
    public void The_offer_says_whose_model_it_is_under_what_terms_how_big_and_where_it_comes_from()
    {
        var client = Use(ModelSetupState.Offered);

        var card = Card();

        Assert.Contains("not part of NeonSift", card.Markup, StringComparison.Ordinal);
        Assert.Contains($"{1.4:0.0} GB", card.Markup, StringComparison.Ordinal);
        Assert.Contains("made by Google", card.Markup, StringComparison.Ordinal);
        Assert.Contains("downloading it means using it under that licence", card.Markup, StringComparison.Ordinal);
        Assert.Contains("states no separate terms for its copy", card.Markup, StringComparison.Ordinal);
        Assert.Contains("Qualcomm's storage at Amazon", card.Markup, StringComparison.Ordinal);
        Assert.Contains("Hugging Face", card.Markup, StringComparison.Ordinal);
        Assert.Contains("see this computer's internet address", card.Markup, StringComparison.Ordinal);
        Assert.Contains("nothing about your photos", card.Markup, StringComparison.Ordinal);
        Assert.Equal(
            [ModelSetupCard.GoogleModel, ModelSetupCard.ApacheLicence, ModelSetupCard.QualcommModel],
            card.FindAll("a").Select(link => link.GetAttribute("href")));
        Assert.Equal("Download the search model", card.Find("button").TextContent);
        Assert.Equal(0, client.Downloads);      // reading the card downloads nothing
    }

    [Fact]
    public void Asking_follows_the_download_and_in_a_browser_ends_by_saying_to_open_neonsift_again()
    {
        var client = Use(ModelSetupState.Offered);
        client.OnDownload = () => A(ModelSetupState.Downloading, progress: 0.25);
        var card = Card();

        card.Find("button").Click();

        card.WaitForAssertion(() =>
        {
            Assert.Contains($"Downloading the search model: {0.25:P0}.", card.Markup, StringComparison.Ordinal);
            Assert.Equal("0.25", card.Find("progress").GetAttribute("value"));
        });
        Assert.Equal("Stop the download", card.Find("button").TextContent);

        client.State = A(ModelSetupState.RestartNeeded);

        card.WaitForAssertion(() => Assert.Contains("Close NeonSift and open it again", card.Markup, StringComparison.Ordinal));
        Assert.Equal(1, client.Downloads);
    }

    [Fact]
    public void In_the_app_asking_ends_with_the_engine_started_again_and_no_more_steps()
    {
        var client = Use(ModelSetupState.Offered);
        client.OnDownload = () => A(ModelSetupState.Downloading, progress: 0.25);
        var shell = new FakeShell { CanRestartEngine = true };
        shell.OnRestart = () => client.State = A(ModelSetupState.Installed);
        var card = Card(shell);

        card.Find("button").Click();
        card.WaitForAssertion(() => Assert.Contains("Downloading the search model", card.Markup, StringComparison.Ordinal));
        client.State = A(ModelSetupState.RestartNeeded);

        card.WaitForAssertion(() => Assert.Empty(card.Markup.Trim()));       // in place and in use: nothing left to say
        Assert.Equal(1, shell.Restarts);
    }

    [Fact]
    public void A_card_that_finds_the_model_fetched_earlier_asks_before_starting_the_engine_again()
    {
        var client = Use(ModelSetupState.RestartNeeded);
        var shell = new FakeShell { CanRestartEngine = true };
        shell.OnRestart = () => client.State = A(ModelSetupState.Installed);
        var card = Card(shell);

        Assert.Equal(0, shell.Restarts);

        card.FindAll("button").Single(button => button.TextContent == "Start using it").Click();

        card.WaitForAssertion(() => Assert.Equal(1, shell.Restarts));
    }

    [Fact]
    public void An_app_that_cannot_start_the_engine_again_says_why()
    {
        Use(ModelSetupState.RestartNeeded);
        var card = Card(new FakeShell { CanRestartEngine = true, RestartProblem = "The engine did not start again." });

        card.Find("button").Click();

        card.WaitForAssertion(() => Assert.Contains("The engine did not start again.", card.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void Stopping_a_download_goes_back_to_the_offer()
    {
        var client = Use(ModelSetupState.Downloading);
        client.OnDecline = () => A(ModelSetupState.Declined);
        var card = Card();

        card.Find("button").Click();

        card.WaitForAssertion(() => Assert.Equal("Download the search model", card.Find("button").TextContent));
        Assert.Equal(1, client.Declines);
    }

    [Fact]
    public async Task An_answer_still_on_its_way_from_before_a_stop_does_not_undo_the_download_started_after_it()
    {
        var client = Use(ModelSetupState.Downloading);
        var late = new TaskCompletionSource<ModelSetup>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnDecline = () => A(ModelSetupState.Declined);
        client.OnDownload = () => A(ModelSetupState.Downloading, progress: 0.5);
        var card = Card();
        client.OnReadAsync = () =>
        {
            asked.TrySetResult();
            return late.Task;
        };
        await asked.Task.WaitAsync(Xunit.TestContext.Current.CancellationToken);     // the first loop's question is out

        card.Find("button").Click();                                            // Stop the download
        card.WaitForAssertion(() => Assert.Equal("Download the search model", card.Find("button").TextContent));
        client.OnReadAsync = null;
        card.Find("button").Click();                                            // and start it again
        card.WaitForAssertion(() => Assert.Equal("Stop the download", card.Find("button").TextContent));

        late.SetResult(A(ModelSetupState.Declined));                            // the old answer arrives now
        await Task.Delay(50, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal("Stop the download", card.Find("button").TextContent);

        // And the download started second is still followed to its end.
        client.State = A(ModelSetupState.RestartNeeded);
        card.WaitForAssertion(() => Assert.Contains("Close NeonSift and open it again", card.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void A_failure_shows_what_went_wrong_and_offers_another_try()
    {
        var client = Use(ModelSetupState.Failed, "files.example answered 503 (Service Unavailable) and sent no file.");
        client.OnDownload = () => A(ModelSetupState.Downloading);
        var card = Card();

        Assert.Contains("The search model was not downloaded. files.example answered 503", card.Markup, StringComparison.Ordinal);

        card.FindAll("button").Single(button => button.TextContent == "Try again").Click();

        card.WaitForAssertion(() => Assert.Contains("Downloading the search model", card.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void Someone_sent_from_the_offer_is_taken_to_the_card()
    {
        Use(ModelSetupState.Offered);
        Services.GetRequiredService<NavigationManager>().NavigateTo("engine#ns-model-heading");

        var card = Card();

        card.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke());
    }

    [Fact]
    public void An_engine_that_refuses_is_said_in_its_own_words()
    {
        var client = Use(ModelSetupState.Offered);
        client.OnDownload = () => throw new NeonSiftApiException(new ApiError("local_only", "The search model can only be downloaded from the machine the engine runs on."));
        var card = Card();

        card.Find("button").Click();

        card.WaitForAssertion(() => Assert.Contains("can only be downloaded from the machine the engine runs on", card.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void An_engine_that_does_not_answer_at_first_is_said_and_can_be_asked_again()
    {
        var client = Use(ModelSetupState.Offered);
        client.OnRead = () => throw new HttpRequestException("No connection could be made.");
        var card = Card();

        Assert.Contains("did not say whether it has its search model: No connection could be made.", card.Markup, StringComparison.Ordinal);

        client.OnRead = null;
        card.Find("button").Click();

        card.WaitForAssertion(() => Assert.Equal("Download the search model", card.Find("button").TextContent));
    }

    [Fact]
    public void Losing_the_engine_during_a_download_leaves_the_reason_on_the_screen()
    {
        var client = Use(ModelSetupState.Downloading);
        var card = Card();

        client.OnRead = () => throw new HttpRequestException("The engine has stopped.");

        card.WaitForAssertion(() => Assert.Contains("The engine has stopped.", card.Markup, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void The_engine_page_shows_the_card_only_at_the_engines_own_machine(bool atTheMachine, bool shown)
    {
        Use(ModelSetupState.Offered);

        var page = Render<EnginePage>(parameters => parameters.AddCascadingValue(new HostContext(IsOnEngineMachine: atTheMachine)));

        page.WaitForAssertion(() => Assert.Equal(shown, page.FindAll("#ns-model-heading").Count == 1));
    }

    internal sealed class Model(ModelSetup state) : FakeNeonSiftClient
    {
        private int _downloads;
        private int _declines;
        private int _reads;

        public ModelSetup State { get; set; } = state;

        /// <summary>Set to make reading the state fail.</summary>
        public Func<ModelSetup>? OnRead { get; set; }

        /// <summary>Set to answer a read later, or never.</summary>
        public Func<Task<ModelSetup>>? OnReadAsync { get; set; }

        public Func<ModelSetup>? OnDownload { get; set; }

        public Func<ModelSetup>? OnDecline { get; set; }

        public int Reads => Volatile.Read(ref _reads);

        public int Downloads => Volatile.Read(ref _downloads);

        public int Declines => Volatile.Read(ref _declines);

        public override Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemInfo("1.2.3", "Windows 11", "Arm64", ".NET 11", true, "none", ["jpeg"], DateTimeOffset.UtcNow));

        public override Task<ModelSetup> GetModelSetupAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _reads);
            return OnReadAsync?.Invoke() ?? Task.FromResult(OnRead?.Invoke() ?? State);
        }

        public override Task<ModelSetup> DownloadModelAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _downloads);
            return Task.FromResult(State = OnDownload?.Invoke() ?? State);
        }

        public override Task<ModelSetup> DeclineModelAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _declines);
            return Task.FromResult(State = OnDecline?.Invoke() ?? State);
        }
    }
}

/// <summary>The offer on the Photos page, until the person has answered.</summary>
public sealed class ModelOfferTests : BunitContext
{
    private ModelSetupCardTests.Model Use(string state)
    {
        var client = new ModelSetupCardTests.Model(ModelSetupCardTests.A(state));
        Services.AddSingleton<INeonSiftClient>(client);
        return client;
    }

    private IRenderedComponent<ModelOffer> Offer(bool atTheMachine = true) =>
        Render<ModelOffer>(parameters => parameters.AddCascadingValue(new HostContext(IsOnEngineMachine: atTheMachine)));

    [Fact]
    public void An_engine_without_its_model_offers_it_with_its_size_and_leads_to_where_the_terms_are_said()
    {
        var client = Use(ModelSetupState.Offered);

        var offer = Offer();

        Assert.Contains("Search needs its model.", offer.Markup, StringComparison.Ordinal);
        Assert.Contains($"{1.4:0.0} GB", offer.Markup, StringComparison.Ordinal);
        Assert.Equal("engine#ns-model-heading", offer.Find("a").GetAttribute("href"));
        Assert.Equal((0, 0), (client.Downloads, client.Declines));      // showing it downloads nothing
    }

    [Theory]
    [InlineData(ModelSetupState.Unavailable)]
    [InlineData(ModelSetupState.Declined)]
    [InlineData(ModelSetupState.Downloading)]
    [InlineData(ModelSetupState.Failed)]
    [InlineData(ModelSetupState.RestartNeeded)]
    [InlineData(ModelSetupState.Installed)]
    public void Anyone_who_has_answered_or_has_the_model_is_not_asked(string state)
    {
        Use(state);

        Assert.Empty(Offer().Markup.Trim());
    }

    [Fact]
    public void Away_from_the_engines_machine_nothing_is_offered_and_the_engine_is_not_asked()
    {
        var client = Use(ModelSetupState.Offered);

        Assert.Empty(Offer(atTheMachine: false).Markup.Trim());
        Assert.Equal(0, client.Reads);
    }

    [Fact]
    public void Not_now_is_told_to_the_engine_so_it_is_not_offered_again_and_goes_away()
    {
        var client = Use(ModelSetupState.Offered);
        var offer = Offer();

        offer.Find("button").Click();

        offer.WaitForAssertion(() => Assert.Empty(offer.Markup.Trim()));
        Assert.Equal((0, 1), (client.Downloads, client.Declines));
    }

    [Fact]
    public void An_engine_that_does_not_answer_offers_nothing()
    {
        var client = Use(ModelSetupState.Offered);
        client.OnRead = () => throw new HttpRequestException("No connection could be made.");

        Assert.Empty(Offer().Markup.Trim());
    }
}
