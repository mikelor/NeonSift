using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// How a map moves: what a drag, a wheel, a pinch, a key and a closer look at a group do to what
/// is shown, and where it comes to rest. It knows no control and no clock: whoever draws the map
/// says how much time has passed (<see cref="Advance"/>).
/// <para>
/// It rests at whole zooms only. In between the pictures are stretched and their text is soft,
/// and a zoom passes through levels nobody stops at, whose pictures are not asked for (<see cref="WantsPictures"/>).
/// </para>
/// </summary>
/// <param name="animates">Whether a zoom is a movement, or is there at once: as the person has it set in Windows.</param>
public sealed class MapMotion(bool animates)
{
    /// <summary>The zoom at which the surroundings of one photo are shown: a few miles across, in most windows.</summary>
    public const int Around = 14;

    /// <summary>How long a zoom by hand that does not say when it ends (two fingers on a touchpad) has to be still to have ended.</summary>
    public static readonly TimeSpan Still = TimeSpan.FromMilliseconds(250);

    private const double Near = 0.005;
    private const double Pace = 0.07;       // seconds in which a zoom does two thirds of what is left
    private (MapViewport From, MapViewport To, double X, double Y)? _way;
    private (double X, double Y, bool Passing)? _loose;      // between two zooms and not at rest yet, around where, and whether a hand is zooming it
    private TimeSpan _still;
    private bool _held;
    private double _turned;
    private (MapPoint Center, double Zoom)? _opens;

    public MapViewport View { get; private set; } = new(new(0.5, 0.5), 0, 0, 0);

    /// <summary>Whether time changes anything: while not, nothing has to be drawn.</summary>
    public bool IsMoving => _way is not null || (_loose is not null && !_held);

    /// <summary>
    /// Whether the pictures of the level shown are worth asking for. Not those a zoom only
    /// passes through: nobody would see them, and whoever gives them out pays for each.
    /// </summary>
    public bool WantsPictures => _way is { } way ? way.To.Level == View.Level : _loose is not { Passing: true };

    /// <summary>The closest zoom there are pictures for.</summary>
    public void Limit(int maxZoom) => View = (View with { MaxZoom = maxZoom }).Held();

    /// <summary>Opens where another map was, for a screen that takes that one's place. Said before it has a size.</summary>
    public void OpenAt(MapPoint center, double zoom) => _opens = (center, zoom);

    /// <summary>
    /// Goes to a place at once: on the way there every level in between would pass, and the places it crosses are none of
    /// what was asked for. A map with no size yet opens there.
    /// </summary>
    public void GoTo(MapPoint at, double zoom)
    {
        if (View.IsEmpty)
        {
            OpenAt(at, zoom);
            return;
        }

        (_way, _loose) = (null, null);
        View = (View with { Center = at, Zoom = View.RestOf(zoom) }).Held();
    }

    /// <summary>The map is this large now. The first time, it opens on the world.</summary>
    public void Size(double width, double height)
    {
        var first = View.IsEmpty;
        (_way, _loose) = (null, null);
        var was = !first ? View
            : _opens is var (center, zoom) ? View with { Center = center, Zoom = zoom }
            : MapViewport.World(width, height) with { MaxZoom = View.MaxZoom };
        View = (was with { Width = width, Height = height }).AtRest();
    }

    /// <summary>A finger or the mouse took hold of the map.</summary>
    public void Hold() => _held = true;

    /// <summary>It let go, and what it set going has run out.</summary>
    public void Release()
    {
        _held = false;
        _still = Still;     // there is nothing more to wait for
    }

    public void Drag(double dx, double dy)
    {
        Stop();
        View = View.Dragged(dx, dy);
    }

    /// <summary>Two fingers moved apart, or together.</summary>
    /// <param name="scale">By how much: 2 is a whole zoom closer.</param>
    public void Pinch(double scale, double x, double y)
    {
        if (scale is not > 0 or 1)
        {
            return;
        }

        _way = null;
        View = View.ZoomedAt(x, y, View.Zoom + Math.Log2(scale));
        (_loose, _still) = ((x, y, true), TimeSpan.Zero);
    }

    /// <summary>A mouse's wheel: a notch is a whole zoom. A wheel that turns in smaller steps adds them up.</summary>
    /// <param name="notches">Away from the person is more than 0, and is closer.</param>
    public void Turn(double notches, double x, double y)
    {
        _turned = Math.Sign(notches) == Math.Sign(_turned) ? _turned + notches : notches;
        var whole = (int)Math.Truncate(_turned + (Math.Sign(_turned) * 1e-9));
        if (whole != 0)
        {
            _turned -= whole;
            ZoomBy(whole, x, y);
        }
    }

    /// <summary>Whole zooms closer, or farther when less than 0, around a point of the screen or the middle.</summary>
    public void ZoomBy(int by, double? x = null, double? y = null)
    {
        if (View.IsEmpty)
        {
            return;
        }

        var (atX, atY) = (x ?? View.Width / 2, y ?? View.Height / 2);
        var from = _way?.To.Zoom ?? View.RestOf(View.Zoom);
        Go(View.ZoomedAt(atX, atY, View.RestOf(from + by)), atX, atY);
    }

    /// <summary>
    /// Goes to where all of a group is in view, which takes it apart. False, and nothing
    /// happens, when that is no closer than now: its photos are at one spot, or there are no pictures closer.
    /// </summary>
    public bool Closer(MapArea area)
    {
        if (Nearer(area) is not { } to)
        {
            return false;
        }

        // The one place that is at the same point of the screen before and after: zooming around it leads there.
        var (before, after) = (View.WorldSize, to.WorldSize);
        var stays = new MapPoint(((View.Center.X * before) - (to.Center.X * after)) / (before - after), ((View.Center.Y * before) - (to.Center.Y * after)) / (before - after));
        var (x, y) = View.ToScreen(stays);
        Go(to, x, y);
        return true;
    }

    /// <summary>
    /// Moves the map as little as it takes for a place to be in view, with so much around it to every side.
    /// A zoom on its way is where it was going at once, as what is put around the place is for one zoom.
    /// </summary>
    /// <param name="wholly">Whether it is all or nothing: where there is not the room, the map then stays as it is.</param>
    /// <returns>Whether all of it is in view.</returns>
    public bool Bring(MapPoint at, double reach, MapEdges edges, bool wholly) => Bring(at, reach, reach, edges, wholly);

    /// <param name="across">How much around it to the left and right.</param>
    /// <param name="down">And how much above and below.</param>
    /// <param name="wholly">As above.</param>
    public bool Bring(MapPoint at, double across, double down, MapEdges edges, bool wholly)
    {
        if (View.IsEmpty)
        {
            return false;
        }

        var to = (_way?.To ?? (_loose is var (x, y, _) ? View.AtRest(x, y) : View)).Brought(at, across, down, edges);
        var whole = to.Has(at, across, down, edges);
        if (whole || !wholly)
        {
            (_way, _loose, View) = (null, null, to);
        }

        return whole;
    }

    /// <summary>Whether <see cref="Closer"/> would go anywhere, for a button that offers it.</summary>
    public bool CanGoCloser(MapArea area) => Nearer(area) is not null;

    /// <summary>Time passed. False when nothing moves any more.</summary>
    public bool Advance(TimeSpan passed)
    {
        if (_way is { } way)
        {
            var left = way.To.Zoom - View.Zoom;
            if (Math.Abs(left) < Near)
            {
                Stop();
                View = way.To;
            }
            else
            {
                // From where it began and not from the last step, or what the edge of the world held back adds up.
                View = way.From.ZoomedAt(way.X, way.Y, View.Zoom + (left * (1 - Math.Exp(-passed.TotalSeconds / Pace))));
            }
        }
        else if (_loose is var (x, y, _) && !_held)
        {
            _still += passed;
            if (_still >= Still)
            {
                Go(View.AtRest(x, y), x, y);
            }
        }

        return IsMoving;
    }

    private MapViewport? Nearer(MapArea area)
    {
        ArgumentNullException.ThrowIfNull(area);
        if (View.IsEmpty || (area.West == area.East && area.South == area.North))
        {
            return null;
        }

        var to = View.Fitted(area);
        if (to.Zoom < View.RestOf(View.Zoom) + 1)
        {
            // It fits at the zoom shown already, yet is one group: one zoom closer, around it.
            to = (to with { Zoom = View.RestOf(View.Zoom) + 1 }).Held();
        }

        return to.Zoom <= View.Zoom || to.Zoom > View.MaxZoom ? null : to;
    }

    private void Go(MapViewport to, double x, double y)
    {
        _loose = null;
        if (animates && Math.Abs(to.Zoom - View.Zoom) >= Near)
        {
            _way = (View, to, x, y);
        }
        else
        {
            (_way, View) = (null, to);
        }
    }

    // A zoom that is broken off leaves the map between two zooms, and it has to come to rest all the same.
    private void Stop()
    {
        if (_way is { } way)
        {
            _way = null;
            _loose = Math.Abs(way.To.Zoom - View.Zoom) < Near ? null : (way.X, way.Y, false);
            _still = TimeSpan.Zero;
        }
    }
}
