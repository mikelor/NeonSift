using NeonSift.Benchmarks;

namespace NeonSift.Engine.Tests;

/// <summary>The arithmetic of the search quality figures in design 5.2, on numbers worked out by hand.</summary>
public sealed class RecallFiguresTests
{
    private static readonly (long Photo, float Score)[] s_results = [(4, 0.20f), (2, 0.10f), (5, 0.05f), (1, 0.04f), (3, 0.01f)];

    [Fact]
    public void A_search_for_one_photo_says_where_it_came_and_how_many_are_kept()
    {
        Assert.Equal(new RecallFigures.Search(1, 0.20f, 3), RecallFigures.ForOne(s_results, 4, 0.05f));
        Assert.Equal(new RecallFigures.Search(4, 0.04f, 3), RecallFigures.ForOne(s_results, 1, 0.05f));     // a score equal to the lowest is kept
        Assert.Throws<ArgumentException>(() => RecallFigures.ForOne(s_results, 9, 0.05f));
    }

    [Fact]
    public void Recall_counts_the_photo_within_the_depth_and_above_the_lowest_score()
    {
        RecallFigures.Search[] searches = [new(1, 0.2f, 0), new(10, 0.1f, 0), new(11, 0.1f, 0), new(2, 0.04f, 0)];

        Assert.Equal(0.25, RecallFigures.Recall(searches, 1));
        Assert.Equal(0.75, RecallFigures.Recall(searches, 10));
        Assert.Equal(1.0, RecallFigures.Recall(searches, 120));
        Assert.Equal(0.5, RecallFigures.Recall(searches, 10, 0.05f));
    }

    [Fact]
    public void A_description_of_several_photos_is_judged_by_what_is_kept_and_what_of_it_is_right()
    {
        var right = new HashSet<long> { 2, 3, 4 };

        Assert.Equal(new RecallFigures.Cut(2.0 / 3, 2.0 / 3, 3), RecallFigures.At(s_results, right, 0.05f));
        Assert.Equal(new RecallFigures.Cut(1, 0.6, 5), RecallFigures.At(s_results, right, 0f));
        Assert.Equal(new RecallFigures.Cut(0, 0, 0), RecallFigures.At(s_results, right, 0.5f));

        Assert.Equal(1.0, RecallFigures.FirstOnes(s_results, right, 2));            // two places, both right
        Assert.Equal(2.0 / 3, RecallFigures.FirstOnes(s_results, right, 4));        // three could be there
    }

    [Fact]
    public void A_percentile_is_taken_in_order_whatever_order_the_values_come_in()
    {
        Assert.Equal((1, 3, 5), (RecallFigures.Percentile([5, 1, 4, 2, 3], 0), RecallFigures.Percentile([5, 1, 4, 2, 3], 0.5), RecallFigures.Percentile([5, 1, 4, 2, 3], 1)));
    }
}
