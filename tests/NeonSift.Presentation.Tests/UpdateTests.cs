using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;

namespace NeonSift.Presentation.Tests;

/// <summary>
/// The update check's shared part (F2.20, #210, design 6.5): what a version is, what is read
/// from the releases feed, when a look is due, what is remembered, and the words. Nothing here
/// opens a network connection: the request is played.
/// </summary>
public sealed class UpdateTests : IDisposable
{
    private static readonly DateTimeOffset s_noon = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"neonsift-updates-{Guid.NewGuid():N}");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static string Answer(string tag, bool draft = false, bool prerelease = false, string? page = null) =>
        $$"""
        {
          "url": "https://api.github.com/repos/mikelor/NeonSift/releases/1",
          "html_url": "{{page ?? $"https://github.com/mikelor/NeonSift/releases/tag/{tag}"}}",
          "tag_name": "{{tag}}",
          "name": "NeonSift {{tag}}",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}},
          "body": "Notes that nobody reads here.",
          "assets": [{ "browser_download_url": "https://example.com/not-ours.msi" }]
        }
        """;

    [Theory]
    [InlineData("0.2.0", "v0.3", 1)]
    [InlineData("0.2.0", "v0.2.1", 1)]
    [InlineData("0.2.0", "v0.10", 1)]            // by number, not by letter
    [InlineData("0.2.0", "1.0", 1)]
    [InlineData("0.2.0", "v0.2", 0)]             // the same version, said shorter
    [InlineData("0.2.0", "V0.2.0", 0)]
    [InlineData("0.2.0", "0.2.0+build.7", 0)]
    [InlineData("0.2.0", "v0.1", -1)]
    [InlineData("0.2.0", "v0.1.9", -1)]
    [InlineData("0.2.0", "v0.2-rc1", -1)]        // before the version it leads to
    [InlineData("0.3.0-rc.1", "v0.3.0-rc.2", 1)] // pre-releases are in order among themselves
    [InlineData("0.3.0-rc.2", "v0.3.0-rc.10", 1)]
    [InlineData("0.3.0-rc.1", "v0.3", 1)]
    [InlineData("0.3.0-rc.1", "v0.3.0-rc.1+build.7", 0)]
    [InlineData("0.2.0", "1.99999999999", 1)]    // a large number is still a number
    public void A_release_is_newer_the_same_or_older_by_its_numbers(string mine, string theirs, int expected) =>
        Assert.Equal(expected, Math.Sign(ReleaseVersion.Parse(theirs)!.CompareTo(ReleaseVersion.Parse(mine))));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v")]
    [InlineData("v1.")]
    [InlineData("1..2")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.x")]
    [InlineData("-1.2")]
    [InlineData("1.2-")]
    [InlineData("1.2.3.4")]                       // Semantic Versioning has three numbers
    [InlineData("01.2.0")]                        // and no zeros in front of them
    [InlineData("1.2.0-rc..1")]
    [InlineData("１.２")]                          // digits, but not these
    public void What_is_not_a_version_is_none(string? text) => Assert.Null(ReleaseVersion.Parse(text));

    [Fact]
    public void A_version_says_itself_as_a_person_would_and_knows_a_pre_release()
    {
        Assert.Equal("0.2.0", ReleaseVersion.Parse("v0.2")!.ToString());
        Assert.Equal("1.0.0", ReleaseVersion.Parse("1")!.ToString());
        Assert.Equal("1.4.1", ReleaseVersion.Parse("v1.4.1")!.ToString());
        Assert.Equal("0.3.0-rc.1", ReleaseVersion.Parse("v0.3-rc.1+build.7")!.ToString());
        Assert.Equal(ReleaseVersion.Parse("v0.3-rc.1"), ReleaseVersion.Parse(ReleaseVersion.Parse("v0.3-rc.1")!.ToString()));
        Assert.True(ReleaseVersion.Parse("v0.3-beta.2")!.IsPreRelease);
        Assert.False(ReleaseVersion.Parse("v0.3")!.IsPreRelease);
        Assert.Equal(ReleaseVersion.Parse("0.2"), ReleaseVersion.Parse("v0.2.0"));
    }

    [Fact]
    public void The_feeds_answer_gives_the_version_and_the_releases_page_and_nothing_else()
    {
        var release = UpdateFeed.Read(Answer("v0.3"));

        Assert.NotNull(release);
        Assert.Equal(ReleaseVersion.Parse("0.3"), release.Version);
        Assert.Equal("https://github.com/mikelor/NeonSift/releases/tag/v0.3", release.Page.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"message":"API rate limit exceeded"}""")]
    [InlineData("""{"tag_name":"v0.3","html_url":"https://github.com/mikelor/NeonSift/releases/tag/v0.3"}""")]      // does not say it is no draft
    [InlineData("""{"tag_name":3,"draft":false,"prerelease":false,"html_url":"https://github.com/mikelor/NeonSift/releases/tag/v0.3"}""")]
    [InlineData("""{"tag_name":"\uD800","draft":false,"prerelease":false,"html_url":"https://github.com/mikelor/NeonSift/releases/tag/v0.3"}""")]   // half of a character pair
    [InlineData("""{"tag_name":"v0.3","draft":false,"prerelease":false,"html_url":"https://github.com/mikelor/NeonSift/releases/tag/v0.3\uD800"}""")]
    public void An_answer_that_is_not_a_release_names_none(string answer) => Assert.Null(UpdateFeed.Read(answer));

    [Fact]
    public void A_draft_a_pre_release_and_a_tag_that_is_no_version_are_not_offered()
    {
        Assert.Null(UpdateFeed.Read(Answer("v0.3", draft: true)));
        Assert.Null(UpdateFeed.Read(Answer("v0.3", prerelease: true)));
        Assert.Null(UpdateFeed.Read(Answer("v0.3-rc1")));
        Assert.Null(UpdateFeed.Read(Answer("nightly")));
    }

    [Theory]
    [InlineData("https://example.com/NeonSift/releases/tag/v0.3")]
    [InlineData("http://github.com/mikelor/NeonSift/releases/tag/v0.3")]
    [InlineData("https://github.com/someone-else/NeonSift/releases/tag/v0.3")]
    [InlineData("https://github.com/mikelor/NeonSift/releases/../../../evil/releases/tag/v0.3")]
    [InlineData("https://github.com/mikelor/NeonSift/releases@example.com/")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("not an address")]
    public void A_page_that_is_not_one_of_this_projects_releases_is_never_opened(string page) =>
        Assert.Null(UpdateFeed.Read(Answer("v0.3", page: page)));

    [Fact]
    public async Task The_request_goes_to_the_one_address_and_says_nothing_about_this_computer()
    {
        var handler = new Played(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer("v0.3")) });
        using var http = new HttpClient(handler);

        var answer = await UpdateFeed.FetchAsync(http, Token);

        Assert.NotNull(UpdateFeed.Read(answer));
        var request = Assert.Single(handler.Requests);
        Assert.Equal(("GET", "https://api.github.com/repos/mikelor/NeonSift/releases/latest"), request.Line);
        Assert.Equal(["Accept: application/vnd.github+json", "User-Agent: NeonSift"], request.Headers.Order());
        Assert.Null(request.Body);
    }

    [Fact]
    public async Task A_refusal_and_an_answer_too_large_to_be_a_release_are_failures()
    {
        using var refused = new HttpClient(new Played(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        await Assert.ThrowsAsync<HttpRequestException>(() => UpdateFeed.FetchAsync(refused, Token));

        using var huge = new HttpClient(new Played(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[2 * 1024 * 1024]) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateFeed.FetchAsync(huge, Token));
    }

    [Fact]
    public void A_look_is_due_only_when_the_person_said_yes_and_a_day_has_passed()
    {
        Assert.False(UpdateSchedule.IsDue(new(), s_noon));                                                  // not asked yet
        Assert.False(UpdateSchedule.IsDue(new(Enabled: false), s_noon));
        Assert.True(UpdateSchedule.IsDue(new(Enabled: true), s_noon));                                      // never looked
        Assert.False(UpdateSchedule.IsDue(new(Enabled: true, LastLook: s_noon.AddHours(-23)), s_noon));
        Assert.True(UpdateSchedule.IsDue(new(Enabled: true, LastLook: s_noon.AddHours(-24)), s_noon));
        Assert.True(UpdateSchedule.IsDue(new(Enabled: true, LastLook: s_noon.AddDays(3)), s_noon));         // the clock was set back
        Assert.False(UpdateSchedule.IsDue(new(Enabled: false, LastLook: s_noon.AddDays(-30)), s_noon));
    }

    [Fact]
    public void The_choices_are_kept_in_a_file_of_their_own_and_anything_unreadable_is_not_asked_yet()
    {
        var file = new UpdateSettingsFile(_folder);
        Assert.Equal(new UpdateChoices(), file.Read());         // no file, no folder

        var choices = new UpdateChoices(true, s_noon, "0.3");
        Assert.Equal(choices, file.Change(_ => choices));
        Assert.Equal(choices, file.Read());
        Assert.Equal([UpdateSettingsFile.FileName], Directory.GetFiles(_folder).Select(Path.GetFileName));

        file.Change(_ => new UpdateChoices(Enabled: false));
        Assert.Equal(new UpdateChoices(Enabled: false), file.Read());

        // A change is made to what the file says now, not to what was read some time ago.
        Assert.Equal(new UpdateChoices(Enabled: false, Skipped: "0.3.0"), file.Change(kept => kept with { Skipped = "0.3.0" }));

        foreach (var text in new[] { "", "not json", "[]", "{\"enabled\":\"yes\",\"lastLook\":\"soon\",\"skipped\":7}", "{\"enabled\":true" })
        {
            File.WriteAllText(file.Path, text);
            Assert.Equal(new UpdateChoices(), file.Read());
        }

        // Half of a character pair in a text: what can be read is kept, and the switch still works.
        File.WriteAllText(file.Path, "{\"enabled\":true,\"skipped\":\"\\uD800\"}");
        Assert.Equal(new UpdateChoices(Enabled: true), file.Read());
        Assert.Equal(new UpdateChoices(Enabled: false), file.Change(kept => kept with { Enabled = false }));
    }

    [Fact]
    public void A_file_that_may_not_be_written_is_one_kind_of_failure()
    {
        var file = new UpdateSettingsFile(_folder);
        file.Change(_ => new UpdateChoices(Enabled: true));
        File.SetAttributes(file.Path, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<IOException>(() => file.Change(kept => kept with { Enabled = false }));
            Assert.Equal(new UpdateChoices(Enabled: true), file.Read());
        }
        finally
        {
            File.SetAttributes(file.Path, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task A_switch_turned_off_while_a_look_is_under_way_stays_off()
    {
        var answer = new TaskCompletionSource<string>();
        var (checker, store, asked, clock) = Checker(_ => answer.Task);
        checker.SetEnabled(true);

        var look = checker.LookAsync(asked: false, Token);
        checker.SetEnabled(false);
        answer.SetResult(Answer("v0.3"));

        Assert.IsType<UpdateFinding.Off>(await look);
        Assert.False(store.Kept.Enabled);
        clock.Now += TimeSpan.FromDays(2);
        Assert.IsType<UpdateFinding.Off>(await checker.LookAsync(asked: false, Token));
        Assert.Equal(1, asked());
    }

    [Fact]
    public async Task A_version_skipped_while_a_look_is_under_way_stays_skipped()
    {
        var answer = new TaskCompletionSource<string>();
        var (checker, store, _, _) = Checker(_ => answer.Task);
        checker.SetEnabled(true);

        var look = checker.LookAsync(asked: false, Token);
        checker.Skip(ReleaseVersion.Parse("v0.3")!);
        answer.SetResult(Answer("v0.3"));

        Assert.True(Assert.IsType<UpdateFinding.Newer>(await look).Skipped);
        Assert.Equal("0.3.0", store.Kept.Skipped);
        Assert.NotNull(store.Kept.LastLook);
    }

    [Fact]
    public async Task With_the_switch_off_or_not_yet_answered_nothing_is_asked_of_anyone()
    {
        var (checker, store, asked, _) = Checker(Answer("v0.3"));

        Assert.IsType<UpdateFinding.Off>(await checker.LookAsync(asked: false, Token));
        Assert.IsType<UpdateFinding.Off>(await checker.LookAsync(asked: true, Token));       // "Look now" too

        checker.SetEnabled(false);
        Assert.IsType<UpdateFinding.Off>(await checker.LookAsync(asked: true, Token));
        Assert.Equal(0, asked());
        Assert.Null(store.Kept.LastLook);
    }

    [Fact]
    public async Task A_newer_release_is_found_once_a_day_and_whenever_the_person_asks()
    {
        var (checker, store, asked, clock) = Checker(Answer("v0.3"));
        checker.SetEnabled(true);

        var found = Assert.IsType<UpdateFinding.Newer>(await checker.LookAsync(asked: false, Token));
        Assert.Equal("0.3.0", found.Release.Version.ToString());
        Assert.False(found.Skipped);
        Assert.Equal(clock.Now, store.Kept.LastLook);

        clock.Now += TimeSpan.FromHours(5);
        Assert.IsType<UpdateFinding.NotDue>(await checker.LookAsync(asked: false, Token));
        Assert.Equal(1, asked());

        Assert.IsType<UpdateFinding.Newer>(await checker.LookAsync(asked: true, Token));
        Assert.Equal(2, asked());

        clock.Now += TimeSpan.FromDays(1);
        Assert.IsType<UpdateFinding.Newer>(await checker.LookAsync(asked: false, Token));
        Assert.Equal(3, asked());
    }

    [Theory]
    [InlineData("v0.2")]        // the same
    [InlineData("v0.2.0")]
    [InlineData("v0.1")]        // older: this build is ahead of the releases
    public async Task The_same_or_an_older_release_is_the_newest_there_is(string tag)
    {
        var (checker, store, _, clock) = Checker(Answer(tag));
        checker.SetEnabled(true);

        Assert.IsType<UpdateFinding.Newest>(await checker.LookAsync(asked: false, Token));
        Assert.Equal(clock.Now, store.Kept.LastLook);
    }

    [Fact]
    public async Task A_pre_release_or_a_draft_as_the_newest_is_an_answer_with_nothing_to_offer()
    {
        foreach (var answer in new[] { Answer("v0.3", prerelease: true), Answer("v0.3", draft: true), Answer("v0.3-rc1") })
        {
            var (checker, store, _, _) = Checker(answer);
            checker.SetEnabled(true);

            Assert.IsType<UpdateFinding.Newest>(await checker.LookAsync(asked: false, Token));
            Assert.NotNull(store.Kept.LastLook);
        }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"message":"API rate limit exceeded"}""")]
    [InlineData("""{"tag_name":"nightly","draft":false,"prerelease":false,"html_url":"https://github.com/mikelor/NeonSift/releases/tag/nightly"}""")]
    [InlineData("")]
    [InlineData("""{"tag_name":"\uD800","draft":true,"prerelease":false,"html_url":"https://github.com/mikelor/NeonSift/releases/tag/v0.3"}""")]
    public async Task Nonsense_for_an_answer_is_could_not_look_is_logged_and_does_not_count_as_a_look(string answer)
    {
        var (checker, store, asked, _) = Checker(answer);
        checker.SetEnabled(true);

        Assert.IsType<UpdateFinding.CouldNotLook>(await checker.LookAsync(asked: false, Token));
        Assert.Null(store.Kept.LastLook);
        Assert.Equal(1, Log.Warnings);

        // So the next start looks again, with no day to wait.
        Assert.IsType<UpdateFinding.CouldNotLook>(await checker.LookAsync(asked: false, Token));
        Assert.Equal(2, asked());
    }

    [Fact]
    public async Task No_answer_at_all_is_could_not_look_and_never_an_error()
    {
        Exception[] failures =
        [
            new HttpRequestException("No such host is known."),
            new HttpRequestException("rate limited", null, HttpStatusCode.Forbidden),
            new IOException("The connection was closed."),
            new InvalidDataException("too large"),
            new TaskCanceledException("The request timed out."),
        ];
        foreach (var failure in failures)
        {
            var (checker, store, _, _) = Checker(_ => throw failure);
            checker.SetEnabled(true);

            Assert.IsType<UpdateFinding.CouldNotLook>(await checker.LookAsync(asked: true, Token));
            Assert.Null(store.Kept.LastLook);
        }

        Assert.Equal(failures.Length, Log.Warnings);
    }

    [Fact]
    public async Task A_look_that_the_caller_cancels_is_canceled_and_not_a_failure()
    {
        using var stop = new CancellationTokenSource();
        var (checker, _, _, _) = Checker(async token =>
        {
            await stop.CancelAsync();
            token.ThrowIfCancellationRequested();
            return "";
        });
        checker.SetEnabled(true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checker.LookAsync(asked: true, stop.Token));
        Assert.Equal(0, Log.Warnings);
    }

    [Fact]
    public async Task A_version_the_person_skipped_is_not_mentioned_again_until_they_ask_or_a_newer_one_comes()
    {
        var answer = Answer("v0.3");
        var (checker, _, _, clock) = Checker(_ => Task.FromResult(answer));
        checker.SetEnabled(true);
        var found = Assert.IsType<UpdateFinding.Newer>(await checker.LookAsync(asked: false, Token));
        checker.Skip(found.Release.Version);

        clock.Now += TimeSpan.FromDays(1);
        var again = Assert.IsType<UpdateFinding.Newer>(await checker.LookAsync(asked: false, Token));
        Assert.True(again.Skipped);
        Assert.Null(UpdateText.For(again, "0.2.0", asked: false));
        Assert.NotNull(UpdateText.For(again, "0.2.0", asked: true));
        Assert.True(checker.Choices.Enabled);       // skipping changes nothing else

        answer = Answer("v0.3.1");
        clock.Now += TimeSpan.FromDays(1);
        var newer = Assert.IsType<UpdateFinding.Newer>(await checker.LookAsync(asked: false, Token));
        Assert.False(newer.Skipped);
    }

    [Fact]
    public async Task A_look_that_cannot_be_written_down_still_says_what_it_found()
    {
        var (checker, store, _, _) = Checker(Answer("v0.3"));
        checker.SetEnabled(true);
        store.Fails = true;

        Assert.IsType<UpdateFinding.Newer>(await checker.LookAsync(asked: false, Token));
        Assert.Equal(1, Log.Warnings);
    }

    [Fact]
    public async Task A_build_whose_own_version_is_not_one_asks_nobody()
    {
        var store = new Memory();
        var asked = 0;
        var checker = new UpdateChecker("dev", store, _ => { asked++; return Task.FromResult(Answer("v0.3")); }, new Clock(), Log);
        checker.SetEnabled(true);

        Assert.IsType<UpdateFinding.CouldNotLook>(await checker.LookAsync(asked: true, Token));
        Assert.Equal(0, asked);
    }

    [Fact]
    public void The_words_say_what_was_found_and_are_quiet_unless_asked()
    {
        var release = UpdateFeed.Read(Answer("v0.3"))!;

        var newer = UpdateText.For(new UpdateFinding.Newer(release, Skipped: false), "0.2.0", asked: false)!;
        Assert.Equal("NeonSift 0.3.0 is available", newer.Headline);
        Assert.StartsWith("You have version 0.2.0.", newer.Detail, StringComparison.Ordinal);
        Assert.Same(release, newer.Release);

        // Quiet by itself: only a newer version is worth interrupting for.
        Assert.Null(UpdateText.For(new UpdateFinding.Newest(), "0.2.0", asked: false));
        Assert.Null(UpdateText.For(new UpdateFinding.CouldNotLook(), "0.2.0", asked: false));
        Assert.Null(UpdateText.For(new UpdateFinding.NotDue(), "0.2.0", asked: false));
        Assert.Null(UpdateText.For(new UpdateFinding.Off(), "0.2.0", asked: false));

        Assert.Equal(new UpdateNotice("This is the newest version", "You have version 0.2.0.", null), UpdateText.For(new UpdateFinding.Newest(), "0.2.0", asked: true));
        var could = UpdateText.For(new UpdateFinding.CouldNotLook(), "0.2.0", asked: true)!;
        Assert.Equal("Could not look for a newer version", could.Headline);
        Assert.DoesNotContain("did not answer", could.Detail, StringComparison.Ordinal);     // a refusal is an answer too
        Assert.Equal("Looking for a newer version is turned off", UpdateText.For(new UpdateFinding.Off(), "0.2.0", asked: true)!.Headline);
    }

    [Fact]
    public void The_question_is_put_until_it_is_answered_and_waits_its_turn_and_look_now_is_there_only_with_the_switch_on()
    {
        Assert.True(UpdateScreen.Offers(new(), othersOffered: false));
        Assert.False(UpdateScreen.Offers(new(Enabled: false), othersOffered: false));
        Assert.False(UpdateScreen.Offers(new(Enabled: true), othersOffered: false));

        // One question at a time: it waits while the search model or the NPU is offered.
        Assert.False(UpdateScreen.Offers(new(), othersOffered: true));

        Assert.False(UpdateScreen.ShowsLookNow(new()));
        Assert.False(UpdateScreen.ShowsLookNow(new(Enabled: false)));
        Assert.True(UpdateScreen.ShowsLookNow(new(Enabled: true)));
    }

    [Fact]
    public void Over_the_photos_only_a_newer_version_is_said_and_not_one_turned_down_since()
    {
        var release = UpdateFeed.Read(Answer("v0.3"))!;
        var newer = new UpdateFinding.Newer(release, Skipped: false);
        var on = new UpdateChoices(Enabled: true);

        var notice = UpdateScreen.OverPhotos(newer, on, "0.2.0")!;
        Assert.Equal("NeonSift 0.3.0 is available", notice.Headline);
        Assert.Equal(release, notice.Release);

        Assert.Null(UpdateScreen.OverPhotos(newer, on with { Skipped = "v0.3" }, "0.2.0"));          // "Not this version", in Settings
        Assert.NotNull(UpdateScreen.OverPhotos(newer, on with { Skipped = "0.2.5" }, "0.2.0"));      // another version was
        Assert.Null(UpdateScreen.OverPhotos(newer, new(Enabled: false), "0.2.0"));                   // turned off since
        Assert.Null(UpdateScreen.OverPhotos(newer, new(), "0.2.0"));

        // What the look said of skipping is old; the choices as they are now decide.
        Assert.NotNull(UpdateScreen.OverPhotos(newer with { Skipped = true }, on, "0.2.0"));

        Assert.Null(UpdateScreen.OverPhotos(null, on, "0.2.0"));
        Assert.Null(UpdateScreen.OverPhotos(new UpdateFinding.Newest(), on, "0.2.0"));
        Assert.Null(UpdateScreen.OverPhotos(new UpdateFinding.CouldNotLook(), on, "0.2.0"));
        Assert.Null(UpdateScreen.OverPhotos(new UpdateFinding.NotDue(), on, "0.2.0"));
    }

    [Fact]
    public void Beside_the_switch_it_says_when_it_last_looked()
    {
        Assert.Equal("NeonSift has not looked yet.", UpdateText.LastLooked(new(), s_noon));
        Assert.Equal("NeonSift has not looked yet.", UpdateText.LastLooked(new(LastLook: s_noon.AddDays(1)), s_noon));
        Assert.Equal("Last looked less than an hour ago.", UpdateText.LastLooked(new(LastLook: s_noon.AddMinutes(-5)), s_noon));
        Assert.Equal("Last looked an hour ago.", UpdateText.LastLooked(new(LastLook: s_noon.AddMinutes(-90)), s_noon));
        Assert.Equal("Last looked 7 hours ago.", UpdateText.LastLooked(new(LastLook: s_noon.AddHours(-7)), s_noon));
        Assert.Equal("Last looked a day ago.", UpdateText.LastLooked(new(LastLook: s_noon.AddHours(-30)), s_noon));
        Assert.Equal("Last looked 12 days ago.", UpdateText.LastLooked(new(LastLook: s_noon.AddDays(-12)), s_noon));
    }

    private WarningLog Log { get; } = new();

    private (UpdateChecker Checker, Memory Store, Func<int> Asked, Clock Clock) Checker(string answer) => Checker(_ => Task.FromResult(answer));

    private (UpdateChecker Checker, Memory Store, Func<int> Asked, Clock Clock) Checker(Func<CancellationToken, Task<string>> fetch)
    {
        var store = new Memory();
        var clock = new Clock();
        var asked = 0;
        var checker = new UpdateChecker("0.2.0", store, token => { asked++; return fetch(token); }, clock, Log);
        return (checker, store, () => asked, clock);
    }

    private sealed class Memory : IUpdateStore
    {
        public UpdateChoices Kept { get; private set; } = new();

        public bool Fails { get; set; }

        public UpdateChoices Read() => Kept;

        public UpdateChoices Change(Func<UpdateChoices, UpdateChoices> change) =>
            Kept = Fails ? throw new IOException("The disk is full.") : change(Kept);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = s_noon;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class WarningLog : ILogger<UpdateChecker>
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings++;
            }
        }
    }

    /// <summary>A server that is not there: every request is answered here and written down.</summary>
    private sealed class Played(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<((string, string) Line, string[] Headers, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((
                (request.Method.Method, request.RequestUri!.AbsoluteUri),
                [.. request.Headers.Select(header => $"{header.Key}: {string.Join(", ", header.Value)}")],
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            return answer(request);
        }
    }
}
