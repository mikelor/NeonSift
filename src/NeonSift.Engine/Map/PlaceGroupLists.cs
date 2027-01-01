using NeonSift.Contracts;
using NeonSift.Engine.Api;
using NeonSift.Engine.Data;
using NeonSift.Engine.Media;

namespace NeonSift.Engine.Map;

/// <summary>
/// The groups of the views that are asked for. Grouping is for the whole world at once
/// (<see cref="PlaceGroups"/>), and a map that is dragged asks for view after view of the same
/// groups, so the last few are kept until the catalog is written to.
/// </summary>
internal sealed class PlaceGroupLists(CatalogDatabase database, FilteredLists filtered, PhotoPlaces places)
{
    /// <summary>
    /// The most cells in one view. A screen of 3840 by 2160 has 1,500 of them at three to a tile. Without
    /// a limit, the world at the closest zoom would be an answer with a group for nearly every photo.
    /// </summary>
    internal const int MaxCells = MapView.MaxCells;

    /// <summary>One for each of two maps open at once. In the worst case, where no two photos are near each other, 100,000 photos are some 10 MB each.</summary>
    internal const int Kept = 2;

    private readonly Lock _gate = new();
    private readonly LinkedList<(PhotoFilter Filter, long Scale, long Version, PlaceGroups Groups)> _lists = [];

    /// <summary>The groups of a view, or why it cannot be shown, as a sentence for a person.</summary>
    public (MapGroups? Answer, string? Problem) Get(MapView view)
    {
        if (view.Area is null || view.Zoom is < 0 or > MapView.MaxZoom || view.PerTile is < 1 or > MapView.MaxPerTile || view.Photos?.Count > MapView.MaxPhotos)
        {
            return (null, "That is no view of the map.");
        }

        var filter = PhotoFilterRules.Normalize(view.Filter ?? PhotoFilter.None);
        if (PhotoFilterRules.Problem(view.Area) is { } wrong)
        {
            return (null, wrong);
        }

        if (PhotoFilterRules.Problem(filter) is { } problem)
        {
            return (null, problem);
        }

        var area = PhotoFilterRules.Normalize(view.Area);
        var scale = (long)view.PerTile << view.Zoom;
        if (PlaceGroups.CellsIn(area, scale) > MaxCells)
        {
            return (null, "That is more of the world than fits on a screen at this zoom.");
        }

        return (database.Read(connection =>
        {
            var groups = view.Photos is { } photos ? Found(connection, filter, photos, scale) : Library(connection, filter, scale);
            var seen = groups.In(area);
            var covers = AssetStore.GetListings(connection, [.. seen.Select(group => group.Cover)]);
            return new MapGroups(
                [.. seen.Select(group => new MapGroup(
                    group.Id(scale), group.Count, Place.LatitudeOf(group.Y), Place.LongitudeOf(group.X), group.Area, group.Cover,
                    covers.TryGetValue(group.Cover, out var cover) ? AssetEndpoints.PictureKey(cover, ThumbnailSize.Grid) : null, group.Photos))],
                groups.Placed, groups.Unplaced);
        }), null);
    }

    // What a search found: few, in an order of its own, and another search has others. Not kept.
    private PlaceGroups Found(Microsoft.Data.Sqlite.SqliteConnection connection, PhotoFilter filter, IReadOnlyList<long> photos, long scale)
    {
        // A photo that has gone since, or that the filter keeps out, is no photo of the map and is not missing from it either.
        var there = photos.ToHashSet();
        there.IntersectWith(filtered.All(connection, filter));
        return new PlaceGroups(places.Get(connection), [.. photos.Distinct().Where(there.Contains)], scale, withPhotos: true);
    }

    private PlaceGroups Library(Microsoft.Data.Sqlite.SqliteConnection connection, PhotoFilter filter, long scale)
    {
        // Read before the photos, as in FilteredLists.
        var version = database.WriteVersion;
        lock (_gate)
        {
            for (var node = _lists.First; node is not null; node = node.Next)
            {
                if (node.Value.Version == version && node.Value.Scale == scale && node.Value.Filter == filter)
                {
                    _lists.Remove(node);
                    _lists.AddFirst(node);
                    return node.Value.Groups;
                }
            }
        }

        var made = new PlaceGroups(places.Get(connection), filtered.All(connection, filter), scale);
        lock (_gate)
        {
            _lists.AddFirst((filter, scale, version, made));
            if (_lists.Count > Kept)
            {
                _lists.RemoveLast();
            }
        }

        return made;
    }
}
