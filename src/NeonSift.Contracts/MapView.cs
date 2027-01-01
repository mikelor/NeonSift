using System.Text.Json.Serialization;

namespace NeonSift.Contracts;

/// <summary>
/// A stretch of the world, in degrees, its edges included. Where <paramref name="West"/> is
/// greater than <paramref name="East"/> it crosses the date line: 170 to -170 is 20 degrees wide.
/// The engine also takes edges beyond 180, as a map that was dragged around the world has them
/// (170 to 190), and one that is 360 degrees wide or wider is the whole way around. The north
/// and south edges of the map (<see cref="MaxLatitude"/>) reach to the poles.
/// <para>All four have to be given: one left out would be read as 0, which is another area and not none.</para>
/// </summary>
public sealed record MapArea(
    [property: JsonRequired] double West,
    [property: JsonRequired] double South,
    [property: JsonRequired] double East,
    [property: JsonRequired] double North)
{
    /// <summary>The farthest north, and the negative of it south, that a square map of the world reaches. What is beyond is shown at its edge.</summary>
    public const double MaxLatitude = 85.0511287798066;

    /// <summary>All of it.</summary>
    public static MapArea World { get; } = new(-180, -90, 180, 90);
}

/// <summary>What a map shows, and so what it needs groups for.</summary>
/// <param name="Area">The stretch of the world in view.</param>
/// <param name="Zoom">
/// The whole zoom at or below the one shown: groups are then never closer together on the screen than they
/// were made. 0 is the world in one tile of 256 by 256, and each zoom is twice as large.
/// </param>
/// <param name="Filter">Which photos to show, with the same meaning as when browsing.</param>
/// <param name="Photos">
/// Only these photos, best first: what a search found (<see cref="SearchResponse.Hits"/>). At most
/// <see cref="MaxPhotos"/>. Each group then says which of them it holds.
/// </param>
/// <param name="PerTile">How many groups fit side by side on one tile, 1 to <see cref="MaxPerTile"/>: fewer for larger markers.</param>
public sealed record MapView(
    [property: JsonRequired] MapArea Area, [property: JsonRequired] int Zoom, PhotoFilter? Filter = null, IReadOnlyList<long>? Photos = null, int PerTile = 3)
{
    public const int MaxZoom = 22;
    public const int MaxPerTile = 8;

    /// <summary>
    /// The most room for groups in one view, counted as <see cref="PerTile"/> by <see cref="PerTile"/> to
    /// a tile. More is refused and not cut short. A screen of 3840 by 2160 has 1,500 at three to a tile.
    /// </summary>
    public const int MaxCells = 20_000;

    /// <summary>As many as a search gives at most.</summary>
    public const int MaxPhotos = 500;
}

/// <summary>Photos close together at one zoom; one photo by itself is a group of one.</summary>
/// <param name="Id">
/// What the group is made of. As <see cref="PhotoFilter.Group"/>, beside the filter the map has, it gives
/// exactly the photos counted here. The same group has the same one while the map is moved.
/// </param>
/// <param name="Count">How many photos, a RAW and its JPEG as one.</param>
/// <param name="Latitude">Where to draw it.</param>
/// <param name="Longitude">
/// Where to draw it, from -180 to 180. A map that shows the date line, or the world more than once, draws it at every
/// whole turn of 360 that is in view.
/// </param>
/// <param name="Area">The smallest stretch that holds its photos, for a closer look. It can hold some of a neighbor's too, so it does not say which photos are in the group.</param>
/// <param name="Cover">The photo that stands for it (<see cref="AssetInfo.AssetId"/>): the newest, or the best match of a search.</param>
/// <param name="CoverKey">That photo's small picture, as <see cref="AssetInfo.ThumbnailKey"/>; null when it has none yet.</param>
/// <param name="Photos">Which of <see cref="MapView.Photos"/> are in it, in the order they were given; null when none were.</param>
public sealed record MapGroup(
    string Id, int Count, double Latitude, double Longitude, MapArea Area, long Cover, string? CoverKey, IReadOnlyList<long>? Photos = null);

/// <summary>The groups of one view of the map.</summary>
/// <param name="Groups">Those in the view and just outside its edges, the largest first.</param>
/// <param name="Placed">How many of the photos asked for have a position, in view or not.</param>
/// <param name="Unplaced">How many of them have none and so are on no map.</param>
public sealed record MapGroups(IReadOnlyList<MapGroup> Groups, int Placed, int Unplaced);
