namespace MapSpike;

/// <summary>
/// Photos close together at one zoom. West to North is the stretch they cover, for a closer look. That stretch
/// reaches into the neighbors', so the photos themselves are asked for by <paramref name="Cells"/>.
/// </summary>
public sealed record Cluster(string Key, int Count, long FirstId, double Longitude, double Latitude, double West, double South, double East, double North, string Cells);

public sealed record PhotoPlace(long Id, double Longitude, double Latitude);

/// <summary>The first photos of a stretch of the world, and how many it holds.</summary>
public sealed record PhotoPage(IReadOnlyList<PhotoPlace> Photos, int Total);

public sealed record ClusterPage(IReadOnlyList<Cluster> Clusters, int InView, double Milliseconds);

/// <summary>Every photo's place, and the groups of any view of them. Made once; a view is one pass over the places.</summary>
public sealed class ClusterIndex
{
    private readonly double[] _x;
    private readonly double[] _y;
    private readonly long[] _ids;

    public ClusterIndex(IReadOnlyList<(long Id, double Latitude, double Longitude)> places)
    {
        _x = new double[places.Count];
        _y = new double[places.Count];
        _ids = new long[places.Count];
        for (var i = 0; i < places.Count; i++)
        {
            var point = WorldPoint.From(places[i].Latitude, places[i].Longitude);
            (_x[i], _y[i], _ids[i]) = (point.X, point.Y, places[i].Id);
        }
    }

    public int Count => _x.Length;

    /// <param name="west">In world units; below 0 or above 1 where the view crosses the date line.</param>
    /// <param name="zoom">The whole zoom at or below the view's, so that markers never come closer than they were made.</param>
    /// <param name="perTile">Markers that fit side by side on one tile. A whole number, so that the cells of the world and of its copy beside it are the same.</param>
    public ClusterPage In(double west, double north, double east, double south, int zoom, int perTile = 4)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        // The cells lie on the world and not on the view, so a marker stays put while the map is moved.
        var scale = perTile * Math.Pow(2, zoom);
        var (left, top) = ((long)Math.Floor(west * scale), (long)Math.Floor(north * scale));
        var columns = (int)((long)Math.Floor(east * scale) - left + 1);
        var rows = (int)((long)Math.Floor(south * scale) - top + 1);
        if (columns is <= 0 or > 2000 || rows is <= 0 or > 2000)
        {
            return new([], 0, 0);
        }

        // Whole cells on purpose: half a cell at the edge would give a marker that jumps when the view moves.
        var (fromX, toX) = (left / scale, (left + columns) / scale);
        var (fromY, toY) = (top / scale, (top + rows) / scale);
        var cells = new Cell[columns * rows];
        var inView = 0;
        for (var copy = Math.Floor(fromX); copy < toX; copy++)
        {
            for (var i = 0; i < _x.Length; i++)
            {
                var (x, y) = (_x[i] + copy, _y[i]);
                if (x < fromX || x >= toX || y < fromY || y >= toY)
                {
                    continue;
                }

                var at = (int)Math.Min(columns - 1, (long)((x - fromX) * scale)) + (int)Math.Min(rows - 1, (long)((y - fromY) * scale)) * columns;
                cells[at].Add(x, y, _ids[i]);
                inView++;
            }
        }

        List<(int At, Cell Cell)> found = [];
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i].Count > 0)
            {
                found.Add((i, cells[i]));
            }
        }

        // The largest first, and each takes in what is too close to it.
        found.Sort((a, b) => b.Cell.Count != a.Cell.Count ? b.Cell.Count.CompareTo(a.Cell.Count) : a.At.CompareTo(b.At));
        var near = 0.8 / scale;
        var owner = new int[cells.Length];      // one more than the place in "groups"; 0 for none
        List<(int At, Cell Cell, double X, double Y)> groups = [];
        List<List<int>> made = [];
        foreach (var (at, group0) in found)
        {
            var (x, y) = (group0.SumX / group0.Count, group0.SumY / group0.Count);
            var into = -1;
            for (var dy = -1; dy <= 1 && into < 0; dy++)
            {
                for (var dx = -1; dx <= 1 && into < 0; dx++)
                {
                    var (cx, cy) = (at % columns + dx, at / columns + dy);
                    if (cx < 0 || cx >= columns || cy < 0 || cy >= rows || owner[cx + cy * columns] is not (> 0 and var which))
                    {
                        continue;
                    }

                    var other = groups[which - 1];
                    if (other.At == cx + cy * columns && Math.Abs(other.X - x) < near && Math.Abs(other.Y - y) < near)
                    {
                        into = which - 1;
                    }
                }
            }

            if (into < 0)
            {
                groups.Add((at, group0, x, y));
                made.Add([at]);
                owner[at] = groups.Count;
            }
            else
            {
                // It stays where it was, so that what is near it does not come to depend on the order.
                var group = groups[into];
                group.Cell.Add(group0);
                groups[into] = group;
                made[into].Add(at);
            }
        }

        var clusters = new Cluster[groups.Count];
        for (var i = 0; i < clusters.Length; i++)
        {
            var (at, whole, x, y) = groups[i];
            var place = new WorldPoint(x, y);
            var (nw, se) = (new WorldPoint(whole.MinX, whole.MinY), new WorldPoint(whole.MaxX, whole.MaxY));
            clusters[i] = new($"{zoom}/{left + at % columns}/{top + at / columns}", whole.Count, whole.First,
                place.Longitude, place.Latitude, nw.Longitude, se.Latitude, se.Longitude, nw.Latitude,
                $"{zoom}/{perTile}/" + string.Join('/', made[i].Select(each => $"{left + each % columns}/{top + each / columns}")));
        }

        return new(clusters, inView, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>The photos of a stretch, in the library's order.</summary>
    public PhotoPage Photos(double west, double north, double east, double south, int take)
    {
        const double hair = 1e-10;      // a group's own edge, once it has been degrees and back
        List<PhotoPlace> found = [];
        var total = 0;
        for (var i = 0; i < _x.Length; i++)
        {
            var x = _x[i] + Math.Ceiling(west - hair - _x[i]);      // the copy of it at or after the west edge
            if (x > east + hair || _y[i] < north - hair || _y[i] > south + hair)
            {
                continue;
            }

            if (total++ < take)
            {
                var place = new WorldPoint(x, _y[i]);
                found.Add(new(_ids[i], place.Longitude, place.Latitude));
            }
        }

        return new(found, total);
    }

    /// <summary>The photos of one group, by what <see cref="Cluster.Cells"/> says; null for what is not that.</summary>
    public PhotoPage? Photos(string cells, int take)
    {
        List<long> numbers = [];
        foreach (var part in cells.Split('/'))
        {
            if (!long.TryParse(part, System.Globalization.CultureInfo.InvariantCulture, out var number))
            {
                return null;
            }

            numbers.Add(number);
        }

        if (numbers.Count is < 4 or > 20 || numbers.Count % 2 != 0 || numbers[0] is < 0 or > 19 || numbers[1] is < 1 or > 16)
        {
            return null;
        }

        var scale = numbers[1] * (1L << (int)numbers[0]);
        HashSet<(long, long)> wanted = [];
        for (var i = 2; i < numbers.Count; i += 2)
        {
            wanted.Add(((numbers[i] % scale + scale) % scale, numbers[i + 1]));
        }

        var copy = Math.Floor((double)numbers[2] / scale);
        List<PhotoPlace> found = [];
        var total = 0;
        for (var i = 0; i < _x.Length; i++)
        {
            if (wanted.Contains(((long)(_x[i] * scale), (long)(_y[i] * scale))) && total++ < take)
            {
                var place = new WorldPoint(_x[i] + copy, _y[i]);
                found.Add(new(_ids[i], place.Longitude, place.Latitude));
            }
        }

        return new(found, total);
    }

    private struct Cell
    {
        public int Count;
        public long First;
        public double SumX, SumY, MinX, MinY, MaxX, MaxY;

        public void Add(double x, double y, long id)
        {
            if (Count++ == 0)
            {
                (First, MinX, MaxX, MinY, MaxY) = (id, x, x, y, y);
            }
            else
            {
                (MinX, MaxX, MinY, MaxY) = (Math.Min(MinX, x), Math.Max(MaxX, x), Math.Min(MinY, y), Math.Max(MaxY, y));
            }

            SumX += x;
            SumY += y;
        }

        public void Add(Cell other)
        {
            Count += other.Count;
            SumX += other.SumX;
            SumY += other.SumY;
            (MinX, MaxX, MinY, MaxY) = (Math.Min(MinX, other.MinX), Math.Max(MaxX, other.MaxX), Math.Min(MinY, other.MinY), Math.Max(MaxY, other.MaxY));
        }
    }
}
