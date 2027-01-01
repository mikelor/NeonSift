using Bunit;
using NeonSift.Presentation;
using NeonSift.UI.Components;
using NeonSift.UI.Pages;
using NeonSift.UI.Services;

namespace NeonSift.UI.Tests;

/// <summary>
/// The app on a paired device says when it and the computer's NeonSift are different versions
/// (F2.20, #212): which of the two is behind, and never both. A browser is told nothing.
/// </summary>
public sealed class VersionNoticeTests : UiTestContext
{
    private readonly Memory _choices = new();

    private HostContext App(string version = "0.2.0") => new(IsOnEngineMachine: false, App: new PairedApp(version, _choices));

    private IRenderedComponent<VersionNotice> Notice(HostContext host) =>
        Render<VersionNotice>(parameters => parameters.AddCascadingValue(host));

    [Fact]
    public void An_older_app_is_told_and_shown_the_way_to_the_newer_one()
    {
        Library.Version = "0.3.0";

        var notice = Notice(App());

        notice.WaitForAssertion(() => Assert.Contains("A newer version of this app goes with your computer.", notice.Markup, StringComparison.Ordinal));
        Assert.Contains("This app is version 0.2.0 and NeonSift on the computer is version 0.3.0.", notice.Markup, StringComparison.Ordinal);

        // It leads to the guide, in the browser, and installs nothing: the one link is that.
        var link = Assert.Single(notice.FindAll("a"));
        Assert.Equal(PairedVersions.Guide.ToString(), link.GetAttribute("href"));
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Equal("How to get it", link.TextContent);
    }

    [Fact]
    public void An_older_computer_is_the_one_to_update_and_the_app_is_not_offered()
    {
        Library.Version = "0.1";

        var notice = Notice(App());

        notice.WaitForAssertion(() => Assert.Contains("NeonSift on the computer is an older version.", notice.Markup, StringComparison.Ordinal));
        Assert.Contains("Update it there first", notice.Markup, StringComparison.Ordinal);
        Assert.Empty(notice.FindAll("a"));
        Assert.DoesNotContain("newer version of this app", notice.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_version_says_nothing()
    {
        Library.Version = "0.2.0";

        var notice = Notice(App());

        notice.WaitForAssertion(() => Assert.Equal(1, Library.SystemAsked));
        Assert.Empty(notice.FindAll("aside"));
    }

    [Fact]
    public void Not_this_version_is_remembered_and_the_next_version_is_said_again()
    {
        Library.Version = "0.3.0";
        var notice = Notice(App());
        notice.WaitForElement("aside");

        notice.Find("button").Click();

        Assert.Empty(notice.FindAll("aside"));
        Assert.Equal("0.2.0 0.3.0", _choices.Kept.Skipped);

        Assert.Empty(Notice(App()).FindAll("aside"));

        Library.Version = "0.4.0";
        Notice(App()).WaitForElement("aside");

        // And so is the same computer once the app is the newer of the two.
        Library.Version = "0.3.0";
        var reversed = Notice(App("0.4.0"));
        reversed.WaitForElement("aside");
        Assert.Contains("NeonSift on the computer is an older version.", reversed.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void It_is_over_the_photos_in_the_app_and_putting_it_away_sends_the_keyboard_to_the_search_box()
    {
        Library.Version = "0.3.0";
        var focus = JSInterop.SetupVoid("Blazor._internal.domWrapper.focus", _ => true);

        var home = Render<Home>(parameters => parameters.AddCascadingValue(App()));
        home.WaitForElement(".ns-version-notice");

        home.Find(".ns-version-notice button").Click();

        home.WaitForAssertion(() => Assert.Empty(home.FindAll(".ns-version-notice")));
        home.WaitForAssertion(() => Assert.NotEmpty(focus.Invocations));
    }

    [Fact]
    public void A_choice_that_cannot_be_kept_still_takes_the_notice_away()
    {
        Library.Version = "0.3.0";
        _choices.Fails = true;
        var notice = Notice(App());
        notice.WaitForElement("aside");

        notice.Find("button").Click();

        Assert.Empty(notice.FindAll("aside"));
        Assert.Null(_choices.Kept.Skipped);
    }

    [Fact]
    public void Turned_off_it_says_nothing_and_does_not_ask_the_computer()
    {
        Library.Version = "0.3.0";
        _choices.Change(choices => choices with { Enabled = false });

        var notice = Notice(App());

        Assert.Empty(notice.FindAll("aside"));
        Assert.Equal(0, Library.SystemAsked);
    }

    [Fact]
    public void A_browser_and_the_engines_own_machine_are_told_nothing_and_ask_nothing()
    {
        Library.Version = "9.0.0";

        Assert.Empty(Notice(new HostContext(IsOnEngineMachine: false)).FindAll("aside"));
        Assert.Empty(Notice(new HostContext(IsOnEngineMachine: true)).FindAll("aside"));
        Assert.Empty(Render<VersionNotice>().FindAll("aside"));
        Assert.Equal(0, Library.SystemAsked);
    }

    [Fact]
    public void A_computer_that_does_not_answer_says_nothing()
    {
        Library.Version = null;

        var notice = Notice(App());

        notice.WaitForAssertion(() => Assert.Equal(1, Library.SystemAsked));
        Assert.Empty(notice.FindAll("aside"));
    }

    [Fact]
    public void The_switch_is_on_the_apps_About_screen_with_its_promise_and_turns_the_notice_off_and_on()
    {
        var page = Render<About>(parameters => parameters.AddCascadingValue(App()));

        var section = page.Find(".ns-about-versions");
        Assert.Contains(PairedVersions.Switch, section.TextContent, StringComparison.Ordinal);
        Assert.Contains("asks nothing of the internet", section.TextContent, StringComparison.Ordinal);

        // One switch, named by the heading in both states, so the name does not flip with the state.
        var button = section.QuerySelector("button")!;
        Assert.Equal("switch", button.GetAttribute("role"));
        Assert.Equal("ns-about-versions", button.GetAttribute("aria-labelledby"));
        Assert.Equal("true", button.GetAttribute("aria-checked"));
        Assert.Equal("On", button.TextContent);

        page.Find(".ns-about-versions button").Click();

        Assert.False(_choices.Kept.Enabled);
        section = page.Find(".ns-about-versions");
        Assert.Equal("false", section.QuerySelector("button")!.GetAttribute("aria-checked"));
        Assert.Equal("Off", section.QuerySelector("button")!.TextContent);
        Assert.Contains(PairedVersions.WhileOff, section.TextContent, StringComparison.Ordinal);

        page.Find(".ns-about-versions button").Click();

        Assert.True(_choices.Kept.Enabled);
        Assert.Equal("true", page.Find(".ns-about-versions button").GetAttribute("aria-checked"));
    }

    [Fact]
    public void A_switch_that_cannot_be_kept_says_so_and_stays_as_it_was()
    {
        _choices.Fails = true;
        var page = Render<About>(parameters => parameters.AddCascadingValue(App()));

        page.Find(".ns-about-versions button").Click();

        Assert.Equal("true", page.Find(".ns-about-versions button").GetAttribute("aria-checked"));
        Assert.Contains(PairedVersions.NotKept, page.Find(".ns-about-versions [role=alert]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_browser_has_no_such_switch()
    {
        var page = Render<About>(parameters => parameters.AddCascadingValue(new HostContext(IsOnEngineMachine: false)));

        Assert.Empty(page.FindAll(".ns-about-versions"));
    }

    private sealed class Memory : IUpdateStore
    {
        public UpdateChoices Kept { get; private set; } = new();

        public bool Fails { get; set; }

        public UpdateChoices Read() => Kept;

        public UpdateChoices Change(Func<UpdateChoices, UpdateChoices> change) =>
            Kept = Fails ? throw new IOException("The disk is full.") : change(Kept);
    }
}
