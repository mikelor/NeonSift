using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class DuplicateListTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>An engine with so many groups, each of the size of its number.</summary>
    private sealed class Engine(int groups, int shortBy = 0) : FakeNeonSiftClient
    {
        public List<(int Skip, int Take)> Asked { get; } = [];

        public override Task<DuplicatePage> GetDuplicatesAsync(int skip = 0, int take = 50, CancellationToken cancellationToken = default)
        {
            Asked.Add((skip, take));
            var page = Enumerable.Range(skip, Math.Max(0, Math.Min(take, groups - skip) - shortBy)).Select(number => new DuplicateGroup(number, [])).ToArray();
            return Task.FromResult(new DuplicatePage(page, groups, skip, groups, groups * 10L));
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
}
