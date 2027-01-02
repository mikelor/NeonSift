using System.Globalization;

namespace NeonSift.Contracts;

/// <summary>
/// Where one picture of the map is: its zoom, and its place from west to east and north to south. What forwards
/// such an address to the engine reads it with this first, so that nothing else from a request ever becomes
/// part of one.
/// </summary>
public static class MapTileAddress
{
    /// <summary>What stands for the three numbers in an address a map fills in.</summary>
    public const string Pattern = "{z}/{x}/{y}";

    /// <summary>Whether there is such a place on the map, at a zoom a map can have.</summary>
    public static bool IsOnMap(int zoom, int x, int y) =>
        zoom is >= 0 and <= MapView.MaxZoom && x >= 0 && y >= 0 && x < 1 << zoom && y < 1 << zoom;

    /// <summary>Reads <c>12/655/1430</c>: digits only, and a place that <see cref="IsOnMap"/>.</summary>
    public static bool TryRead(ReadOnlySpan<char> address, out (int Zoom, int X, int Y) tile)
    {
        tile = default;
        Span<Range> parts = stackalloc Range[4];
        return address.Split(parts, '/') == 3
            && int.TryParse(address[parts[0]], NumberStyles.None, CultureInfo.InvariantCulture, out tile.Zoom)
            && int.TryParse(address[parts[1]], NumberStyles.None, CultureInfo.InvariantCulture, out tile.X)
            && int.TryParse(address[parts[2]], NumberStyles.None, CultureInfo.InvariantCulture, out tile.Y)
            && IsOnMap(tile.Zoom, tile.X, tile.Y);
    }
}
