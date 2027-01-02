using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

/// <summary>When a search is offered again because more photos can be searched than when it was made (#281).</summary>
public sealed class SearchCatchUpTests
{
    private readonly SearchCatchUp _catchUp = new();

    private static SearchResponse Found(long searched, string? notDescribed = null, bool isBehind = false) =>
        new([], searched, 5, "model", NotDescribed: notDescribed, IsBehind: isBehind);

    private static Processing Run(int embedded) => new(0, 0, embedded, 1000, 50, "cpu");

    [Fact]
    public void A_search_made_halfway_through_a_first_read_is_offered_again_once_a_tenth_more_is_ready()
    {
        _catchUp.Answered(Found(5_000), Run(5_000));

        Assert.False(_catchUp.Take(Run(5_000)));
        Assert.False(_catchUp.Take(Run(5_499)));
        Assert.True(_catchUp.Take(Run(5_500)));
        Assert.True(_catchUp.IsOffered);
    }

    [Fact]
    public void It_is_said_once_and_stays_until_another_search_is_answered()
    {
        _catchUp.Answered(Found(0), Run(0));
        Assert.True(_catchUp.Take(Run(60)));
        Assert.False(_catchUp.Take(Run(90)));
        Assert.True(_catchUp.IsOffered);

        _catchUp.Answered(Found(90), Run(90));
        Assert.False(_catchUp.IsOffered);
        Assert.False(_catchUp.Take(Run(91)));
    }

    [Fact]
    public void When_the_reading_is_over_one_more_photo_is_enough()
    {
        _catchUp.Answered(Found(5_000), Run(5_000));

        Assert.False(_catchUp.Take(Run(5_001)));
        Assert.True(_catchUp.Take(new Idle(6_000, 6_000, 5_001)));
    }

    [Fact]
    public void The_end_of_a_run_that_was_not_heard_of_is_told_by_the_total()
    {
        _catchUp.Answered(Found(5_000), Run(5_000));

        Assert.True(_catchUp.Take(new Idle(6_000, 6_000, 5_040)));
    }

    [Fact]
    public void A_search_of_a_library_at_rest_is_not_offered_again_until_something_is_new()
    {
        // The index leaves out what it cannot read, so the two numbers need not be the same.
        _catchUp.Answered(Found(4_990), new Idle(5_000, 5_000, 5_000));

        Assert.False(_catchUp.Take(new Idle(5_000, 5_000, 5_000)));
        Assert.False(_catchUp.Take(Run(0)));
        Assert.False(_catchUp.Take(Run(3)));
        Assert.True(_catchUp.Take(new Idle(5_003, 5_003, 5_003)));
    }

    [Fact]
    public void An_answer_older_than_the_status_is_offered_again_at_once_because_nothing_more_may_be_said()
    {
        // A large library is searched as it was last read, which was before its last 300 photos were ready.
        Assert.True(_catchUp.Answered(Found(10_000, isBehind: true), new Idle(10_300, 10_300, 10_300)));
        Assert.True(_catchUp.IsOffered);

        // Searched again, all of it: nothing is left to offer, whatever is said next.
        Assert.False(_catchUp.Answered(Found(10_300), new Idle(10_300, 10_300, 10_300)));
        Assert.False(_catchUp.Take(new Idle(10_300, 10_300, 10_300)));
    }

    [Fact]
    public void A_run_that_ends_while_the_search_is_answered_offers_what_the_search_was_too_early_for()
    {
        _catchUp.Answered(Found(10_000, isBehind: true), Run(200));

        Assert.True(_catchUp.Take(new Idle(10_300, 10_300, 10_300)));
    }

    [Fact]
    public void Photos_that_can_never_be_searched_are_offered_once_at_most()
    {
        // Ten have no readable vector. Something else was written to the catalog, a tag say, so the answer may be behind.
        Assert.True(_catchUp.Answered(Found(4_990, isBehind: true), new Idle(5_000, 5_000, 5_000)));

        // That search waits for everything there is and is not behind, so the ten are not photos it missed.
        Assert.False(_catchUp.Answered(Found(4_990), new Idle(5_000, 5_000, 5_000)));
        Assert.False(_catchUp.Take(new Idle(5_000, 5_000, 5_000, Changes: 1)));
    }

    [Fact]
    public void A_search_that_already_found_what_the_status_says_later_is_not_offered_again()
    {
        Assert.False(_catchUp.Answered(Found(10_300), new Idle(10_000, 10_000, 10_000)));

        Assert.False(_catchUp.Take(new Idle(10_300, 10_300, 10_300)));
    }

    [Fact]
    public void Photos_taken_away_offer_nothing_and_those_that_come_after_them_do()
    {
        _catchUp.Answered(Found(5_000), new Idle(5_000, 5_000, 5_000));

        Assert.False(_catchUp.Take(new Idle(4_000, 4_000, 4_000)));
        Assert.True(_catchUp.Take(new Idle(4_001, 4_001, 4_001)));
    }

    [Fact]
    public void Another_run_counts_from_nothing_and_adds_to_the_one_before()
    {
        _catchUp.Answered(Found(100), Run(100));

        Assert.False(_catchUp.Take(Run(130)));
        Assert.False(_catchUp.Take(Run(10)));
        Assert.True(_catchUp.Take(Run(20)));
    }

    [Fact]
    public void Where_the_status_was_not_known_what_is_heard_first_is_where_it_starts()
    {
        _catchUp.Answered(Found(1_000), status: null);

        Assert.False(_catchUp.Take(Run(900)));
        Assert.True(_catchUp.Take(Run(1_000)));
    }

    [Fact]
    public void Work_that_is_held_offers_what_was_ready_before_it_was()
    {
        _catchUp.Answered(Found(1_000), Run(1_000));
        Assert.False(_catchUp.Take(new Paused("battery saver")));

        Assert.False(_catchUp.Take(Run(1_010)));
        Assert.True(_catchUp.Take(new Paused("battery saver")));
    }

    [Fact]
    public void Nothing_is_offered_where_no_pictures_were_searched_or_nothing_was()
    {
        Assert.False(_catchUp.Take(Run(5_000)));

        _catchUp.Answered(Found(0, notDescribed: "no model"), Run(0));
        Assert.False(_catchUp.Take(Run(5_000)));

        _catchUp.Answered(Found(0), Run(0));
        _catchUp.Answered(null, Run(0));
        Assert.False(_catchUp.Take(new Idle(9, 9, 9)));
    }
}
