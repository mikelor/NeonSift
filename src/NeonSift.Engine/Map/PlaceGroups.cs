using System.Runtime.InteropServices;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Map;

/// <summary>
/// The groups of some photos at one zoom, for the whole world and not for a view of it. What a
/// group holds, where it is drawn and which photo stands for it then cannot depend on where the
/// map is looked at, so nothing moves or changes while it is dragged, and a view is a choice
/// among them.
/// <para>
/// Each photo is in a cell of a grid that lies on the world. Cells are taken from the fullest to
/// the emptiest: one whose photos are, in the middle, too close to those of a group beside it
/// joins the nearest such group, and any other begins a group of its own, drawn in the middle
/// of its photos. What joins does not move the group, or what is near it would depend on the order.
/// </para>
/// </summary>
internal sealed class PlaceGroups
{
    /// <summary>In cells: markers as wide as a cell then overlap by a fifth at most.</summary>
    private const double TooClose = 0.8;

    private readonly long _scale;
    private readonly List<Group> _groups = [];

    /// <param name="photos">In the order of the list they are shown from: the first of a group stands for it.</param>
    /// <param name="scale">How many cells there are around the world.</param>
    /// <param name="withPhotos">Whether each group is to know which photos it holds, and not only how many.</param>
    public PlaceGroups(PhotoPlaces.Table places, IReadOnlyList<long> photos, long scale, bool withPhotos = false)
    {
        _scale = scale;
        var found = new List<(long Id, Place Place)>(photos.Count);
        foreach (var id in photos)
        {
            if (places.TryGet(id, out var place))
            {
                found.Add((id, place));
            }
        }

        (Placed, Unplaced) = (found.Count, photos.Count - found.Count);

        // The photos by cell, and the cells by how many they hold; at the same number, by where they are.
        var cellOf = new long[found.Count];
        var order = new int[found.Count];
        for (var i = 0; i < order.Length; i++)
        {
            (cellOf[i], order[i]) = (GroupCells.CellOf(found[i].Place, scale), i);
        }

        Array.Sort(cellOf, order);
        var cells = new List<(int Fewer, int Start, int Count)>();
        for (var start = 0; start < cellOf.Length;)
        {
            var end = start + 1;
            while (end < cellOf.Length && cellOf[end] == cellOf[start])
            {
                end++;
            }

            cells.Add((start - end, start, end - start));
            start = end;
        }

        cells.Sort();
        var all = CollectionsMarshal.AsSpan(found);
        var groupAt = new Dictionary<long, int>(cells.Count);      // only cells that began a group
        foreach (var (_, start, count) in cells)
        {
            var cell = Group.Of(cellOf[start], order.AsSpan(start, count), all, withPhotos);
            if (Beside(cell, groupAt) is { } into)
            {
                CollectionsMarshal.AsSpan(_groups)[into].Take(cell, scale);
            }
            else
            {
                groupAt.Add(cell.Cell, _groups.Count);
                _groups.Add(cell);
            }
        }
    }

    public int Placed { get; }

    public int Unplaced { get; }

    public int Count => _groups.Count;

    /// <summary>How many cells a view of the map has.</summary>
    /// <param name="area">As <see cref="PhotoFilterRules.Normalize"/> leaves it.</param>
    public static double CellsIn(MapArea area, long scale)
    {
        var (_, columns, top, bottom) = Cells(area, scale);
        return (double)columns * (bottom - top + 1);
    }

    /// <summary>The groups drawn in an area or within a cell of its edges, where a part of the marker is still in view. The largest first.</summary>
    /// <param name="area">As <see cref="PhotoFilterRules.Normalize"/> leaves it.</param>
    public List<Group> In(MapArea area)
    {
        var (left, columns, top, bottom) = Cells(area, _scale);
        var seen = new List<Group>();
        foreach (ref readonly var group in CollectionsMarshal.AsSpan(_groups))
        {
            var (column, row) = (group.Cell % _scale, group.Cell / _scale);
            if (row >= top && row <= bottom && (column - left + (2 * _scale)) % _scale < columns)
            {
                seen.Add(group);
            }
        }

        seen.Sort((a, b) => a.Count != b.Count ? b.Count.CompareTo(a.Count) : a.Cell.CompareTo(b.Cell));
        return seen;
    }

    // With a cell more on every side. "Left" is -1 or more, and "columns" is at most once around.
    private static (long Left, long Columns, long Top, long Bottom) Cells(MapArea area, long scale)
    {
        var (west, east) = ((long)Math.Floor(Place.XOf(area.West) * scale), (long)Math.Floor(Place.XOf(area.East) * scale));
        var columns = area.West > area.East ? east + scale - west : east - west;
        return (west - 1, Math.Min(scale, columns + 3), (long)(Place.YOf(area.North) * scale) - 1, (long)(Place.YOf(area.South) * scale) + 1);
    }

    // The nearest group that is too close, among those that began in the eight cells around; the world goes around sideways.
    private int? Beside(in Group cell, Dictionary<long, int> groupAt)
    {
        var (column, row) = (cell.Cell % _scale, cell.Cell / _scale);
        var near = TooClose / _scale;
        int? nearest = null;
        var least = double.MaxValue;
        for (var y = Math.Max(0, row - 1); y <= Math.Min(_scale - 1, row + 1); y++)
        {
            for (var x = column - 1; x <= column + 1; x++)
            {
                if (!groupAt.TryGetValue((y * _scale) + ((x + _scale) % _scale), out var at))
                {
                    continue;
                }

                ref readonly var other = ref CollectionsMarshal.AsSpan(_groups)[at];
                var (dx, dy) = (Math.Abs(other.X - cell.X), Math.Abs(other.Y - cell.Y));
                dx = Math.Min(dx, 1 - dx);
                var distance = (dx * dx) + (dy * dy);
                if (dx < near && dy < near && distance < least)
                {
                    (nearest, least) = (at, distance);
                }
            }
        }

        return nearest;
    }

    internal struct Group
    {
        /// <summary>The cell it began with, which is where it is drawn.</summary>
        public long Cell;

        public int Count;
        public double X, Y;

        /// <summary>The first of its photos in the order they were given, and where that is.</summary>
        public long Cover;

        public List<long>? MoreCells;

        private int _first;
        private double _south, _north, _west, _east;
        private int _westTurn, _eastTurn;        // whole turns of the world those two are away from the cell it began with
        private List<(int At, long Id)>? _photos;

        public readonly string Id(long scale) => GroupCells.Write(scale, Cell, MoreCells);

        public readonly MapArea Area => new(_west, _south, _east, _north);

        public readonly IReadOnlyList<long>? Photos => _photos is null ? null : [.. _photos.OrderBy(photo => photo.At).Select(photo => photo.Id)];

        public static Group Of(long cell, ReadOnlySpan<int> photos, ReadOnlySpan<(long Id, Place Place)> all, bool withPhotos)
        {
            var (_, one) = all[photos[0]];
            var group = new Group
            {
                Cell = cell, Count = photos.Length, _first = int.MaxValue,
                _south = one.Latitude, _north = one.Latitude, _west = one.Longitude, _east = one.Longitude,
                _photos = withPhotos ? [] : null,
            };
            foreach (var at in photos)
            {
                ref readonly var photo = ref all[at];
                group.X += photo.Place.X;
                group.Y += photo.Place.Y;
                group._south = Math.Min(group._south, photo.Place.Latitude);
                group._north = Math.Max(group._north, photo.Place.Latitude);
                group._west = Math.Min(group._west, photo.Place.Longitude);
                group._east = Math.Max(group._east, photo.Place.Longitude);
                group._first = Math.Min(group._first, at);
                group._photos?.Add((at, photo.Id));
            }

            group.Cover = all[group._first].Id;
            group.X /= group.Count;
            group.Y /= group.Count;
            return group;
        }

        public void Take(in Group other, long scale)
        {
            (MoreCells ??= []).Add(other.Cell);
            Count += other.Count;
            if (other._first < _first)
            {
                (_first, Cover) = (other._first, other.Cover);
            }

            _south = Math.Min(_south, other._south);
            _north = Math.Max(_north, other._north);

            // A neighbor across the date line is a whole turn away in degrees. They are kept as they were written, so that the area holds its own photos to the last digit.
            var apart = (other.Cell % scale) - (Cell % scale);
            var turn = apart > 1 ? -1 : apart < -1 ? 1 : 0;
            if (other._west + (360 * turn) < _west + (360 * _westTurn))
            {
                (_west, _westTurn) = (other._west, turn);
            }

            if (other._east + (360 * turn) > _east + (360 * _eastTurn))
            {
                (_east, _eastTurn) = (other._east, turn);
            }

            if (other._photos is not null)
            {
                _photos?.AddRange(other._photos);
            }
        }
    }
}
