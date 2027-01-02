using System.Globalization;
using Microsoft.Data.Sqlite;
using NeonSift.Contracts;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Media;

namespace NeonSift.Engine.Data;

/// <summary>What the scanner needs to know about an asset it has seen before.</summary>
internal readonly record struct KnownAsset(long AssetId, long FileSizeBytes, string FileModifiedUtc, bool IsMissing);

/// <summary>A supported file found on disk.</summary>
internal readonly record struct FoundFile(string RelativePath, long FileSizeBytes, string FileModifiedUtc, string MediaType);

/// <summary>The columns pipeline stages work from.</summary>
internal sealed record AssetRow(
    long AssetId,
    Guid VolumeId,
    string RelativePath,
    long FileSizeBytes,
    string FileModifiedUtc,
    byte[]? ContentHash,
    string MediaType,
    PipelineState PipelineState,
    string? FailureReason,
    bool IsMissing);

internal enum HashOutcome
{
    /// <summary>The hash was recorded on the asset.</summary>
    Hashed,

    /// <summary>The file is a moved or renamed copy of a known asset; that asset now points at it.</summary>
    Relinked,

    /// <summary>The row changed while the file was being hashed; a later scan picks it up.</summary>
    Stale,
}

/// <summary>An asset as the browse API lists it.</summary>
internal sealed record AssetListing(
    long AssetId,
    Guid VolumeId,
    string RelativePath,
    string MediaType,
    byte[]? ContentHash,
    PipelineState PipelineState,
    string? FailureReason,
    bool IsMissing,
    string? CapturedAt,
    int? CapturedAtOffsetMinutes,
    string? CameraMake,
    string? CameraModel,
    string? LensModel,
    int? Width,
    int? Height,
    double? Latitude,
    double? Longitude,
    long FileSizeBytes);

/// <summary>
/// Photos, with those that can be browsed and searched, count a pair once: they are what a
/// person is told the library holds. Missing, pending and failed are of files, each one.
/// </summary>
internal sealed record CatalogCounts(long Assets, long Missing, long Pending, long Failed, long Browsable, long Searchable);

/// <summary>SQL for the <c>Assets</c> table.</summary>
internal static class AssetStore
{
    private const string RowColumns =
        "AssetId, VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, ContentHash, MediaType, PipelineState, FailureReason, IsMissing";

    /// <summary>Every asset the catalog holds under a folder, keyed by path relative to the volume.</summary>
    public static Dictionary<string, KnownAsset> LoadUnder(SqliteConnection connection, Guid volumeId, string relativeRoot)
    {
        using var command = connection.Command(
            "SELECT AssetId, RelativePath, FileSizeBytes, FileModifiedUtc, IsMissing FROM Assets WHERE VolumeId = @volume");
        command.With("@volume", volumeId.ToDbText());

        if (VolumeStore.PathRange(relativeRoot) is { } range)
        {
            command.CommandText += " AND RelativePath >= @from AND RelativePath < @to";
            command.With("@from", range.From).With("@to", range.To);
        }

        using var reader = command.ExecuteReader();

        // Windows file names are case-insensitive.
        var known = new Dictionary<string, KnownAsset>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            known[reader.GetString(1)] = new KnownAsset(reader.GetInt64(0), reader.GetInt64(2), reader.GetString(3), reader.GetInt64(4) != 0);
        }

        return known;
    }

    /// <summary>
    /// Records new and changed files. A changed file goes back to the start of the pipeline:
    /// its hash, and everything derived from it, no longer describe it.
    /// </summary>
    /// <returns>The asset ids, in the order of <paramref name="files"/>.</returns>
    public static long[] Upsert(
        SqliteConnection connection, SqliteTransaction transaction, Guid volumeId, IReadOnlyList<FoundFile> files, DateTimeOffset now)
    {
        // The id is the one after the highest ever given, not the one SQLite would choose: an id
        // is never a second photo's (010_asset_ids_once.sql). Not used when the file is known already.
        using var command = connection.Command(
            """
            INSERT INTO Assets (AssetId, VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc)
            VALUES ((SELECT Highest + 1 FROM AssetIdMark), @volume, @path, @size, @modified, @media, 0, @now)
            ON CONFLICT (VolumeId, RelativePath) DO UPDATE
            SET FileSizeBytes = excluded.FileSizeBytes, FileModifiedUtc = excluded.FileModifiedUtc, MediaType = excluded.MediaType,
                ContentHash = NULL, PipelineState = 0, FailureReason = NULL, IsMissing = 0
            RETURNING AssetId;
            """,
            transaction);

        command.With("@volume", volumeId.ToDbText()).With("@now", now.ToDbText());
        var path = command.Parameters.Add("@path", SqliteType.Text);
        var size = command.Parameters.Add("@size", SqliteType.Integer);
        var modified = command.Parameters.Add("@modified", SqliteType.Text);
        var media = command.Parameters.Add("@media", SqliteType.Text);

        var ids = new long[files.Count];
        for (var i = 0; i < files.Count; i++)
        {
            path.Value = files[i].RelativePath;
            size.Value = files[i].FileSizeBytes;
            modified.Value = files[i].FileModifiedUtc;
            media.Value = files[i].MediaType;
            ids[i] = (long)command.ExecuteScalar()!;
        }

        return ids;
    }

    /// <summary>Files that were missing and are back, unchanged.</summary>
    public static void MarkFound(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<long> assetIds)
    {
        using var command = connection.Command("UPDATE Assets SET IsMissing = 0 WHERE AssetId = @id;", transaction);
        var id = command.Parameters.Add("@id", SqliteType.Integer);
        foreach (var assetId in assetIds)
        {
            id.Value = assetId;
            command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Marks assets whose file was not found. The path is part of the condition because a
    /// relink may have pointed the asset at a new file since the scan read it.
    /// </summary>
    /// <returns>How many were marked.</returns>
    public static int MarkMissing(
        SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<(long AssetId, string RelativePath)> assets)
    {
        using var command = connection.Command(
            "UPDATE Assets SET IsMissing = 1 WHERE AssetId = @id AND RelativePath = @path AND IsMissing = 0;", transaction);
        var id = command.Parameters.Add("@id", SqliteType.Integer);
        var path = command.Parameters.Add("@path", SqliteType.Text);

        var marked = 0;
        foreach (var asset in assets)
        {
            id.Value = asset.AssetId;
            path.Value = asset.RelativePath;
            marked += command.ExecuteNonQuery();
        }

        return marked;
    }

    public static AssetRow? Get(SqliteConnection connection, long assetId, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command($"SELECT {RowColumns} FROM Assets WHERE AssetId = @id;", transaction);
        using var reader = command.With("@id", assetId).ExecuteReader();
        return reader.Read() ? ReadRow(reader) : null;
    }

    public static AssetRow? GetByPath(SqliteConnection connection, Guid volumeId, string relativePath)
    {
        using var command = connection.Command(
            $"SELECT {RowColumns} FROM Assets WHERE VolumeId = @volume AND RelativePath = @path;");
        using var reader = command.With("@volume", volumeId.ToDbText()).With("@path", relativePath).ExecuteReader();
        return reader.Read() ? ReadRow(reader) : null;
    }

    /// <summary>Other assets on the same volume with the same content, missing ones first.</summary>
    public static List<AssetRow> FindByHash(SqliteConnection connection, Guid volumeId, byte[] contentHash, long exceptAssetId)
    {
        using var command = connection.Command(
            $"""
             SELECT {RowColumns} FROM Assets
             WHERE ContentHash = @hash AND VolumeId = @volume AND AssetId <> @except
             ORDER BY IsMissing DESC, AssetId;
             """);
        using var reader = command
            .With("@hash", contentHash).With("@volume", volumeId.ToDbText()).With("@except", exceptAssetId).ExecuteReader();

        var rows = new List<AssetRow>();
        while (reader.Read())
        {
            rows.Add(ReadRow(reader));
        }

        return rows;
    }

    /// <summary>Assets waiting for the hash stage: new or changed, or a previous attempt could not read the file.</summary>
    public static List<long> ListAwaitingHash(SqliteConnection connection)
    {
        using var command = connection.Command(
            """
            SELECT AssetId FROM Assets
            WHERE IsMissing = 0 AND (PipelineState = 0 OR (PipelineState = 100 AND ContentHash IS NULL))
            ORDER BY AssetId;
            """);
        using var reader = command.ExecuteReader();

        var ids = new List<long>();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }

    /// <summary>
    /// Stores the hash of <paramref name="hashed"/>. When <paramref name="relinkTo"/> is given,
    /// the file is the new location of that asset: the older row keeps its id (and with it
    /// everything later stages produced) and takes over the new path, and the row created
    /// for the new path is dropped.
    /// </summary>
    public static HashOutcome CompleteHash(
        SqliteConnection connection, SqliteTransaction transaction, AssetRow hashed, byte[] contentHash, AssetRow? relinkTo)
    {
        using (var update = connection.Command(
            """
            UPDATE Assets SET ContentHash = @hash, PipelineState = 1, FailureReason = NULL
            WHERE AssetId = @id AND RelativePath = @path AND FileSizeBytes = @size AND FileModifiedUtc = @modified AND IsMissing = 0;
            """,
            transaction))
        {
            var updated = update
                .With("@hash", contentHash).With("@id", hashed.AssetId).With("@path", hashed.RelativePath)
                .With("@size", hashed.FileSizeBytes).With("@modified", hashed.FileModifiedUtc).ExecuteNonQuery();
            if (updated == 0)
            {
                return HashOutcome.Stale;
            }
        }

        if (relinkTo is null)
        {
            return HashOutcome.Hashed;
        }

        // The candidate was read outside this transaction; make sure it is still the same row.
        var current = Get(connection, relinkTo.AssetId, transaction);
        if (current is null || current.RelativePath != relinkTo.RelativePath ||
            current.ContentHash is null || !current.ContentHash.AsSpan().SequenceEqual(contentHash))
        {
            return HashOutcome.Hashed;
        }

        using (var delete = connection.Command("DELETE FROM Assets WHERE AssetId = @id;", transaction))
        {
            delete.With("@id", hashed.AssetId).ExecuteNonQuery();
        }

        using var relink = connection.Command(
            """
            UPDATE Assets
            SET RelativePath = @path, FileSizeBytes = @size, FileModifiedUtc = @modified, MediaType = @media, IsMissing = 0
            WHERE AssetId = @id;
            """,
            transaction);
        relink.With("@path", hashed.RelativePath).With("@size", hashed.FileSizeBytes).With("@modified", hashed.FileModifiedUtc)
            .With("@media", hashed.MediaType).With("@id", relinkTo.AssetId).ExecuteNonQuery();

        return HashOutcome.Relinked;
    }

    /// <summary>Assets waiting for a thumbnail, and failed ones that are worth another try.</summary>
    /// <param name="decodable">Media types this machine can decode now; a codec may have been installed since the failure.</param>
    public static List<long> ListAwaitingThumbnail(SqliteConnection connection, IReadOnlySet<string> decodable)
    {
        using var command = connection.Command(
            """
            SELECT AssetId, PipelineState, MediaType, FailureReason FROM Assets
            WHERE IsMissing = 0 AND ContentHash IS NOT NULL
              AND (PipelineState = 1 OR (PipelineState = 100 AND FailureReason LIKE 'thumbnail: %'))
            ORDER BY AssetId;
            """);
        using var reader = command.ExecuteReader();

        var ids = new List<long>();
        while (reader.Read())
        {
            var retry = reader.GetInt64(1) == (long)PipelineState.Hashed ||
                ThumbnailFailure.IsWorthRetrying(reader.GetNullableString(3), decodable.Contains(reader.GetString(2)));
            if (retry)
            {
                ids.Add(reader.GetInt64(0));
            }
        }

        return ids;
    }

    /// <summary>Stores what one decode found and makes the asset browsable.</summary>
    /// <returns>False when the asset changed while it was being decoded.</returns>
    public static bool CompleteThumbnail(
        SqliteConnection connection, SqliteTransaction transaction, long assetId, byte[] contentHash, DecodedImage image)
    {
        using var command = connection.Command(
            """
            UPDATE Assets
            SET PipelineState = 2, FailureReason = NULL,
                CapturedAt = @captured, CapturedAtOffsetMinutes = @offset,
                CameraMake = @make, CameraModel = @model, LensModel = @lens,
                Width = @width, Height = @height, Orientation = @orientation,
                Latitude = @latitude, Longitude = @longitude
            WHERE AssetId = @id AND ContentHash = @hash AND PipelineState IN (1, 100) AND IsMissing = 0;
            """,
            transaction);

        var metadata = image.Metadata;
        return command
            .With("@captured", metadata.CapturedAt?.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))
            .With("@offset", metadata.OffsetMinutes)
            .With("@make", metadata.CameraMake)
            .With("@model", metadata.CameraModel)
            .With("@lens", metadata.LensModel)
            .With("@width", image.Width)
            .With("@height", image.Height)
            .With("@orientation", metadata.Orientation)
            .With("@latitude", metadata.Latitude)
            .With("@longitude", metadata.Longitude)
            .With("@id", assetId)
            .With("@hash", contentHash)
            .ExecuteNonQuery() == 1;
    }

    /// <summary>
    /// Makes an asset browsable from another asset with the same content: a duplicate needs
    /// neither a decode nor a second thumbnail.
    /// </summary>
    /// <returns>False when no other asset with this content has been through the stage.</returns>
    public static bool CopyThumbnailed(SqliteConnection connection, SqliteTransaction transaction, long assetId, byte[] contentHash)
    {
        using var command = connection.Command(
            """
            UPDATE Assets
            SET PipelineState = 2, FailureReason = NULL,
                (CapturedAt, CapturedAtOffsetMinutes, CameraMake, CameraModel, LensModel, Width, Height, Orientation, Latitude, Longitude) =
                (SELECT CapturedAt, CapturedAtOffsetMinutes, CameraMake, CameraModel, LensModel, Width, Height, Orientation, Latitude, Longitude
                 FROM Assets WHERE ContentHash = @hash AND PipelineState IN (2, 3) AND AssetId <> @id ORDER BY AssetId LIMIT 1)
            WHERE AssetId = @id AND ContentHash = @hash AND PipelineState IN (1, 100) AND IsMissing = 0
              AND EXISTS (SELECT 1 FROM Assets WHERE ContentHash = @hash AND PipelineState IN (2, 3) AND AssetId <> @id);
            """,
            transaction);
        return command.With("@id", assetId).With("@hash", contentHash).ExecuteNonQuery() == 1;
    }

    /// <summary>
    /// Sends assets back to the thumbnail stage because their cached file is gone. Asking
    /// again while they are already queued changes nothing.
    /// </summary>
    /// <returns>
    /// The volumes holding a file the thumbnail could be made from again (hashed, not failed,
    /// not missing), and how many assets were newly queued. No volumes means this content
    /// has no thumbnail to offer.
    /// </returns>
    public static (List<Guid> Volumes, int Requeued) RequeueThumbnails(
        SqliteConnection connection, SqliteTransaction transaction, byte[] contentHash)
    {
        int requeued;
        using (var update = connection.Command(
            "UPDATE Assets SET PipelineState = 1 WHERE ContentHash = @hash AND PipelineState IN (2, 3);", transaction))
        {
            requeued = update.With("@hash", contentHash).ExecuteNonQuery();
        }

        using var command = connection.Command(
            "SELECT DISTINCT VolumeId FROM Assets WHERE ContentHash = @hash AND PipelineState IN (1, 2, 3) AND IsMissing = 0;", transaction);
        using var reader = command.With("@hash", contentHash).ExecuteReader();

        var volumes = new List<Guid>();
        while (reader.Read())
        {
            volumes.Add(Guid.Parse(reader.GetString(0)));
        }

        return (volumes, requeued);
    }

    /// <summary>The identifiers of a stretch of the catalog, in the order of <see cref="List"/>.</summary>
    public static long[] ListIds(SqliteConnection connection, int skip, int take, SqliteTransaction? transaction = null)
    {
        // The same ORDER BY as List, word for word, so that a place here is the same place there.
        using var command = connection.Command(
            $"SELECT AssetId FROM Assets WHERE {PairStore.Shown} ORDER BY COALESCE(CapturedAt, FirstSeenUtc) DESC, AssetId DESC LIMIT @take OFFSET @skip;", transaction);
        using var reader = command.With("@take", take).With("@skip", skip).ExecuteReader();
        var ids = new List<long>();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }

        return [.. ids];
    }

    /// <summary>
    /// How many photos the list has, and a mark that is another one whenever the list is: a
    /// photo joined or left it (the count, the sum of identifiers), or one moved in it (the sum
    /// of what they are ordered by, to the millisecond). Reads every row once.
    /// </summary>
    public static (long Count, string Mark) ListMark(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        // Each time is taken modulo a prime before it is added: the sum of 100,000 whole times in milliseconds does not fit.
        using var command = connection.Command(
            $"""
            SELECT COUNT(*), IFNULL(SUM(AssetId), 0),
                   IFNULL(SUM(CAST(julianday(COALESCE(CapturedAt, FirstSeenUtc)) * 86400000 AS INTEGER) % 1000000007), 0)
            FROM Assets WHERE {PairStore.Shown};
            """, transaction);
        using var reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), string.Create(CultureInfo.InvariantCulture, $"{reader.GetInt64(0)}.{reader.GetInt64(1)}.{reader.GetInt64(2)}"));
    }

    /// <summary>The place a photo has in the list <see cref="List"/> pages, counted from 0, or null when the library does not hold it.</summary>
    public static long? PlaceOf(SqliteConnection connection, long assetId, SqliteTransaction? transaction = null)
    {
        // The photos before it: the same order as List, said as a comparison.
        // A file behind another has no place: the list holds the photo it is behind.
        using var command = connection.Command(
            """
            SELECT (SELECT COUNT(*) FROM Assets a
                    WHERE a.PairedWith IS NULL AND (COALESCE(a.CapturedAt, a.FirstSeenUtc), a.AssetId) > (COALESCE(p.CapturedAt, p.FirstSeenUtc), p.AssetId))
            FROM Assets p WHERE p.AssetId = @id AND p.PairedWith IS NULL;
            """, transaction);
        return command.With("@id", assetId).ExecuteScalar() is long place ? place : null;
    }

    /// <summary>The photos with these identifiers, in the order asked. One the library does not hold is left out.</summary>
    public static List<AssetListing> ListByIds(SqliteConnection connection, IReadOnlyList<long> ids)
    {
        var found = new Dictionary<long, AssetListing>(ids.Count);
        if (ids.Count > 0)
        {
            // Whole numbers written by this code, so they are put in the text and not bound one by one.
            using var command = connection.Command(
                $"SELECT {ListingColumns} FROM Assets WHERE AssetId IN ({string.Join(',', ids.Select(id => id.ToString(CultureInfo.InvariantCulture)))});");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var listing = ReadListing(reader);
                found[listing.AssetId] = listing;
            }
        }

        return [.. ids.Distinct().Where(found.ContainsKey).Select(id => found[id])];
    }

    /// <summary>A page of the catalog, newest first. Assets without a capture time sort by when they were first seen.</summary>
    public static List<AssetListing> List(SqliteConnection connection, int skip, int take) => List(connection, skip, take, long.MaxValue, null);

    /// <param name="total">How many photos the list has, when that is known: a page in its second half is then read from the end, which passes over fewer.</param>
    public static List<AssetListing> List(SqliteConnection connection, int skip, int take, long total, SqliteTransaction? transaction)
    {
        var end = Math.Min((long)skip + take, total);
        var fromEnd = total != long.MaxValue && total - end < skip;
        var (first, length) = fromEnd ? (total - end, Math.Max(0, end - skip)) : (skip, take);
        var order = fromEnd ? "ASC" : "DESC";

        // The ORDER BY and the WHERE must stay word for word what IX_Assets_Browse indexes, or
        // every page sorts the whole table.
        using var command = connection.Command(
            $"""
            SELECT {ListingColumns}
            FROM Assets
            WHERE {PairStore.Shown}
            ORDER BY COALESCE(CapturedAt, FirstSeenUtc) {order}, AssetId {order}
            LIMIT @take OFFSET @skip;
            """, transaction);
        using var reader = command.With("@take", length).With("@skip", first).ExecuteReader();

        var assets = new List<AssetListing>();
        while (reader.Read())
        {
            assets.Add(ReadListing(reader));
        }

        if (fromEnd)
        {
            assets.Reverse();
        }

        return assets;
    }

    /// <summary>
    /// A camera's name as a person sees it, from the two columns that hold it. Word for word
    /// what IX_Assets_Filter indexes, or a filter reads every row it passes.
    /// </summary>
    internal const string CameraName =
        "CASE WHEN CameraModel IS NULL THEN CameraMake " +
        "WHEN CameraMake IS NULL OR lower(substr(CameraModel, 1, length(CameraMake))) = lower(CameraMake) THEN CameraModel " +
        "ELSE CameraMake || ' ' || CameraModel END";

    /// <summary>
    /// The ids of every asset a filter lets through, in the order of <see cref="List"/>. All of the
    /// filter but its area and group: those are the business of <see cref="FilteredLists"/>.
    /// </summary>
    public static long[] ListFiltered(SqliteConnection connection, PhotoFilter filter)
    {
        using var command = FilteredCommand(connection, filter);
        var ids = new List<long>();
        command.EachRow(row => ids.Add(SQLitePCL.raw.sqlite3_column_int64(row, 0)));
        return [.. ids];
    }

    internal static SqliteCommand FilteredCommand(SqliteConnection connection, PhotoFilter filter)
    {
        // The index is named because, left to choose, SQLite takes the one on volume and path
        // for a volume or a folder, and then reads and sorts every row it finds. This one holds
        // all that is asked about, so no row is read whatever the filters are (design 8.5). With
        // nothing asked, the grid's own index has the same order and is a third as long a read.
        const string Taken = "COALESCE(CapturedAt, FirstSeenUtc)";
        var command = connection.CreateCommand();
        var sql = new System.Text.StringBuilder("SELECT AssetId FROM Assets INDEXED BY " +
            (filter == PhotoFilter.None ? "IX_Assets_Browse" : "IX_Assets_Filter") + " WHERE " + PairStore.Shown);

        // One parameter for each choice: the text holds only their numbers, never a value.
        string In(string name, IEnumerable<string> values) =>
            string.Join(", ", values.Select((value, i) =>
            {
                var parameter = string.Create(CultureInfo.InvariantCulture, $"@{name}{i}");
                command.With(parameter, value);
                return parameter;
            }));

        if (filter.Volumes.Count > 0)
        {
            sql.Append(" AND VolumeId IN (" + In("volume", filter.Volumes.Select(volume => volume.ToDbText())) + ")");
        }

        if (filter.Folder is { } folder && VolumeStore.PathRange(folder) is { } range)
        {
            sql.Append(" AND RelativePath >= @pathFrom AND RelativePath < @pathTo");
            command.With("@pathFrom", range.From).With("@pathTo", range.To);
        }

        if (filter.Cameras.Count > 0)
        {
            sql.Append(" AND " + CameraName + " IN (" + In("camera", filter.Cameras) + ")");
        }

        if (filter.FileTypes.Count > 0)
        {
            var anyRaw = filter.FileTypes.Contains(PhotoFilter.AnyRaw) ? "(MediaType >= 'raw:' AND MediaType < 'raw;') OR " : "";     // ';' follows ':'
            var types = In("type", filter.FileTypes);

            // A pair is found by either of its files: the photo shown, or a RAW that is behind it.
            var behind = "AssetId IN (SELECT PairedWith FROM Assets INDEXED BY IX_Assets_Behind WHERE PairedWith IS NOT NULL AND (" + anyRaw + "MediaType IN (" + types + ")))";
            sql.Append(" AND (" + anyRaw + "MediaType IN (" + types + ") OR " + behind + ")");
        }

        if (filter.CapturedFrom is not null || filter.CapturedTo is not null)
        {
            sql.Append(" AND CapturedAt IS NOT NULL");
        }

        if (filter.CapturedFrom is { } from)
        {
            sql.Append(" AND " + Taken + " >= @from");
            command.With("@from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (filter.CapturedTo is { } to)
        {
            // Up to the last moment of the day: '~' sorts after every digit.
            sql.Append(" AND " + Taken + " <= @to");
            command.With("@to", to.ToString("yyyy-MM-dd'T~'", CultureInfo.InvariantCulture));
        }

        if (filter.Album is { } album)
        {
            // The photos of the album whose file is there (or on a drive that is away); one whose file is nowhere is remembered and not shown.
            sql.Append(" AND AssetId IN (" + AlbumStore.Present + ")");
            command.With("@album", album);
        }

        if (filter.Tags.Count > 0)
        {
            sql.Append(" AND " + TagStore.With(filter.Tags));
        }

        command.CommandText = sql.Append(" ORDER BY " + Taken + " DESC, AssetId DESC;").ToString();
        return command;
    }

    /// <summary>The cameras and file types there are photos of.</summary>
    public static FilterChoices ListFilterChoices(SqliteConnection connection)
    {
        List<string> Distinct(string column)
        {
            using var command = connection.Command(
                $"SELECT DISTINCT {column} FROM Assets INDEXED BY IX_Assets_Filter WHERE {PairStore.Shown};");
            using var reader = command.ExecuteReader();
            var values = new List<string>();
            while (reader.Read())
            {
                if (reader.GetNullableString(0) is { } value)
                {
                    values.Add(value);
                }
            }

            values.Sort(StringComparer.OrdinalIgnoreCase);
            return values;
        }

        // The kinds of file behind a photo are kinds to choose too: a pair is found by either of its files.
        var types = Distinct("MediaType");
        using (var behind = connection.Command("SELECT DISTINCT MediaType FROM Assets INDEXED BY IX_Assets_Behind WHERE PairedWith IS NOT NULL;"))
        {
            using var reader = behind.ExecuteReader();
            while (reader.Read())
            {
                if (!types.Contains(reader.GetString(0)))
                {
                    types.Add(reader.GetString(0));
                }
            }
        }

        types.Sort(StringComparer.OrdinalIgnoreCase);
        return new FilterChoices(Distinct(CameraName), types);
    }

    /// <summary>The names of the folders directly inside a folder that have photos in them, or below them.</summary>
    /// <param name="folder">Relative to the volume; empty for its top level.</param>
    public static List<string> ListSubfolders(SqliteConnection connection, Guid volumeId, string folder)
    {
        // Lengths are taken by SQLite, which counts characters where .NET counts UTF-16 units.
        using var command = connection.CreateCommand();
        command.With("@volume", volumeId.ToDbText()).With("@inside", folder.Length == 0 ? string.Empty : folder + '\\');
        var within = string.Empty;
        if (VolumeStore.PathRange(folder) is { } range)
        {
            within = " AND RelativePath >= @from AND RelativePath < @to";
            command.With("@from", range.From).With("@to", range.To);
        }

        command.CommandText =
            $"""
            SELECT DISTINCT substr(Rest, 1, instr(Rest, '\') - 1)
            FROM (SELECT substr(RelativePath, length(@inside) + 1) AS Rest FROM Assets WHERE VolumeId = @volume{within})
            WHERE instr(Rest, '\') > 0;
            """;
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }

    /// <summary>One asset as the browse API shows it, or null.</summary>
    public static AssetListing? GetListing(SqliteConnection connection, long assetId)
    {
        using var command = connection.Command($"SELECT {ListingColumns} FROM Assets WHERE AssetId = @id;");
        using var reader = command.With("@id", assetId).ExecuteReader();
        return reader.Read() ? ReadListing(reader) : null;
    }

    /// <summary>Several assets as the browse API shows them, by id. Ids the catalog no longer has are simply absent.</summary>
    public static Dictionary<long, AssetListing> GetListings(SqliteConnection connection, IReadOnlyCollection<long> assetIds)
    {
        var found = new Dictionary<long, AssetListing>(assetIds.Count);
        if (assetIds.Count == 0)
        {
            return found;
        }

        // The ids are numbers of ours, written out as numbers: nothing from a request reaches the SQL text.
        using var command = connection.Command(
            $"SELECT {ListingColumns} FROM Assets WHERE AssetId IN ({string.Join(',', assetIds.Select(id => id.ToString(CultureInfo.InvariantCulture)))});");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var listing = ReadListing(reader);
            found[listing.AssetId] = listing;
        }

        return found;
    }

    /// <summary>How many photos the catalog holds under a watched folder: as the grid counts them, a RAW and its JPEG once.</summary>
    public static long CountUnder(SqliteConnection connection, Guid volumeId, string relativeRoot)
    {
        // From the filters' index, which holds the shown photos with their drive and path: the table itself is not read.
        using var command = connection.Command($"SELECT COUNT(*) FROM Assets INDEXED BY IX_Assets_Filter WHERE {PairStore.Shown} AND VolumeId = @volume");
        command.With("@volume", volumeId.ToDbText());
        if (VolumeStore.PathRange(relativeRoot) is { } range)
        {
            command.CommandText += " AND RelativePath >= @from AND RelativePath < @to";
            command.With("@from", range.From).With("@to", range.To);
        }

        return (long)command.ExecuteScalar()!;
    }

    private const string ListingColumns =
        """
        AssetId, VolumeId, RelativePath, MediaType, ContentHash, PipelineState, FailureReason, IsMissing,
        CapturedAt, CapturedAtOffsetMinutes, CameraMake, CameraModel, LensModel, Width, Height, Latitude, Longitude,
        FileSizeBytes
        """;

    private static AssetListing ReadListing(SqliteDataReader reader) => new(

                reader.GetInt64(0),
                Guid.Parse(reader.GetString(1)),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<byte[]>(4),
                (PipelineState)reader.GetInt64(5),
                reader.GetNullableString(6),
                reader.GetInt64(7) != 0,
                reader.GetNullableString(8),
                (int?)reader.GetNullableInt64(9),
                reader.GetNullableString(10),
                reader.GetNullableString(11),
                reader.GetNullableString(12),
                (int?)reader.GetNullableInt64(13),
                (int?)reader.GetNullableInt64(14),
                reader.IsDBNull(15) ? null : reader.GetDouble(15),
                reader.IsDBNull(16) ? null : reader.GetDouble(16),
                reader.GetInt64(17));

    /// <summary>
    /// What makes a file one of a group of identical files: it is there, it has been hashed,
    /// and it is not empty. Every empty file has the same hash, and a photo of no bytes is a
    /// file that failed, not a copy of every other one that did. A file on a drive that is
    /// away still counts; one that has gone from its drive does not.
    /// </summary>
    private const string CanBeCopy = "IsMissing = 0 AND ContentHash IS NOT NULL AND FileSizeBytes > 0";

    // By size as well as by hash: files of different sizes are never identical, whatever a hash says.
    // Internal for the test that this is answered from IX_Assets_Copies.
    internal const string DuplicateGroups =
        $"SELECT ContentHash, FileSizeBytes, COUNT(*) AS Copies, SUM(AssetId) AS Ids FROM Assets WHERE {CanBeCopy} GROUP BY ContentHash, FileSizeBytes HAVING COUNT(*) > 1";

    /// <summary>
    /// How many groups of identical files there are, the files beyond the first of each, and
    /// the space those take. <c>Mark</c> is the sum of the identifiers of every file in a group:
    /// with the other three it stands for which files are grouped, so that a list read a page
    /// at a time can tell that the groups changed between two pages (DuplicatePage.Revision).
    /// A group that goes while another of the same size comes leaves the three as they were, and not this.
    /// </summary>
    public static (long Groups, long ExtraFiles, long ExtraBytes, long Mark) CountDuplicates(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command(
            $"SELECT COUNT(*), COALESCE(SUM(Copies - 1), 0), COALESCE(SUM((Copies - 1) * FileSizeBytes), 0), COALESCE(SUM(Ids), 0) FROM ({DuplicateGroups});", transaction);
        using var reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3));
    }

    /// <summary>
    /// A page of the groups of identical files, those whose extra copies take the most space
    /// first, each with its files by volume and path and when each was last changed. Give it
    /// the transaction the totals are read in, so that the two describe one moment.
    /// </summary>
    public static List<List<(AssetListing File, string Modified)>> ListDuplicates(
        SqliteConnection connection, int skip, int take, SqliteTransaction? transaction = null)
    {
        var page = new List<(byte[] Hash, long Size)>();
        using (var groups = connection.Command(
            $"{DuplicateGroups} ORDER BY (COUNT(*) - 1) * FileSizeBytes DESC, ContentHash LIMIT @take OFFSET @skip;", transaction))
        {
            using var reader = groups.With("@take", take).With("@skip", skip).ExecuteReader();
            while (reader.Read())
            {
                page.Add((reader.GetFieldValue<byte[]>(0), reader.GetInt64(1)));
            }
        }

        var listed = new List<List<(AssetListing, string)>>(page.Count);
        using var files = connection.Command(
            $"SELECT {ListingColumns}, FileModifiedUtc FROM Assets WHERE ContentHash = @hash AND FileSizeBytes = @size AND {CanBeCopy} ORDER BY VolumeId, RelativePath;", transaction);
        var hash = files.CreateParameter();
        hash.ParameterName = "@hash";
        files.Parameters.Add(hash);
        var size = files.CreateParameter();
        size.ParameterName = "@size";
        files.Parameters.Add(size);
        foreach (var group in page)
        {
            (hash.Value, size.Value) = (group.Hash, group.Size);
            var copies = new List<(AssetListing, string)>();
            using var reader = files.ExecuteReader();
            while (reader.Read())
            {
                copies.Add((ReadListing(reader), reader.GetString(18)));
            }

            // Without a transaction a file can go between the two readings. What is then one file is not a group.
            if (copies.Count > 1)
            {
                listed.Add(copies);
            }
        }

        return listed;
    }

    /// <summary>Records that a stage could not process the asset. The run carries on with the next one.</summary>
    public static void SetFailed(SqliteConnection connection, SqliteTransaction transaction, long assetId, string reason)
    {
        using var command = connection.Command(
            "UPDATE Assets SET PipelineState = 100, FailureReason = @reason WHERE AssetId = @id;", transaction);
        command.With("@reason", reason).With("@id", assetId).ExecuteNonQuery();
    }

    /// <summary>
    /// Photos in the catalog, a pair once. Every page of the grid asks, so this is the plain
    /// count SQLite answers from an index, not <see cref="Count"/>, which reads every row.
    /// </summary>
    public static long CountAll(SqliteConnection connection) => CountAll(connection, null);

    public static long CountAll(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.Command($"SELECT COUNT(*) FROM Assets WHERE {PairStore.Shown};", transaction);
        return (long)command.ExecuteScalar()!;
    }

    public static CatalogCounts Count(SqliteConnection connection)
    {
        using var command = connection.Command(
            """
            SELECT IFNULL(SUM(PairedWith IS NULL), 0),
                   IFNULL(SUM(IsMissing), 0),
                   IFNULL(SUM(IsMissing = 0 AND PipelineState = 0), 0),
                   IFNULL(SUM(PipelineState = 100), 0),
                   IFNULL(SUM(PairedWith IS NULL AND PipelineState IN (2, 3)), 0),
                   IFNULL(SUM(PairedWith IS NULL AND PipelineState = 3), 0)
            FROM Assets;
            """);
        using var reader = command.ExecuteReader();
        reader.Read();
        return new CatalogCounts(
            reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5));
    }

    private static AssetRow ReadRow(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        Guid.Parse(reader.GetString(1)),
        reader.GetString(2),
        reader.GetInt64(3),
        reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetFieldValue<byte[]>(5),
        reader.GetString(6),
        (PipelineState)reader.GetInt64(7),
        reader.GetNullableString(8),
        reader.GetInt64(9) != 0);
}
