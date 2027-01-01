namespace MapSpike;

/// <summary>A place on the flat world: 0 to 1 from west to east and from north to south. X may run past either end, where the world repeats.</summary>
public readonly record struct WorldPoint(double X, double Y)
{
    public static WorldPoint From(double latitude, double longitude)
    {
        var sin = Math.Sin(Math.Clamp(latitude, -85.05112878, 85.05112878) * Math.PI / 180);
        return new((longitude + 180) / 360, 0.5 - Math.Log((1 + sin) / (1 - sin)) / (4 * Math.PI));
    }

    public double Latitude => Math.Atan(Math.Sinh(Math.PI * (1 - 2 * Y))) * 180 / Math.PI;

    /// <summary>Not brought back into -180 to 180: a view across the date line runs from 170 to 190.</summary>
    public double Longitude => X * 360 - 180;
}

public readonly record struct TileKey(int Zoom, int X, int Y)
{
    /// <summary>The tile to ask for: the world repeats sideways, the tiles do not.</summary>
    public TileKey Wrapped => this with { X = (X % (1 << Zoom) + (1 << Zoom)) % (1 << Zoom) };
}

/// <summary>What part of the world is looked at, and how large. Every move gives a new one.</summary>
public sealed record Viewport(WorldPoint Center, double Zoom, double Width, double Height)
{
    public const int TileSize = 256;
    public const double MaxZoom = 19;

    public double WorldSize => TileSize * Math.Pow(2, Zoom);

    public double West => Center.X - Width / 2 / WorldSize;

    public double East => Center.X + Width / 2 / WorldSize;

    public double North => Center.Y - Height / 2 / WorldSize;

    public double South => Center.Y + Height / 2 / WorldSize;

    /// <summary>The same view with no empty band above or below the world.</summary>
    public Viewport Held()
    {
        if (Width <= 0 || Height <= 0)
        {
            return this;
        }

        var zoom = Math.Clamp(Zoom, Math.Max(0, Math.Log2(Height / TileSize)), MaxZoom);
        var half = Math.Min(0.5, Height / 2 / (TileSize * Math.Pow(2, zoom)));
        return this with { Zoom = zoom, Center = new(Center.X, Math.Clamp(Center.Y, half, 1 - half)) };
    }

    public (double X, double Y) ToScreen(WorldPoint point) =>
        ((point.X - Center.X) * WorldSize + Width / 2, (point.Y - Center.Y) * WorldSize + Height / 2);

    public WorldPoint FromScreen(double x, double y) =>
        new(Center.X + (x - Width / 2) / WorldSize, Center.Y + (y - Height / 2) / WorldSize);

    /// <summary>Moves what is shown by so many units on the screen.</summary>
    public Viewport Dragged(double dx, double dy) =>
        (this with { Center = new(Center.X - dx / WorldSize, Center.Y - dy / WorldSize) }).Held();

    /// <summary>Zooms and keeps the place under a point of the screen where it is.</summary>
    public Viewport ZoomedAt(double x, double y, double zoom)
    {
        var under = FromScreen(x, y);
        var next = (this with { Zoom = zoom }).Held();
        return (next with { Center = new(under.X - (x - Width / 2) / next.WorldSize, under.Y - (y - Height / 2) / next.WorldSize) }).Held();
    }

    /// <summary>All of a stretch of the world, with room around it.</summary>
    public Viewport Fitted(double west, double north, double east, double south, double room = 60)
    {
        var across = Math.Max(east - west, 1e-9);
        var down = Math.Max(south - north, 1e-9);
        var zoom = Math.Min(Math.Log2(Math.Max(1, Width - 2 * room) / TileSize / across), Math.Log2(Math.Max(1, Height - 2 * room) / TileSize / down));
        return (this with { Center = new((west + east) / 2, (north + south) / 2), Zoom = Math.Min(zoom, 17) }).Held();
    }

    /// <summary>The tiles of one level that cover the view, nearest the middle first.</summary>
    public List<TileKey> Tiles(int level, int around = 0)
    {
        var across = 1 << level;
        var (left, right) = ((int)Math.Floor(West * across) - around, (int)Math.Floor(East * across) + around);
        var (top, bottom) = (Math.Max(0, (int)Math.Floor(North * across) - around), Math.Min(across - 1, (int)Math.Floor(South * across) + around));
        List<TileKey> tiles = [];
        for (var y = top; y <= bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                tiles.Add(new(level, x, y));
            }
        }

        var (middleX, middleY) = (Center.X * across - 0.5, Center.Y * across - 0.5);
        tiles.Sort((a, b) => Far(a).CompareTo(Far(b)));
        return tiles;

        double Far(TileKey tile) => (tile.X - middleX) * (tile.X - middleX) + (tile.Y - middleY) * (tile.Y - middleY);
    }
}
