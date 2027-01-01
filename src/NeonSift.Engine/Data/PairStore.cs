using System.Globalization;
using Microsoft.Data.Sqlite;
using NeonSift.Engine.Ingestion;

namespace NeonSift.Engine.Data;

/// <summary>A file kept behind the photo that is shown for it.</summary>
internal sealed record BehindFile(long AssetId, string RelativePath, string MediaType, long FileSizeBytes, bool IsMissing, double? Latitude = null, double? Longitude = null);

/// <summary>
/// RAW+JPEG pairs (F2.2, #175): a RAW file with a JPEG or HEIF of the same name in the same
/// folder is one photo with it. The JPEG or HEIF is the one shown, and the RAW's row says so
/// in <c>Assets.PairedWith</c>; every list and count of photos is of the rows where that is
/// NULL (<see cref="Shown"/>). The rule is in <see cref="Refresh"/> and in design 8.5.
/// </summary>
internal static class PairStore
{
    /// <summary>What makes a row a photo that is listed. Word for word what the indexes of migration 014 say.</summary>
    internal const string Shown = "PairedWith IS NULL";

    /// <summary>The files that are behind another, as a query of their <c>AssetId</c>, read from an index of their own.</summary>
    internal const string Behind = "SELECT AssetId FROM Assets INDEXED BY IX_Assets_Behind WHERE PairedWith IS NOT NULL";

    /// <summary>A file a camera made to be looked at: the one of a pair that is shown.</summary>
    internal static bool IsShownKind(string mediaType) => mediaType is "jpeg" or "heif";

    internal static bool IsRaw(string mediaType) => mediaType.StartsWith("raw:", StringComparison.Ordinal);

    /// <summary>
    /// What two files must share to be a pair: the drive, the folder and the name up to its
    /// last dot, whatever the case of its letters. <c>IMG.RW2.jpg</c> is named <c>IMG.RW2</c>,
    /// so it is not the JPEG of <c>IMG.RW2</c>, whose name is <c>IMG</c>.
    /// </summary>
    internal static string NameOf(string volumeId, string relativePath)
    {
        var dot = relativePath.LastIndexOf('.');
        var named = dot > relativePath.AsSpan().LastIndexOfAny('\\', '/') ? relativePath.AsSpan(0, dot) : relativePath.AsSpan();
        return string.Concat(volumeId, "|", named);
    }

    /// <summary>
    /// Puts every RAW file behind the JPEG or HEIF it belongs to, and sets free every one that
    /// no longer has one. The whole catalog is read and only what differs is written, so it
    /// may be asked at any time and in any order of events: after files were found, renamed,
    /// lost or found again.
    /// <list type="bullet">
    /// <item>The shown file is a JPEG, or a HEIF when there is no JPEG; of two the one seen first. It has to be there and readable: one that is missing or failed hides nothing.</item>
    /// <item>Every RAW of that name is behind it, of whatever format, also one whose file is missing.</item>
    /// <item>RAW files with no such file beside them are photos of their own, each one.</item>
    /// </list>
    /// A RAW newly put behind a file shares its albums and tags with it, both ways: what a
    /// person did with either was done with the photo.
    /// </summary>
    /// <returns>How many rows changed.</returns>
    public static int Refresh(SqliteConnection connection, SqliteTransaction transaction) => Refresh(connection, transaction, CancellationToken.None);

    /// <inheritdoc cref="Refresh(SqliteConnection, SqliteTransaction)"/>
    /// <param name="cancellationToken">Looked at every thousand rows written: the first time over a large catalog takes seconds, and the engine may be closing. Nothing is kept of a pass that is given up.</param>
    public static int Refresh(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var shown = new Dictionary<string, (int Rank, long AssetId)>(StringComparer.OrdinalIgnoreCase);
        var raws = new List<(string Name, long AssetId, long? Now)>();
        var stray = new List<long>();
        using (var command = connection.Command(
            """
            SELECT AssetId, VolumeId, RelativePath, MediaType, IsMissing, PipelineState, PairedWith FROM Assets
            WHERE MediaType IN ('jpeg', 'heif') OR (MediaType >= 'raw:' AND MediaType < 'raw;') OR PairedWith IS NOT NULL;
            """, transaction))
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var (id, type) = (reader.GetInt64(0), reader.GetString(3));
                long? now = reader.IsDBNull(6) ? null : reader.GetInt64(6);
                if (IsRaw(type))
                {
                    raws.Add((NameOf(reader.GetString(1), reader.GetString(2)), id, now));
                    continue;
                }

                if (now is not null)
                {
                    stray.Add(id);      // behind another, and not a RAW: nothing puts it there, and nothing leaves it there
                }

                if (IsShownKind(type) && reader.GetInt64(4) == 0 && reader.GetInt64(5) != (long)PipelineState.Failed)
                {
                    var name = NameOf(reader.GetString(1), reader.GetString(2));
                    var rank = (type == "jpeg" ? 0 : 1, id);
                    if (!shown.TryGetValue(name, out var best) || rank.CompareTo(best) < 0)
                    {
                        shown[name] = rank;
                    }
                }
            }
        }

        using var set = connection.Command("UPDATE Assets SET PairedWith = @shown WHERE AssetId = @id;", transaction);
        var (to, row) = (set.Parameters.Add("@shown", SqliteType.Integer), set.Parameters.Add("@id", SqliteType.Integer));
        var changed = 0;
        foreach (var id in stray)
        {
            (to.Value, row.Value) = (DBNull.Value, id);
            changed += set.ExecuteNonQuery();
        }

        foreach (var (name, id, now) in raws)
        {
            long? wanted = shown.TryGetValue(name, out var best) ? best.AssetId : null;
            if (wanted == now)
            {
                continue;
            }

            (to.Value, row.Value) = ((object?)wanted ?? DBNull.Value, id);
            changed += set.ExecuteNonQuery();
            if (changed % 1000 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        Share(connection, transaction);
        return changed;
    }

    /// <summary>
    /// What any file of a pair is in or under, every file of it is: its albums and its tags. A
    /// pair is one photo, and whichever of its files is shown next must still be where the
    /// person put the photo. Over every pair and every time, not only as a pair forms: a mark
    /// can reach one file later, when a lost photo is found again
    /// (<see cref="MarkedPhotoStore.Reattach"/>) or a file of albums and tags is read in, and
    /// one RAW of several may have been somewhere the others were not.
    /// </summary>
    /// <returns>How many memberships were added.</returns>
    public static int Share(SqliteConnection connection, SqliteTransaction transaction)
    {
        // Only a file that is in an album or under a tag gives the others of its pair a mark.
        const string Used = "(EXISTS (SELECT 1 FROM AlbumPhotos WHERE PhotoId = m.PhotoId) OR EXISTS (SELECT 1 FROM PhotoTags WHERE PhotoId = m.PhotoId))";
        const string Pairs = "FROM Assets b INDEXED BY IX_Assets_Behind";
        var added = 0;
        foreach (var sql in new[]
        {
            // The shown file is marked when a file behind it is used; then the files behind a used shown file. In
            // that order, so that of two RAW files the second gets what only the first was in.
            $"""
             INSERT INTO MarkedPhotos (AssetId, VolumeId, RelativePath, ContentHash)
             SELECT s.AssetId, s.VolumeId, s.RelativePath, s.ContentHash
             {Pairs} JOIN MarkedPhotos m ON m.AssetId = b.AssetId JOIN Assets s ON s.AssetId = b.PairedWith
             WHERE b.PairedWith IS NOT NULL AND {Used}
             ON CONFLICT (AssetId) DO NOTHING;
             """,
            $"""
             INSERT INTO AlbumPhotos (AlbumId, PhotoId, AddedUtc)
             SELECT p.AlbumId, s.PhotoId, p.AddedUtc
             {Pairs} JOIN MarkedPhotos m ON m.AssetId = b.AssetId JOIN AlbumPhotos p ON p.PhotoId = m.PhotoId JOIN MarkedPhotos s ON s.AssetId = b.PairedWith
             WHERE b.PairedWith IS NOT NULL
             ON CONFLICT DO NOTHING;
             """,
            $"""
             INSERT INTO PhotoTags (TagId, PhotoId)
             SELECT p.TagId, s.PhotoId
             {Pairs} JOIN MarkedPhotos m ON m.AssetId = b.AssetId JOIN PhotoTags p ON p.PhotoId = m.PhotoId JOIN MarkedPhotos s ON s.AssetId = b.PairedWith
             WHERE b.PairedWith IS NOT NULL
             ON CONFLICT DO NOTHING;
             """,
            $"""
             INSERT INTO MarkedPhotos (AssetId, VolumeId, RelativePath, ContentHash)
             SELECT b.AssetId, b.VolumeId, b.RelativePath, b.ContentHash
             {Pairs} JOIN MarkedPhotos m ON m.AssetId = b.PairedWith
             WHERE b.PairedWith IS NOT NULL AND {Used}
             ON CONFLICT (AssetId) DO NOTHING;
             """,
            $"""
             INSERT INTO AlbumPhotos (AlbumId, PhotoId, AddedUtc)
             SELECT p.AlbumId, h.PhotoId, p.AddedUtc
             {Pairs} JOIN MarkedPhotos m ON m.AssetId = b.PairedWith JOIN AlbumPhotos p ON p.PhotoId = m.PhotoId JOIN MarkedPhotos h ON h.AssetId = b.AssetId
             WHERE b.PairedWith IS NOT NULL
             ON CONFLICT DO NOTHING;
             """,
            $"""
             INSERT INTO PhotoTags (TagId, PhotoId)
             SELECT p.TagId, h.PhotoId
             {Pairs} JOIN MarkedPhotos m ON m.AssetId = b.PairedWith JOIN PhotoTags p ON p.PhotoId = m.PhotoId JOIN MarkedPhotos h ON h.AssetId = b.AssetId
             WHERE b.PairedWith IS NOT NULL
             ON CONFLICT DO NOTHING;
             """,
        })
        {
            using var command = connection.Command(sql, transaction);
            var rows = command.ExecuteNonQuery();
            added += sql.Contains("INTO MarkedPhotos", StringComparison.Ordinal) ? 0 : rows;
        }

        return added;
    }

    /// <summary>The files behind some photos, for putting them where their photo is put: in an album, under a tag.</summary>
    public static List<long> BehindOf(SqliteConnection connection, SqliteTransaction? transaction, IEnumerable<long> assetIds)
    {
        var behind = new List<long>();
        var asked = assetIds as IReadOnlyCollection<long> ?? [.. assetIds];
        if (asked.Count > 500)
        {
            // Many at once: every file that is behind another, read once from its index, in place of a question a photo.
            var wanted = asked as IReadOnlySet<long> ?? asked.ToHashSet();
            using var all = connection.Command("SELECT AssetId, PairedWith FROM Assets INDEXED BY IX_Assets_Behind WHERE PairedWith IS NOT NULL;", transaction);
            using var rows = all.ExecuteReader();
            while (rows.Read())
            {
                if (wanted.Contains(rows.GetInt64(1)))
                {
                    behind.Add(rows.GetInt64(0));
                }
            }

            return behind;
        }

        using var command = connection.Command("SELECT AssetId FROM Assets WHERE PairedWith = @id;", transaction);
        var id = command.Parameters.Add("@id", SqliteType.Integer);
        foreach (var assetId in asked)
        {
            id.Value = assetId;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                behind.Add(reader.GetInt64(0));
            }
        }

        return behind;
    }

    /// <summary>The photos that have a file of one of some kinds behind them: a pair is found by either of its files.</summary>
    /// <param name="fileTypes">As in <c>PhotoFilter.FileTypes</c>; <c>raw</c> is every kind of RAW.</param>
    public static HashSet<long> ShownWithKind(SqliteConnection connection, IReadOnlyList<string> fileTypes)
    {
        using var command = connection.CreateCommand();
        var names = fileTypes.Select((type, i) =>
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"@type{i}");
            command.With(name, type);
            return name;
        }).ToList();
        var anyRaw = fileTypes.Contains(NeonSift.Contracts.PhotoFilter.AnyRaw) ? "(MediaType >= 'raw:' AND MediaType < 'raw;') OR " : "";
        command.CommandText = $"SELECT PairedWith FROM Assets INDEXED BY IX_Assets_Behind WHERE PairedWith IS NOT NULL AND ({anyRaw}MediaType IN ({string.Join(", ", names)}));";
        using var reader = command.ExecuteReader();
        var shown = new HashSet<long>();
        while (reader.Read())
        {
            shown.Add(reader.GetInt64(0));
        }

        return shown;
    }

    /// <summary>The file a file is behind, or null when it is behind none (or there is no such file).</summary>
    public static long? ShownOf(SqliteConnection connection, long assetId)
    {
        using var command = connection.Command("SELECT PairedWith FROM Assets WHERE AssetId = @id;");
        return command.With("@id", assetId).ExecuteScalar() as long?;
    }

    /// <summary>Every file that is behind another, with the one it is behind: for a name that found the RAW, which is shown as its photo.</summary>
    public static Dictionary<long, long> ShownFor(SqliteConnection connection)
    {
        using var command = connection.Command("SELECT AssetId, PairedWith FROM Assets INDEXED BY IX_Assets_Behind WHERE PairedWith IS NOT NULL;");
        using var reader = command.ExecuteReader();
        var shown = new Dictionary<long, long>();
        while (reader.Read())
        {
            shown[reader.GetInt64(0)] = reader.GetInt64(1);
        }

        return shown;
    }

    /// <summary>The files behind each of some photos, by path; a photo with none is not in the answer.</summary>
    public static Dictionary<long, List<BehindFile>> FilesBehind(SqliteConnection connection, IReadOnlyCollection<long> assetIds)
    {
        var files = new Dictionary<long, List<BehindFile>>();
        if (assetIds.Count == 0)
        {
            return files;
        }

        // The ids are numbers of ours, written out as numbers: nothing from a request reaches the SQL text.
        using var command = connection.Command(
            $"""
            SELECT PairedWith, AssetId, RelativePath, MediaType, FileSizeBytes, IsMissing, Latitude, Longitude FROM Assets
            WHERE PairedWith IN ({string.Join(',', assetIds.Select(id => id.ToString(CultureInfo.InvariantCulture)))})
            ORDER BY RelativePath, AssetId;
            """);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!files.TryGetValue(reader.GetInt64(0), out var behind))
            {
                files[reader.GetInt64(0)] = behind = [];
            }

            behind.Add(new BehindFile(reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetInt64(4), reader.GetInt64(5) != 0,
                reader.IsDBNull(6) ? null : reader.GetDouble(6), reader.IsDBNull(7) ? null : reader.GetDouble(7)));
        }

        return files;
    }
}
