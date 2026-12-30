using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class SearchHistoryTests
{
    private static SearchChange Typed(string text) => new(new SearchQuery(text), Typing: true);

    private static SearchChange Sent(string text) => new(new SearchQuery(text));

    [Fact]
    public void It_begins_with_all_photos_and_nowhere_to_go()
    {
        var history = new SearchHistory();
        Assert.Same(SearchQuery.None, history.Current);
        Assert.False(history.CanGoBack);
        Assert.False(history.CanGoForward);
        Assert.Null(history.Back());
        Assert.Null(history.Forward());
    }

    [Fact]
    public void One_stretch_of_typing_is_one_step()
    {
        var history = new SearchHistory();
        Assert.True(history.Show(Typed("d")));
        Assert.True(history.Show(Typed("do")));
        Assert.True(history.Show(Typed("dog")));
        Assert.Equal("dog", history.Current.Text);

        Assert.Same(SearchQuery.None, history.Back());         // not "do"
        Assert.False(history.CanGoBack);
        Assert.Equal("dog", history.Forward()!.Text);
    }

    [Fact]
    public void Enter_ends_the_stretch_so_what_is_typed_next_is_another_step()
    {
        var history = new SearchHistory();
        history.Show(Typed("dog"));
        Assert.False(history.Show(Sent("dog")));                // the same photos: nothing to show anew
        history.Show(Typed("dog on a beach"));

        Assert.Equal("dog", history.Back()!.Text);
        Assert.Same(SearchQuery.None, history.Back());
    }

    [Fact]
    public void A_search_after_going_back_drops_what_was_ahead()
    {
        var history = new SearchHistory();
        history.Show(Sent("dog"));
        history.Show(Sent("cat"));
        history.Back();
        history.Show(Sent("bird"));

        Assert.False(history.CanGoForward);
        Assert.Equal("dog", history.Back()!.Text);
        Assert.Equal("bird", history.Forward()!.Text);
    }

    [Fact]
    public void Typing_after_going_back_is_a_step_of_its_own()
    {
        var history = new SearchHistory();
        history.Show(Typed("dog"));
        history.Back();
        history.Forward();
        history.Show(Typed("dogs"));                            // Back and Forward ended the stretch

        Assert.Equal("dog", history.Back()!.Text);
    }

    [Fact]
    public void Filters_and_look_alikes_are_steps_and_a_photos_name_arriving_is_not()
    {
        var history = new SearchHistory();
        var jpeg = new PhotoFilter(FileTypes: ["image/jpeg"]);
        Assert.True(history.Show(new SearchChange(new SearchQuery(Filter: jpeg))));
        Assert.True(history.Show(new SearchChange(new SearchQuery(SimilarTo: new LikePhoto(7), Filter: jpeg))));
        Assert.False(history.Show(new SearchChange(new SearchQuery(SimilarTo: new LikePhoto(7, "a.jpg"), Filter: jpeg))));
        Assert.Equal("a.jpg", history.Current.SimilarTo!.FileName);

        Assert.Equal(jpeg, history.Back()!.Filter);
        Assert.Same(SearchQuery.None, history.Back());
    }

    [Fact]
    public void Typing_back_to_what_was_there_before_leaves_no_step()
    {
        var history = new SearchHistory();
        history.Show(Sent("dog"));
        history.Show(Typed("dogs"));
        history.Show(Typed("dog"));

        Assert.False(history.CanGoForward);
        Assert.Same(SearchQuery.None, history.Back());
    }

    [Fact]
    public void Only_so_many_steps_are_kept()
    {
        var history = new SearchHistory();
        for (var i = 0; i < SearchHistory.Most + 50; i++)
        {
            history.Show(Sent($"search {i}"));
        }

        var steps = 0;
        while (history.Back() is not null)
        {
            steps++;
        }

        Assert.Equal(SearchHistory.Most - 1, steps);
    }
}
