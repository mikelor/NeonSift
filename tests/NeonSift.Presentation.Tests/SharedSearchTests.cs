namespace NeonSift.Presentation.Tests;

public sealed class SharedSearchTests
{
    private static readonly SearchQuery s_beach = new("beach");
    private static readonly SearchQuery s_snow = new("snow");

    private readonly SharedSearch _search = new();
    private readonly SearchHistory _photos = new();
    private readonly SearchHistory _map = new();

    [Fact]
    public void What_was_searched_for_in_one_is_taken_up_by_the_other()
    {
        _photos.Show(new SearchChange(s_beach));
        _search.LeftPhotos(_photos);
        Assert.Same(s_beach, _search.Current);

        _map.Show(new SearchChange(s_snow));
        _search.LeftMap(_map);
        Assert.Same(s_snow, _search.ToPhotos());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]     // Settings, say, and the map again
    [InlineData(3)]
    public void Photos_has_its_search_again_after_what_is_near_a_photo_whatever_was_looked_at_between(int others)
    {
        ShowNear();
        for (var i = 0; i < others; i++)
        {
            LeaveAndComeBack();
            Assert.Equal(SearchQuery.None, _map.Current);       // the map goes on showing every photo
        }

        _search.LeftMap(_map);
        Assert.Same(s_beach, _search.ToPhotos());
    }

    [Fact]
    public void It_is_given_back_once()
    {
        ShowNear();
        _search.LeftMap(_map);
        _search.ToPhotos();
        _photos.Show(new SearchChange(SearchQuery.None));
        _search.LeftPhotos(_photos);
        _search.LeftMap(_map);
        Assert.Equal(SearchQuery.None, _search.ToPhotos());
    }

    [Fact]
    public void Something_searched_for_on_the_map_takes_its_place()
    {
        ShowNear();
        _map.Show(new SearchChange(s_snow));
        LeaveAndComeBack();
        _search.LeftMap(_map);
        Assert.Same(s_snow, _search.ToPhotos());
    }

    [Fact]
    public void Also_when_the_map_was_then_cleared()
    {
        ShowNear();
        _map.Show(new SearchChange(s_snow));
        _map.Show(new SearchChange(SearchQuery.None));
        _search.LeftMap(_map);
        Assert.Equal(SearchQuery.None, _search.ToPhotos());
    }

    [Fact]
    public void Back_and_forward_on_the_map_search_for_nothing()
    {
        ShowNear();
        _map.Back();
        _map.Forward();
        _search.LeftMap(_map);
        Assert.Same(s_beach, _search.ToPhotos());
    }

    [Fact]
    public void Near_another_photo_from_an_album_keeps_the_one_set_aside_first()
    {
        ShowNear();
        LeaveAndComeBack();         // by way of an album, from a photo in it
        _search.SetAside(_map);
        _search.LeftMap(_map);
        Assert.Same(s_beach, _search.ToPhotos());
    }

    [Fact]
    public void A_map_made_anew_has_searched_for_nothing()
    {
        ShowNear();
        _search.LeftMap(_map);      // to Settings, where the engine started again
        _search.LeftMap(new SearchHistory());
        Assert.Same(s_beach, _search.ToPhotos());
    }

    // As the window does it: Photos is left, the map takes its search up, and then shows every photo.
    private void ShowNear()
    {
        _photos.Show(new SearchChange(s_beach));
        _search.LeftPhotos(_photos);
        _map.Show(new SearchChange(_search.Current));
        _map.Show(new SearchChange(SearchQuery.None));
        _search.SetAside(_map);
    }

    private void LeaveAndComeBack()
    {
        _search.LeftMap(_map);
        _map.Show(new SearchChange(_search.Current));
    }
}
