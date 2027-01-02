using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>A place on the flat world: 0 to 1 from west to east and from north to south. X may run past either end, where the world repeats.</summary>
public readonly record struct MapPoint(double X, double Y)
{
    public static MapPoint From(double latitude, double longitude)
    {
        var sin = Math.Sin(Math.Clamp(latitude, -MapArea.MaxLatitude, MapArea.MaxLatitude) * Math.PI / 180);
        return new((longitude + 180) / 360, Math.Clamp(0.5 - (Math.Log((1 + sin) / (1 - sin)) / (4 * Math.PI)), 0, 1));
    }

    public double Latitude => Math.Atan(Math.Sinh(Math.PI * (1 - (2 * Y)))) * 180 / Math.PI;

    /// <summary>Not brought back into -180 to 180: a view across the date line runs from 170 to 190.</summary>
    public double Longitude => (X * 360) - 180;
}

/// <summary>One square picture of the map: at zoom 0 the whole world, and four times as many at each zoom after it.</summary>
public readonly record struct MapTile(int Zoom, int X, int Y)
{
    /// <summary>The one to ask for: the world repeats sideways, its pictures do not.</summary>
    public MapTile Wrapped => this with { X = ((X % (1 << Zoom)) + (1 << Zoom)) % (1 << Zoom) };
}

/// <summary>How much of the map something lies over at each edge, in the window's units: a photo behind it could not be seen or chosen.</summary>
public readonly record struct MapEdges(double Left, double Top, double Right, double Bottom);

/// <summary>The part of the world whose groups are asked for at once: what is in view and some way around it.</summary>
/// <param name="West">As <see cref="MapPoint.X"/>, and so are the others: it may run past either end of the world.</param>
public sealed record MapStretch(double West, double North, double East, double South, int Zoom)
{
    public MapArea Area => new(new MapPoint(West, 0).Longitude, new MapPoint(0, South).Latitude, new MapPoint(East, 0).Longitude, new MapPoint(0, North).Latitude);

    /// <summary>Whether it still has all that a view shows, so that nothing new has to be asked.</summary>
    public bool Holds(MapViewport view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return view.GroupZoom == Zoom && view.West >= West && view.East <= East && Math.Max(0, view.North) >= North && Math.Min(1, view.South) <= South;
    }
}

/// <summary>What part of the world a map shows, and how large. Every move gives a new one.</summary>
/// <param name="Width">In the window's own units, as is the height.</param>
public sealed record MapViewport(MapPoint Center, double Zoom, double Width, double Height)
{
    /// <summary>The side of a tile, in the window's own units, at a whole zoom.</summary>
    public const int TileSize = 256;

    /// <summary>Groups to a tile. Fewer than the map could hold as numbers: a photo as a marker takes this much.</summary>
    public const int PerTile = 3;

    /// <summary>The closest zoom there are pictures for (<see cref="MapSetup.MaxZoom"/>).</summary>
    public int MaxZoom { get; init; } = 19;

    /// <summary>
    /// The whole world, or as much of it as leaves no band above or below: where the map opens.
    /// Not on the photos, as the pictures asked for would then tell the map's server where those were taken.
    /// In a wide and low window it opens closer than it can go, so that the world, and every photo on it,
    /// is not there three times side by side; with at least two fifths of its height, which is where people are.
    /// </summary>
    public static MapViewport World(double width, double height)
    {
        var world = new MapViewport(MapPoint.From(20, 0), 0, width, height);
        if (world.IsEmpty)
        {
            return world;
        }

        var (across, down) = (Math.Floor(Math.Log2(width / TileSize)), Math.Floor(Math.Log2(height / TileSize / 0.4)));
        return (world with { Zoom = Math.Min(across, down) }).AtRest();
    }

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public double WorldSize => TileSize * Math.Pow(2, Zoom);

    public double West => Center.X - (Width / 2 / WorldSize);

    public double East => Center.X + (Width / 2 / WorldSize);

    public double North => Center.Y - (Height / 2 / WorldSize);

    public double South => Center.Y + (Height / 2 / WorldSize);

    /// <summary>The level whose pictures are drawn.</summary>
    public int Level => Math.Clamp((int)Math.Round(Zoom), 0, MaxZoom);

    /// <summary>The zoom groups are asked for: never closer together on the screen than they were made.</summary>
    public int GroupZoom => Math.Clamp((int)Math.Floor(Zoom + 1e-6), 0, MaxZoom);

    /// <summary>The smallest whole zoom at which the world fills the view from top to bottom.</summary>
    public int Farthest => IsEmpty ? 0 : Math.Clamp((int)Math.Ceiling(Math.Log2(Height / TileSize) - 1e-9), 0, MaxZoom);

    /// <summary>The same view at the whole zoom nearest to it. Only there are the pictures drawn at a size of their own, and their text sharp.</summary>
    public MapViewport AtRest(double? x = null, double? y = null) => ZoomedAt(x ?? Width / 2, y ?? Height / 2, RestOf(Zoom));

    public int RestOf(double zoom) => Math.Clamp((int)Math.Round(zoom), Farthest, MaxZoom);

    /// <summary>The same view with no empty band above or below the world.</summary>
    public MapViewport Held()
    {
        if (IsEmpty)
        {
            return this;
        }

        var zoom = Math.Clamp(Zoom, Math.Min(MaxZoom, Math.Max(0, Math.Log2(Height / TileSize))), MaxZoom);
        var half = Math.Min(0.5, Height / 2 / (TileSize * Math.Pow(2, zoom)));
        return this with { Zoom = zoom, Center = new(Center.X, Math.Clamp(Center.Y, half, 1 - half)) };
    }

    public (double X, double Y) ToScreen(MapPoint point) =>
        (((point.X - Center.X) * WorldSize) + (Width / 2), ((point.Y - Center.Y) * WorldSize) + (Height / 2));

    public MapPoint FromScreen(double x, double y) =>
        new(Center.X + ((x - (Width / 2)) / WorldSize), Center.Y + ((y - (Height / 2)) / WorldSize));

    /// <summary>What is in view, to ask for the photos in it.</summary>
    public MapArea Area => new(
        new MapPoint(West, 0).Longitude,
        South >= 1 ? -MapArea.MaxLatitude : new MapPoint(0, South).Latitude,
        new MapPoint(East, 0).Longitude,
        North <= 0 ? MapArea.MaxLatitude : new MapPoint(0, North).Latitude);

    /// <summary>
    /// Which copies of a place are in view, as whole turns around the world to add to its X: a
    /// wide window at a far zoom shows the world more than once, and a photo is in each of them.
    /// </summary>
    /// <param name="room">How far outside the view it still counts, in the window's units: part of its marker shows.</param>
    public IEnumerable<int> Turns(MapPoint point, double room)
    {
        var (_, y) = ToScreen(point);
        if (y < -room || y > Height + room)
        {
            yield break;
        }

        var around = room / WorldSize;
        for (var turn = (int)Math.Ceiling(West - around - point.X); turn <= East + around - point.X; turn++)
        {
            yield return turn;
        }
    }

    /// <summary>Moves what is shown by so much on the screen.</summary>
    public MapViewport Dragged(double dx, double dy) =>
        (this with { Center = new(Center.X - (dx / WorldSize), Center.Y - (dy / WorldSize)) }).Held();

    /// <summary>Whether a place, with so much around it to every side, is in view and clear of what lies over the edges.</summary>
    public bool Has(MapPoint point, double reach, MapEdges edges) => Has(point, reach, reach, edges);

    /// <param name="across">How much around it to the left and right.</param>
    /// <param name="down">And how much above and below.</param>
    public bool Has(MapPoint point, double across, double down, MapEdges edges)
    {
        const double near = 0.01;       // what a drag there loses in rounding
        var (x, y) = ToScreen(point);
        return x - across >= edges.Left - near && x + across <= Width - edges.Right + near && y - down >= edges.Top - near && y + down <= Height - edges.Bottom + near;
    }

    /// <summary>
    /// The same view, moved no farther than it takes for a place to be in view with so much around it. As near
    /// to that as it goes where there is not the room, or the world ends before: <see cref="Has"/> says.
    /// </summary>
    public MapViewport Brought(MapPoint point, double reach, MapEdges edges) => Brought(point, reach, reach, edges);

    /// <param name="across">How much around it to the left and right.</param>
    /// <param name="down">And how much above and below.</param>
    public MapViewport Brought(MapPoint point, double across, double down, MapEdges edges)
    {
        var (x, y) = ToScreen(point);
        return Dragged(Inside(x, across, edges.Left, Width - edges.Right) - x, Inside(y, down, edges.Top, Height - edges.Bottom) - y);

        static double Inside(double at, double reach, double from, double to) => to - from < 2 * reach ? (from + to) / 2 : Math.Clamp(at, from + reach, to - reach);
    }

    /// <summary>Zooms and keeps the place under a point of the screen where it is.</summary>
    public MapViewport ZoomedAt(double x, double y, double zoom)
    {
        var under = FromScreen(x, y);
        var next = (this with { Zoom = zoom }).Held();
        return (next with { Center = new(under.X - ((x - (Width / 2)) / next.WorldSize), under.Y - ((y - (Height / 2)) / next.WorldSize)) }).Held();
    }

    /// <summary>All of an area at a whole zoom, with room around it for the markers at its edges. An area that is one point is shown as close as there are pictures.</summary>
    public MapViewport Fitted(MapArea area, double room = 60)
    {
        ArgumentNullException.ThrowIfNull(area);
        var (northwest, southeast) = (MapPoint.From(area.North, area.West), MapPoint.From(area.South, area.East));
        var across = southeast.X - northwest.X;
        across = Math.Max(across < 0 ? across + 1 : across, 1e-12);        // across the date line its east edge is the smaller number
        var down = Math.Max(southeast.Y - northwest.Y, 1e-12);
        var zoom = Math.Min(Math.Log2(Math.Max(1, Width - (2 * room)) / TileSize / across), Math.Log2(Math.Max(1, Height - (2 * room)) / TileSize / down));
        var middle = northwest.X + (across / 2);
        middle += Math.Round(Center.X - middle);        // the copy of it nearest to what is shown
        return (this with { Center = new(middle, (northwest.Y + southeast.Y) / 2), Zoom = Math.Clamp(Math.Floor(zoom), Farthest, MaxZoom) }).Held();
    }

    /// <summary>The tiles of one level that cover the view, nearest the middle first.</summary>
    public List<MapTile> Tiles(int level, int around = 0)
    {
        var across = 1 << level;
        var (left, right) = ((int)Math.Floor(West * across) - around, (int)Math.Floor(East * across) + around);
        var (top, bottom) = (Math.Max(0, (int)Math.Floor(North * across) - around), Math.Min(across - 1, (int)Math.Floor(South * across) + around));
        List<MapTile> tiles = [];
        for (var y = top; y <= bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                tiles.Add(new(level, x, y));
            }
        }

        var (middleX, middleY) = ((Center.X * across) - 0.5, (Center.Y * across) - 0.5);
        tiles.Sort((a, b) => Far(a).CompareTo(Far(b)));
        return tiles;

        double Far(MapTile tile) => ((tile.X - middleX) * (tile.X - middleX)) + ((tile.Y - middleY) * (tile.Y - middleY));
    }

    /// <summary>
    /// What to ask the groups of: the view and half as much again on each side, so that a drag
    /// does not wait for them. Less on a screen so large that the engine would refuse it (<see cref="MapView.MaxCells"/>).
    /// </summary>
    public MapStretch Stretch()
    {
        var scale = (double)((long)PerTile << GroupZoom);
        var margin = 0.5;
        while (margin > 0.01 && (((East - West) * (1 + (2 * margin)) * scale) + 4) * (((South - North) * (1 + (2 * margin)) * scale) + 4) > MapView.MaxCells)
        {
            margin /= 2;
        }

        var (w, h) = ((East - West) * margin, (South - North) * margin);
        return new(West - w, Math.Max(0, North - h), East + w, Math.Min(1, South + h), GroupZoom);
    }
}
