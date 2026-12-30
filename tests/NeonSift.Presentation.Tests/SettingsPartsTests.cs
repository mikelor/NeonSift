using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class SettingsPartsTests
{
    [Fact]
    public void Settings_opens_on_Folders_the_first_time()
    {
        Assert.Equal(SettingsPart.Folders, SettingsParts.OpensOn(null));
    }

    [Theory]
    [InlineData(SettingsPart.Devices)]
    [InlineData(SettingsPart.Engine)]
    [InlineData(SettingsPart.About)]
    public void Settings_made_anew_for_an_engine_that_started_again_opens_on_the_part_that_was_open(SettingsPart open) =>
        Assert.Equal(open, SettingsParts.OpensOn(open));

    [Fact]
    public void The_parts_are_in_the_order_the_list_shows_them() =>
        Assert.Equal([SettingsPart.Folders, SettingsPart.Devices, SettingsPart.Engine, SettingsPart.About], Enum.GetValues<SettingsPart>());

    [Fact]
    public void An_answer_about_an_offer_is_shown_when_nothing_happened_since_it_was_asked()
    {
        var turns = new OfferTurns();
        var ticket = turns.Begin();

        Assert.True(turns.MayShow(ticket, engineThen: 1, engineNow: 1, inSettings: false, closing: false));
    }

    [Fact]
    public void A_late_answer_never_brings_an_offer_back_after_it_was_asked_about_again()
    {
        // Asked as the engine started; the person went to Settings, started the download and
        // came back, which asks again. The first answer, slow to arrive, said "offered".
        var turns = new OfferTurns();
        var first = turns.Begin();
        var onTheWayBack = turns.Begin();

        Assert.False(turns.MayShow(first, 1, 1, inSettings: false, closing: false));
        Assert.True(turns.MayShow(onTheWayBack, 1, 1, inSettings: false, closing: false));
    }

    [Fact]
    public void An_answer_is_not_shown_for_another_engine_in_Settings_or_as_the_window_closes()
    {
        var turns = new OfferTurns();
        var ticket = turns.Begin();

        Assert.False(turns.MayShow(ticket, engineThen: 1, engineNow: 2, inSettings: false, closing: false));
        Assert.False(turns.MayShow(ticket, 1, 1, inSettings: true, closing: false));
        Assert.False(turns.MayShow(ticket, 1, 1, inSettings: false, closing: true));
    }
}
