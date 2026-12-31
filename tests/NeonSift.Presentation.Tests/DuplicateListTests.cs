using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class DuplicateListTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// An engine with so many groups, each of the size of its number. Like the real one it gives
    /// no more than <see cref="DuplicatePage.MaxGroups"/> to a page and no fewer than one.
    /// </summary>
    private sealed class Engine(int groups, int shortBy = 0) : FakeNeonSiftClient
    {
        public List<(int Skip, int Take)> Asked { get; } = [];

        /// <summary>Groups that came since, each larger than any before: they are listed first.</summary>
        public int Newer { get; set; }

        public override Task<DuplicatePage> GetDuplicatesAsync(int skip = 0, int take = 50, CancellationToken cancellationToken = default)
        {
            Asked.Add((skip, take));
            take = Math.Clamp(take, 1, DuplicatePage.MaxGroups);
            var all = groups + Newer;
            var page = Enumerable.Range(skip, Math.Max(0, Math.Min(take, all - skip) - shortBy))
                .Select(place => new DuplicateGroup(place < Newer ? 1000 + place : place - Newer, [])).ToArray();
            return Task.FromResult(new DuplicatePage(page, all, skip, all, all * 10L, Revision: $"r{Newer}"));
        }
    }

    [Fact]
    public async Task Pages_are_fetched_one_after_another_until_every_group_is_there()
    {
        var engine = new Engine(groups: 5);
        var list = new DuplicateList(engine, pageSize: 2);
        Assert.True(list.HasMore);
        Assert.Null(list.Totals);

        Assert.Equal([0L, 1L], (await list.MoreAsync(Token)).Select(group => group.FileSizeBytes));
        Assert.True(list.HasMore);
        Assert.Equal([2L, 3L], (await list.MoreAsync(Token)).Select(group => group.FileSizeBytes));
        Assert.Equal([4L], (await list.MoreAsync(Token)).Select(group => group.FileSizeBytes));

        Assert.False(list.HasMore);
        Assert.Equal([0L, 1L, 2L, 3L, 4L], list.Groups.Select(group => group.FileSizeBytes));
        Assert.Equal(5, list.Totals!.TotalGroups);
        Assert.Empty(await list.MoreAsync(Token));
        Assert.Equal([(0, 2), (2, 2), (4, 2)], engine.Asked);       // and nothing asked once all are there
    }

    [Fact]
    public async Task A_page_that_comes_back_short_does_not_make_the_next_one_overlap()
    {
        // A group lost a file between the engine's two readings, and is left out of its page.
        var engine = new Engine(groups: 6, shortBy: 1);
        var list = new DuplicateList(engine, pageSize: 3);

        await list.MoreAsync(Token);
        await list.MoreAsync(Token);

        Assert.Equal([(0, 3), (3, 3)], engine.Asked);
        Assert.Equal([0L, 1L, 3L, 4L], list.Groups.Select(group => group.FileSizeBytes));
        Assert.False(list.HasMore);
    }

    [Fact]
    public async Task No_groups_is_one_question_and_then_no_more()
    {
        var engine = new Engine(groups: 0);
        var list = new DuplicateList(engine);

        Assert.Empty(await list.MoreAsync(Token));
        Assert.False(list.HasMore);
        Assert.Equal(0, list.Totals!.TotalGroups);
        Assert.Single(engine.Asked);
    }

    [Fact]
    public async Task An_empty_page_is_the_end_even_when_the_total_says_there_is_more()
    {
        // Every group on the page lost its copies meanwhile: asking again would never end.
        var engine = new Engine(groups: 4, shortBy: 10);
        var list = new DuplicateList(engine, pageSize: 2);

        Assert.Empty(await list.MoreAsync(Token));
        Assert.False(list.HasMore);
    }

    [Fact]
    public async Task A_page_of_a_list_that_changed_since_the_first_is_not_added_and_the_list_says_so()
    {
        // 51 groups, 50 fetched, then a new largest group: offset 50 now holds the group listed last.
        var engine = new Engine(groups: 51);
        using var list = new DuplicateList(engine);
        await list.MoreAsync(Token);
        Assert.False(list.Changed);

        engine.Newer = 1;
        Assert.Empty(await list.MoreAsync(Token));

        Assert.True(list.Changed);
        Assert.False(list.HasMore);
        Assert.Equal(50, list.Groups.Count);
        Assert.Equal(50, list.Groups.Select(group => group.FileSizeBytes).Distinct().Count());      // no group twice
        Assert.Equal(51, list.Totals!.TotalGroups);         // the totals of what is listed, not of the list it has become

        Assert.Empty(await list.MoreAsync(Token));
        Assert.Equal(2, engine.Asked.Count);                // and it does not go on asking
    }

    [Theory]
    [InlineData(250, DuplicatePage.MaxGroups)]      // more than the engine gives to a page
    [InlineData(int.MaxValue, DuplicatePage.MaxGroups)]
    [InlineData(0, 1)]                              // none, which would ask for the same place forever
    [InlineData(-5, 1)]
    public async Task A_page_size_the_engine_would_not_keep_to_is_held_to_what_it_gives(int pageSize, int asked)
    {
        var engine = new Engine(groups: 250);
        using var list = new DuplicateList(engine, pageSize);

        for (var pages = 0; list.HasMore; pages++)
        {
            Assert.True(pages < 300, "The list went on asking.");
            await list.MoreAsync(Token);
        }

        Assert.All(engine.Asked, page => Assert.Equal(asked, page.Take));
        Assert.Equal(Enumerable.Range(0, 250).Select(number => (long)number), list.Groups.Select(group => group.FileSizeBytes));     // every group, once
    }

    [Fact]
    public async Task What_is_fetched_for_the_groups_listed_outlives_the_next_page_and_ends_with_the_list()
    {
        using var window = new CancellationTokenSource();
        var list = new DuplicateList(new Engine(groups: 5), pageSize: 2, window.Token);
        await list.MoreAsync(Token);
        var pictures = list.Lifetime;

        // A first page's picture that is slow is still wanted when the second page is asked for.
        using var nextPage = new CancellationTokenSource();
        await list.MoreAsync(nextPage.Token);
        await nextPage.CancelAsync();
        Assert.False(pictures.IsCancellationRequested);

        list.Dispose();
        Assert.True(pictures.IsCancellationRequested);
        Assert.True(list.Lifetime.IsCancellationRequested);     // and asking for it afterwards does not throw

        var closing = new DuplicateList(new Engine(groups: 1), alsoEndedBy: window.Token);
        await window.CancelAsync();
        Assert.True(closing.Lifetime.IsCancellationRequested);
        closing.Dispose();
    }
}
