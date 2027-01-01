using System.Globalization;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Map;

/// <summary>
/// What a group of photos is made of: cells of a grid that lies on the world. As text, which is
/// a group's id, it is how many cells there are around the world and then the column and row of
/// each: <c>48.17.22.18.22</c>. Which photos are in it follows from that and their positions,
/// so the engine remembers no group, and one asked for with a filter holds what it counted.
/// </summary>
internal sealed class GroupCells
{
    /// <summary>A cell and the eight around it.</summary>
    private const int Most = 9;

    private const long MaxScale = (long)MapView.MaxPerTile << MapView.MaxZoom;

    private readonly long _scale;
    private readonly long[] _cells;

    private GroupCells(long scale, long[] cells) => (_scale, _cells) = (scale, cells);

    /// <summary>The number of the cell a place is in, row after row, where there are <paramref name="scale"/> around the world.</summary>
    public static long CellOf(Place place, long scale) =>
        (Math.Min(scale - 1, (long)(place.Y * scale)) * scale) + Math.Min(scale - 1, (long)(place.X * scale));

    public static string Write(long scale, long cell, IEnumerable<long>? more) =>
        string.Join('.', new[] { scale }.Concat(new[] { cell }.Concat(more ?? []).SelectMany(each => new[] { each % scale, each / scale }))
            .Select(number => number.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Null for what no group is called.</summary>
    public static GroupCells? Parse(string text)
    {
        var parts = text.Split('.', (Most * 2) + 2);
        var numbers = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        var scale = numbers[0];
        if (numbers.Length % 2 == 0 || numbers.Length is < 3 or > (Most * 2) + 1 || scale is < 1 or > MaxScale || numbers.Skip(1).Any(number => number >= scale))
        {
            return null;
        }

        return new(scale, [.. Enumerable.Range(0, numbers.Length / 2).Select(i => (numbers[(i * 2) + 2] * scale) + numbers[(i * 2) + 1])]);
    }

    public bool Holds(Place place) => Array.IndexOf(_cells, CellOf(place, _scale)) >= 0;
}
