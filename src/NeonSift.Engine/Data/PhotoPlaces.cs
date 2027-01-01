using Microsoft.Data.Sqlite;
using NeonSift.Contracts;
using NeonSift.Engine.Map;

namespace NeonSift.Engine.Data;

/// <summary>
/// Where every photo was taken, kept in memory and read again once the catalog was written to
/// (F2.4, design 8.5). A pair is one photo, at the position of the file that is shown, or else
/// of the first file behind it that has one.
/// </summary>
internal sealed class PhotoPlaces(CatalogDatabase database)
{
    /// <summary>
    /// How close to latitude 0, longitude 0 a position is taken for no position at all: about
    /// 100 meters. It is what cameras and programs write for want of one, and it is open sea
    /// 600 kilometers from land. Zero in only one of the two is real: the equator, Greenwich.
    /// </summary>
    private const double NoPlace = 0.001;

    private volatile Table? _table;

    /// <summary>
    /// A position as the camera wrote it, or null when there is none or it cannot be one. The one
    /// rule for what is real: asked for the map, for an area and for what is said of one photo, and
    /// of what the catalog holds, so a catalog from before the rule needs no new scan.
    /// </summary>
    public static (double Latitude, double Longitude)? Real(double? latitude, double? longitude) =>
        latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180 && !(Math.Abs(latitude.Value) < NoPlace && Math.Abs(longitude.Value) < NoPlace)
            ? (latitude.Value, longitude.Value)
            : null;

    public Table Get(SqliteConnection connection)
    {
        // Read before the rows: a write that lands meanwhile leaves the version behind, and the next one to ask looks again.
        var version = database.WriteVersion;
        if (_table is { } kept && kept.Version == version)
        {
            return kept;
        }

        return _table = Read(connection, version);
    }

    private Table Read(SqliteConnection connection, long version)
    {
        var table = new Table(version, _table?.Count ?? 0);
        using var command = connection.Command(
            """
            SELECT COALESCE(PairedWith, AssetId), Latitude, Longitude FROM Assets INDEXED BY IX_Assets_Places
            WHERE Latitude IS NOT NULL AND Longitude IS NOT NULL ORDER BY PairedWith, AssetId;
            """);
        command.EachRow(row =>
        {
            // The files that are shown come first, so one behind is taken only where the shown file has no position.
            if (Real(SQLitePCL.raw.sqlite3_column_double(row, 1), SQLitePCL.raw.sqlite3_column_double(row, 2)) is { } place)
            {
                table.Add(SQLitePCL.raw.sqlite3_column_int64(row, 0), place.Latitude, place.Longitude);
            }
        });

        return table;
    }

    /// <summary>The positions as they were at one version of the catalog. Not changed once it is handed out.</summary>
    internal sealed class Table(long version, int about)
    {
        private readonly Dictionary<long, int> _rows = new(about);
        private readonly List<Place> _places = new(about);

        public long Version => version;

        public int Count => _places.Count;

        internal void Add(long assetId, double latitude, double longitude)
        {
            if (_rows.TryAdd(assetId, _places.Count))
            {
                _places.Add(Place.At(latitude, longitude));
            }
        }

        public bool TryGet(long assetId, out Place place)
        {
            if (_rows.TryGetValue(assetId, out var row))
            {
                place = _places[row];
                return true;
            }

            place = default;
            return false;
        }

        /// <summary>Those of some photos that are in the filter's area and its group, in the order given.</summary>
        /// <param name="filter">Already through <see cref="PhotoFilterRules.Normalize"/>, and with nothing wrong in it.</param>
        public long[] Within(PhotoFilter filter, IEnumerable<long> assetIds)
        {
            var group = filter.Group is null ? null : GroupCells.Parse(filter.Group);
            return [.. assetIds.Where(id => TryGet(id, out var place)
                && (filter.Area is not { } area || place.IsIn(area))
                && (group is null || group.Holds(place)))];
        }

        /// <summary>The same, of every photo that has a position.</summary>
        public HashSet<long> Within(PhotoFilter filter) => [.. Within(filter, _rows.Keys)];
    }
}

/// <summary>A position: as it was written, in degrees, and on the square map of the world, from 0 to 1 eastward and southward.</summary>
internal readonly record struct Place(double Latitude, double Longitude, double X, double Y)
{
    /// <summary>The date line is one line: 180 is -180.</summary>
    public static Place At(double latitude, double longitude)
    {
        longitude = longitude >= 180 ? -180 : longitude;
        return new(latitude, longitude, XOf(longitude), YOf(latitude));
    }

    public static double XOf(double longitude) => (longitude + 180) / 360;

    public static double YOf(double latitude)
    {
        var sin = Math.Sin(Math.Clamp(latitude, -MapArea.MaxLatitude, MapArea.MaxLatitude) * Math.PI / 180);
        return Math.Clamp(0.5 - (Math.Log((1 + sin) / (1 - sin)) / (4 * Math.PI)), 0, 1);
    }

    public static double LatitudeOf(double y) => Math.Atan(Math.Sinh(Math.PI * (1 - (2 * y)))) * 180 / Math.PI;

    public static double LongitudeOf(double x) => (x * 360) - 180;

    /// <summary>In degrees as they were written, with no sum made of them: what is at the edge is in, always.</summary>
    /// <param name="area">As <see cref="PhotoFilterRules.Normalize"/> leaves it.</param>
    public bool IsIn(MapArea area) =>
        (Latitude >= area.South || area.South <= -MapArea.MaxLatitude) && (Latitude <= area.North || area.North >= MapArea.MaxLatitude)
        && (IsBetween(Longitude, area) || (Longitude == -180 && IsBetween(180, area)));

    private static bool IsBetween(double longitude, MapArea area) => area.West > area.East
        ? longitude >= area.West || longitude <= area.East
        : longitude >= area.West && longitude <= area.East;
}
