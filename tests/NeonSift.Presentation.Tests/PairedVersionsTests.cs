namespace NeonSift.Presentation.Tests;

/// <summary>
/// What the app on a paired device says about versions (F2.20, #212, design 6.5): it compares
/// its own with the one the paired computer gives it, and asks nobody else.
/// </summary>
public sealed class PairedVersionsTests
{
    private static readonly UpdateChoices s_untouched = new();

    [Fact]
    public void An_app_older_than_the_computer_is_the_one_to_replace()
    {
        var notice = PairedVersions.Notice("0.2.0", "0.3.0", s_untouched);

        Assert.NotNull(notice);
        Assert.True(notice.AppIsOlder);
        Assert.Equal("A newer version of this app goes with your computer.", notice.Headline);
        Assert.Contains("This app is version 0.2.0 and NeonSift on the computer is version 0.3.0.", notice.Detail, StringComparison.Ordinal);
        Assert.Equal("0.2.0 0.3.0", notice.Said);
    }

    [Fact]
    public void A_computer_older_than_the_app_is_the_one_to_update_and_the_app_is_not_asked_for()
    {
        var notice = PairedVersions.Notice("0.2.0", "0.1", s_untouched);

        Assert.NotNull(notice);
        Assert.False(notice.AppIsOlder);
        Assert.Equal("NeonSift on the computer is an older version.", notice.Headline);
        Assert.Contains("It is version 0.1.0 and this app is version 0.2.0. Update it there first", notice.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("replaced", notice.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.2.0", "0.2.0")]
    [InlineData("0.2.0", "v0.2")]                 // written differently, the same version
    [InlineData("0.2.0+abc", "0.2.0+def")]        // build details are not compared
    [InlineData("0.2.0", null)]
    [InlineData("0.2.0", "")]
    [InlineData("0.2.0", "not a version")]
    [InlineData(null, "0.3.0")]
    [InlineData("1.0.0.0", "0.3.0")]
    public void The_same_version_or_one_that_cannot_be_read_says_nothing(string? app, string? computer) =>
        Assert.Null(PairedVersions.Notice(app, computer, s_untouched));

    [Fact]
    public void A_version_being_tried_out_is_older_than_the_finished_one()
    {
        Assert.True(PairedVersions.Notice("0.3.0-rc.1", "0.3.0", s_untouched)!.AppIsOlder);
        Assert.False(PairedVersions.Notice("0.3.0", "0.3.0-rc.1", s_untouched)!.AppIsOlder);
    }

    [Fact]
    public void Turned_off_it_says_nothing_and_it_is_on_until_then()
    {
        Assert.True(PairedVersions.IsOn(s_untouched));
        Assert.True(PairedVersions.IsOn(new UpdateChoices(Enabled: true)));
        Assert.False(PairedVersions.IsOn(new UpdateChoices(Enabled: false)));

        Assert.Null(PairedVersions.Notice("0.2.0", "0.3.0", new UpdateChoices(Enabled: false)));
        Assert.NotNull(PairedVersions.Notice("0.2.0", "0.3.0", new UpdateChoices(Enabled: true)));
    }

    [Fact]
    public void Not_this_version_holds_for_those_two_versions_and_no_others()
    {
        var choices = new UpdateChoices(Skipped: PairedVersions.Notice("0.2.0", "0.3.0", s_untouched)!.Said);

        Assert.Null(PairedVersions.Notice("0.2.0", "0.3.0", choices));
        Assert.Null(PairedVersions.Notice("0.2", "v0.3.0", choices));
        Assert.NotNull(PairedVersions.Notice("0.2.0", "0.4.0", choices));

        // The app is replaced by one newer than the same computer: now the computer is the
        // one behind, which nobody turned down.
        var reversed = PairedVersions.Notice("0.4.0", "0.3.0", choices);
        Assert.NotNull(reversed);
        Assert.False(reversed.AppIsOlder);

        // The same for a computer that is behind: it is said again once the computer changes.
        var behind = new UpdateChoices(Skipped: PairedVersions.Notice("0.2.0", "0.1.0", s_untouched)!.Said);
        Assert.Null(PairedVersions.Notice("0.2.0", "0.1.0", behind));
        Assert.NotNull(PairedVersions.Notice("0.2.0", "0.1.5", behind));

        // A version alone, as the Windows app keeps it, is no answer here.
        Assert.NotNull(PairedVersions.Notice("0.2.0", "0.3.0", new UpdateChoices(Skipped: "0.3.0")));
    }

    [Fact]
    public void The_way_to_the_newer_app_is_the_guide_and_nothing_is_fetched()
    {
        Assert.Equal("https", PairedVersions.Guide.Scheme);
        Assert.Equal("github.com", PairedVersions.Guide.Host);
        Assert.StartsWith("/mikelor/NeonSift/", PairedVersions.Guide.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal("#the-phone-app-and-other-devices", PairedVersions.Guide.Fragment);
    }
}
