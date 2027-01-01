namespace NeonSift.Presentation;

/// <summary>What choosing a group does, by how many photos are in it.</summary>
public enum MapOpening
{
    /// <summary>They went meanwhile.</summary>
    Gone,

    /// <summary>It is opened at once.</summary>
    Photo,

    /// <summary>They are spread around their place on the map.</summary>
    Web,

    /// <summary>They are in a strip under the map, however many there are.</summary>
    Strip,
}

/// <summary>
/// Where the photos of a small group go when it is spread out on the map: around it, the first at the
/// top and the others after it clockwise, none over another. Up to twelve are in one ring, more in two.
/// </summary>
public static class MapWeb
{
    /// <summary>More than these are too many to take in at a glance, and do not fit in most windows.</summary>
    public const int Most = 22;

    /// <summary>The side of a photo on the map.</summary>
    public const double PhotoSide = 60;

    private const double Small = 110;
    private const double Large = 170;
    private const double Inner = 104;
    private const double Outer = 196;

    public static MapOpening Opening(int count) => count switch
    {
        <= 0 => MapOpening.Gone,
        1 => MapOpening.Photo,
        <= Most => MapOpening.Web,
        _ => MapOpening.Strip,
    };

    /// <summary>Whether a group that is open has to be opened the other way now that it has more photos, or fewer.</summary>
    public static bool Crosses(int before, int now) => before <= Most != now <= Most;

    /// <summary>
    /// Whether a web stays while the map moves. Not when its middle is out of view: its photos would be tabbed to and read out
    /// with nobody seeing them. Nor at another zoom, where the group may be another one, or come apart.
    /// </summary>
    /// <param name="zoom">The zoom it was opened at.</param>
    public static bool Stays(MapViewport view, MapPoint at, double zoom)
    {
        ArgumentNullException.ThrowIfNull(view);
        return Math.Abs(view.Zoom - zoom) <= 0.3 && view.Has(at, 0, default);
    }

    /// <summary>How far from the middle each photo's own middle is: right and down are more than 0.</summary>
    public static IReadOnlyList<(double X, double Y)> Places(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Most);
        if (count <= 12)
        {
            return [.. Ring(count, count <= 8 ? Small : Large, 0)];
        }

        var inside = (int)Math.Round(count * 8 / (double)Most);
        return [.. Ring(inside, Inner, 0), .. Ring(count - inside, Outer, 0.5)];
    }

    /// <summary>How much room it needs to every side of its middle, the photos' edges and what looks out from behind them included.</summary>
    public static double Reach(int count) => (count <= 8 ? Small : count <= 12 ? Large : Outer) + (PhotoSide / 2) + 6;

    private static IEnumerable<(double X, double Y)> Ring(int count, double far, double shifted)
    {
        for (var i = 0; i < count; i++)
        {
            var angle = (Math.Tau * (i + shifted) / count) - (Math.PI / 2);
            yield return (far * Math.Cos(angle), far * Math.Sin(angle));
        }
    }
}
