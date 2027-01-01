using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace NeonSift.Engine.Map;

/// <summary>One square of the map: zoom 0 is the world in one, and each zoom has twice as many across and down.</summary>
internal readonly record struct TileKey
{
    /// <summary>The closest zoom OpenStreetMap's server has pictures for.</summary>
    public const int MaxZoom = 19;

    private TileKey(int zoom, int x, int y) => (Zoom, X, Y) = (zoom, x, y);

    public int Zoom { get; }

    public int X { get; }

    public int Y { get; }

    /// <summary>False for a square that is not on the map: nobody is asked for one of those.</summary>
    public static bool TryCreate(int zoom, int x, int y, out TileKey key)
    {
        key = default;
        if (zoom is < 0 or > MaxZoom || x < 0 || y < 0 || x >= 1 << zoom || y >= 1 << zoom)
        {
            return false;
        }

        key = new TileKey(zoom, x, y);
        return true;
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Zoom}/{X}/{Y}");
}

/// <summary>A tile as it is kept: the picture, until when the server said it is good, and the server's mark for this version of it.</summary>
/// <param name="Picture">A PNG, or a JPEG, which some servers give.</param>
/// <param name="FreshUntil">After this the server is asked whether the picture has changed.</param>
/// <param name="Tag">The server's <c>ETag</c>; null when it gave none.</param>
internal sealed record MapTile(byte[] Picture, DateTimeOffset FreshUntil, EntityTagHeaderValue? Tag)
{
    private const string Mark = "neonsift-tile-1";

    private static ReadOnlySpan<byte> Png => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static ReadOnlySpan<byte> Jpeg => [0xFF, 0xD8, 0xFF];

    /// <summary>A hotel's sign-in page also answers 200. Only a picture is kept as one.</summary>
    public static bool IsPicture(ReadOnlySpan<byte> bytes) => bytes.StartsWith(Png) || bytes.StartsWith(Jpeg);

    public string MediaType => Picture.AsSpan().StartsWith(Png) ? "image/png" : "image/jpeg";

    /// <summary>One file holds all three, so what is known about a picture cannot be parted from it: three lines of text, then the picture.</summary>
    public byte[] ToFile() =>
        [.. Encoding.UTF8.GetBytes($"{Mark}\n{FreshUntil.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)}\n{Tag}\n"), .. Picture];

    /// <summary>Null for a file that is not one of these, or is damaged: the tile is then fetched as if there were none.</summary>
    public static MapTile? FromFile(byte[] file)
    {
        var rest = file.AsSpan();
        if (Line(ref rest) != Mark
            || !DateTimeOffset.TryParse(Line(ref rest), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var until)
            || Line(ref rest) is not { } tag
            || !IsPicture(rest))
        {
            return null;
        }

        return new MapTile(rest.ToArray(), until, EntityTagHeaderValue.TryParse(tag, out var parsed) ? parsed : null);

        static string? Line(ref Span<byte> rest)
        {
            var end = rest.IndexOf((byte)'\n');
            if (end < 0)
            {
                return null;
            }

            var line = Encoding.UTF8.GetString(rest[..end]);
            rest = rest[(end + 1)..];
            return line;
        }
    }
}
