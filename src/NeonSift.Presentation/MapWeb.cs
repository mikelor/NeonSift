namespace NeonSift.Presentation;

/// <summary>What choosing a group does, by how many photos are in it.</summary>
public enum MapOpening
{
    /// <summary>They went meanwhile.</summary>
    Gone,

    /// <summary>It is opened at once.</summary>
    Photo,

    /// <summary>They are spread around their place on the map, as many as there is room for.</summary>
    Web,
}

/// <summary>
/// How a group is spread out on the map: where each photo goes. When there are more than there are places for, the
/// last place is a stack that stands for all the others and opens the strip, where every photo of the group is.
/// </summary>
/// <param name="Places">How far from the group each place's middle is: right and down are more than 0.</param>
/// <param name="Across">The room it needs to the left and to the right of the group, photos' edges and all.</param>
/// <param name="Down">The same above and below it.</param>
/// <param name="Count">How many photos the group has.</param>
public sealed record MapWebLayout(IReadOnlyList<(double X, double Y)> Places, double Across, double Down, int Count)
{
    /// <summary>How many photos have a place of their own: the first ones of the group.</summary>
    public int Photos => Count > Places.Count ? Places.Count - 1 : Count;

    /// <summary>How many the stack in the last place stands for; 0 when there is none.</summary>
    public int More => Count - Photos;

    /// <summary>Whether these places are also right for so many photos, the stack only saying another number.</summary>
    public bool Suits(int count) => More > 0 ? count > Places.Count : count == Places.Count;
}

/// <summary>
/// Where the photos of a group go when it is spread out on the map: around it, none over another. In a ring, the
/// first at the top and the others after it clockwise; more than twelve in two. Where rows have places for more photos than the
/// rings there is room for, in rows, from left to right and top to bottom.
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

    private const int InSmall = 8;
    private const int InLarge = 12;

    /// <summary>From one photo to the next, in rows.</summary>
    private const double Step = 68;

    /// <summary>Half a photo, and what looks out from behind it.</summary>
    private const double Edge = (PhotoSide / 2) + 6;

    public static MapOpening Opening(int count) => count switch
    {
        <= 0 => MapOpening.Gone,
        1 => MapOpening.Photo,
        _ => MapOpening.Web,
    };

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

    /// <summary>The web for so many photos with the most places there is room for; null when there is no room for two. One photo is a web too: the others may go while it is open.</summary>
    /// <param name="fits">Whether there is room for so much to each side of the group, and so much above and below. Nothing is asked after the first yes.</param>
    public static MapWebLayout? Fit(int count, Func<double, double, bool> fits)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentNullException.ThrowIfNull(fits);
        return Rings(count).Concat(Rows(count)).OrderByDescending(each => each.Places.Count).FirstOrDefault(each => fits(each.Across, each.Down));     // a ring before rows of as many
    }

    private static IEnumerable<MapWebLayout> Rings(int count)
    {
        if (count > InLarge)
        {
            var places = Math.Min(count, Most);
            var inside = (int)Math.Round(places * InSmall / (double)Most);
            yield return Round([.. Ring(inside, Inner, 0), .. Ring(places - inside, Outer, 0.5)], Outer);
        }

        if (count > InSmall)
        {
            yield return Round([.. Ring(Math.Min(count, InLarge), Large, 0)], Large);
        }

        yield return Round([.. Ring(Math.Min(count, InSmall), Small, 0)], Small);

        MapWebLayout Round((double, double)[] places, double far) => new(places, far + Edge, far + Edge, count);
    }

    // Rows and columns with the group in the middle, those that take the least room first. One row, or one column, may have all the places.
    private static IEnumerable<MapWebLayout> Rows(int count)
    {
        var most = Math.Min(count, Most);
        return from right in Enumerable.Range(0, (Most / 2) + 1)
               from below in Enumerable.Range(0, (Most / 2) + 1)
               let room = (((2 * right) + 1) * ((2 * below) + 1)) - 1
               where room > 1
               orderby room, Math.Abs(right - below)
               select new MapWebLayout(Nearest(right, below, Math.Min(room, most)), (right * Step) + Edge, (below * Step) + Edge, count);
    }

    private static (double X, double Y)[] Nearest(int right, int below, int places) =>
    [
        .. (from y in Enumerable.Range(-below, (2 * below) + 1)
            from x in Enumerable.Range(-right, (2 * right) + 1)
            where (x, y) != (0, 0)
            orderby (x * x) + (y * y)
            select (X: x, Y: y)).Take(places).OrderBy(at => at.Y).ThenBy(at => at.X).Select(at => (at.X * Step, at.Y * Step)),
    ];

    private static IEnumerable<(double X, double Y)> Ring(int count, double far, double shifted)
    {
        for (var i = 0; i < count; i++)
        {
            var angle = (Math.Tau * (i + shifted) / count) - (Math.PI / 2);
            yield return (far * Math.Cos(angle), far * Math.Sin(angle));
        }
    }
}
