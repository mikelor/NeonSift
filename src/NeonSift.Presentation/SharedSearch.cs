namespace NeonSift.Presentation;

/// <summary>
/// The search Photos and the map share: they are two looks at one, so whichever is gone to takes up what was
/// searched for in the other. To show what is near a photo the map sets it aside; Photos then gets it back,
/// however many other screens were looked at on the way, unless something was searched for on the map meanwhile.
/// </summary>
public sealed class SharedSearch
{
    private SearchQuery? _aside;
    private SearchHistory? _map;        // the map's, when it was set aside
    private int _made;                  // how many searches it had then

    /// <summary>What the map takes up when it is gone to.</summary>
    public SearchQuery Current { get; private set; } = SearchQuery.None;

    public void LeftPhotos(SearchHistory photos)
    {
        ArgumentNullException.ThrowIfNull(photos);
        Current = photos.Current;
    }

    public void LeftMap(SearchHistory map)
    {
        ArgumentNullException.ThrowIfNull(map);
        Current = map.Current;
        var made = ReferenceEquals(map, _map) ? _made : 0;      // a map made anew, as the engine started again, has one of its own
        if (map.Made != made || !Current.IsSameAs(SearchQuery.None))
        {
            _aside = null;
        }
    }

    /// <summary>The map shows every photo around a place now, which is no search of the person's. Said once it does.</summary>
    public void SetAside(SearchHistory map)
    {
        ArgumentNullException.ThrowIfNull(map);
        _aside ??= Current;
        (_map, _made) = (map, map.Made);
    }

    /// <summary>What Photos takes up, now that it is gone to.</summary>
    public SearchQuery ToPhotos()
    {
        Current = _aside ?? Current;
        _aside = null;
        return Current;
    }
}
