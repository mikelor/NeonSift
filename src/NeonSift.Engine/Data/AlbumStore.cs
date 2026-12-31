using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Data;

/// <summary>An album as stored, with what is counted for it.</summary>
/// <param name="Photos">Photos of it that have a row in the catalog now.</param>
/// <param name="CoverAssetId">The newest of them, or null for an empty album.</param>
internal sealed record AlbumRow(long AlbumId, string Name, DateTimeOffset CreatedUtc, long Photos, long? CoverAssetId);

/// <summary>
/// SQL for <c>Albums</c> and <c>AlbumPhotos</c>. An album holds marked photos
/// (<see cref="MarkedPhotoStore"/>), never rows of <c>Assets</c>: a marked photo outlives the
/// row, so the album keeps a photo whose folder was removed and added again. Everything here
/// that writes is for <see cref="CatalogDatabase.WriteDurablyAsync{T}"/>.
/// </summary>
internal static class AlbumStore
{
    /// <summary>
    /// The photos of album <c>@album</c> that it shows, as a query of their <c>AssetId</c>:
    /// those with a row in the catalog whose file is not gone. A photo on a drive that is away
    /// is shown (its row says nothing is missing); one whose file was deleted, or whose folder
    /// was removed, is remembered and shown again when the file is back. The one meaning of
    /// "in the album" for the count, the cover, the photo list and a search.
    /// </summary>
    // Said as "has a row, and is not one of the missing", which are few and have an index of
    // their own (010): the rows of Assets, which are wide, are then not read one by one for
    // every photo of the album (measure-albums in NeonSift.Benchmarks).
    internal const string Present =
        "SELECT m.AssetId FROM AlbumPhotos p JOIN MarkedPhotos m ON m.PhotoId = p.PhotoId " +
        "WHERE p.AlbumId = @album AND m.AssetId IS NOT NULL AND " + NotMissing;

    private const string NotMissing = "m.AssetId NOT IN (SELECT AssetId FROM Assets INDEXED BY IX_Assets_Missing WHERE IsMissing = 1)";

    // Counted from the photos the album shows, a pair once: both its files are in the album
    // (PairStore), and the one behind the other is not counted. Those are read from an index of
    // their own, once for a statement, as the missing are.
    private const string Columns =
        $"""
        a.AlbumId, a.Name, a.CreatedUtc,
        (SELECT COUNT(*) FROM AlbumPhotos p JOIN MarkedPhotos m ON m.PhotoId = p.PhotoId
         WHERE p.AlbumId = a.AlbumId AND m.AssetId IS NOT NULL AND {NotMissing} AND m.AssetId NOT IN ({PairStore.Behind}))
        """;

    /// <summary>Above this many photos an album's cover is looked for from the newest photo of the library down (<see cref="Cover"/>).</summary>
    internal const int ManyPhotos = 2000;

    // The newest photo the album shows, in the order the grid has. Two ways to the same photo.
    // For an album of few, its photos are sorted, which reads the row of each. For one of many
    // that would be tens of thousands of rows for one picture, so the library's own order is
    // walked from the newest photo until one is in the album, which for an album of many is soon.
    private static long? Cover(SqliteConnection connection, SqliteTransaction? transaction, long albumId, long photos)
    {
        if (photos == 0)
        {
            return null;
        }

        const string Taken = "COALESCE(CapturedAt, FirstSeenUtc)";
        using var command = connection.Command(
            photos > ManyPhotos
                ? $"SELECT AssetId FROM Assets INDEXED BY IX_Assets_Filter WHERE {PairStore.Shown} AND AssetId IN ({Present}) ORDER BY {Taken} DESC, AssetId DESC LIMIT 1;"
                : $"SELECT AssetId FROM Assets WHERE {PairStore.Shown} AND AssetId IN ({Present}) ORDER BY {Taken} DESC, AssetId DESC LIMIT 1;",
            transaction);
        return command.With("@album", albumId).ExecuteScalar() as long?;
    }

    // Names are compared here and not by SQLite, whose NOCASE knows the letters A to Z alone:
    // to it "Été" and "été" are two names. Letters are folded as Unicode has them, and a letter
    // written as one character or as a letter and an accent is the same letter.
    private static readonly StringComparer s_order = StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, ignoreCase: true);

    private static bool SameName(string one, string other) =>
        string.Equals(one.Normalize(), other.Normalize(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Every album, by name.</summary>
    // shortcut: all of them at once, each with a count and a cover that look through its
    // photos, and sorted here. Right for tens of albums (measure-albums gives the figures);
    // hundreds of large ones would want the counts kept and the list paged.
    public static List<AlbumRow> List(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command($"SELECT {Columns} FROM Albums a;", transaction);
        using var reader = command.ExecuteReader();
        var albums = new List<AlbumRow>();
        while (reader.Read())
        {
            albums.Add(Read(reader));
        }

        return [.. albums.Select(album => album with { CoverAssetId = Cover(connection, transaction, album.AlbumId, album.Photos) })
            .OrderBy(album => album.Name, s_order).ThenBy(album => album.AlbumId)];
    }

    /// <summary>The photos an album shows (<see cref="Present"/>), in no order. Empty for an album there is not.</summary>
    public static HashSet<long> AssetIds(SqliteConnection connection, long albumId)
    {
        using var command = connection.Command(Present + ";");
        using var reader = command.With("@album", albumId).ExecuteReader();
        var ids = new HashSet<long>();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }

    public static AlbumRow? Get(SqliteConnection connection, long albumId, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command($"SELECT {Columns} FROM Albums a WHERE a.AlbumId = @album;", transaction);
        using var reader = command.With("@album", albumId).ExecuteReader();
        return reader.Read() && Read(reader) is var album ? album with { CoverAssetId = Cover(connection, transaction, albumId, album.Photos) } : null;
    }

    private static AlbumRow Read(SqliteDataReader reader) => new(
        reader.GetInt64(0), reader.GetString(1), SqlExtensions.ParseDbTime(reader.GetString(2)), reader.GetInt64(3), null);

    /// <summary>Makes an album.</summary>
    /// <returns>Its id, or null when an album has that name already, whatever the case of its letters.</returns>
    public static long? Create(SqliteConnection connection, SqliteTransaction transaction, string name, DateTimeOffset now)
    {
        if (Named(connection, transaction, name) is not null)
        {
            return null;
        }

        // The id after the highest ever given (013), so no album gets the id of one that was deleted.
        using var command = connection.Command(
            "INSERT INTO Albums (AlbumId, Name, CreatedUtc) VALUES ((SELECT Highest + 1 FROM AlbumIdMark), @name, @now) RETURNING AlbumId;", transaction);
        return (long)command.With("@name", name).With("@now", now.ToDbText()).ExecuteScalar()!;
    }

    /// <summary>Gives an album another name. Its own name in other letters ("trip" to "Trip") is another name.</summary>
    /// <returns>Null when there is no such album; false when another album has the name.</returns>
    public static bool? Rename(SqliteConnection connection, SqliteTransaction transaction, long albumId, string name)
    {
        if (Get(connection, albumId, transaction) is null)
        {
            return null;
        }

        if (Named(connection, transaction, name) is { } other && other != albumId)
        {
            return false;
        }

        using var command = connection.Command("UPDATE Albums SET Name = @name WHERE AlbumId = @album;", transaction);
        command.With("@name", name).With("@album", albumId).ExecuteNonQuery();
        return true;
    }

    /// <summary>The album of a name, whatever the case of its letters; null when there is none.</summary>
    // Every name is read: there are few, and the one writer is the only one who adds a name,
    // so no other can slip in between this look and the insert that follows it.
    public static long? Named(SqliteConnection connection, SqliteTransaction? transaction, string name)
    {
        using var command = connection.Command("SELECT AlbumId, Name FROM Albums;", transaction);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (SameName(reader.GetString(1), name))
            {
                return reader.GetInt64(0);
            }
        }

        return null;
    }

    /// <summary>
    /// Deletes an album and what says which photos were in it. No photo, no file and no other
    /// album is touched; a photo that was only in this one stops being remembered at the next
    /// <see cref="MarkedPhotoStore.Reattach"/>.
    /// </summary>
    /// <returns>Whether there was such an album.</returns>
    public static bool Delete(SqliteConnection connection, SqliteTransaction transaction, long albumId)
    {
        using var command = connection.Command("DELETE FROM Albums WHERE AlbumId = @album;", transaction);
        return command.With("@album", albumId).ExecuteNonQuery() > 0;
    }

    /// <summary>Puts photos in an album. One that is in it already stays in it once.</summary>
    /// <returns>How many were put in, were in it already, and are not in the catalog; null when there is no such album.</returns>
    public static (int Added, int Already, int NotFound)? Add(
        SqliteConnection connection, SqliteTransaction transaction, long albumId, IEnumerable<long> assetIds, DateTimeOffset now)
    {
        if (Get(connection, albumId, transaction) is null)
        {
            return null;
        }

        using var insert = connection.Command(
            "INSERT INTO AlbumPhotos (AlbumId, PhotoId, AddedUtc) VALUES (@album, @photo, @now) ON CONFLICT DO NOTHING;", transaction);
        insert.With("@album", albumId).With("@now", now.ToDbText());
        var photo = insert.Parameters.Add("@photo", SqliteType.Integer);

        var (added, already, notFound) = (0, 0, 0);
        foreach (var assetId in assetIds.Distinct())
        {
            if (MarkedPhotoStore.Mark(connection, transaction, assetId) is not { } photoId)
            {
                notFound++;
                continue;
            }

            photo.Value = photoId;
            if (insert.ExecuteNonQuery() > 0)
            {
                added++;
            }
            else
            {
                already++;
            }
        }

        // A pair goes in as one photo: the file behind the one named goes with it, and is not counted.
        foreach (var behind in PairStore.BehindOf(connection, transaction, assetIds.Distinct()))
        {
            if (MarkedPhotoStore.Mark(connection, transaction, behind) is { } photoId)
            {
                photo.Value = photoId;
                insert.ExecuteNonQuery();
            }
        }

        return (added, already, notFound);
    }

    /// <summary>
    /// Takes photos out of an album. The photos and their files stay as they are. A photo the
    /// album remembers and does not show, because its folder was removed, has no row to name
    /// it by and cannot be taken out until its file is back; deleting the album lets it go.
    /// </summary>
    /// <returns>How many were taken out, were not in it, and are not in the catalog; null when there is no such album.</returns>
    public static (int Removed, int NotIn, int NotFound)? Remove(
        SqliteConnection connection, SqliteTransaction transaction, long albumId, IEnumerable<long> assetIds)
    {
        if (Get(connection, albumId, transaction) is null)
        {
            return null;
        }

        using var exists = connection.Command("SELECT 1 FROM Assets WHERE AssetId = @asset;", transaction);
        var asked = exists.Parameters.Add("@asset", SqliteType.Integer);
        using var delete = connection.Command(
            "DELETE FROM AlbumPhotos WHERE AlbumId = @album AND PhotoId = (SELECT PhotoId FROM MarkedPhotos WHERE AssetId = @asset);", transaction);
        delete.With("@album", albumId);
        var asset = delete.Parameters.Add("@asset", SqliteType.Integer);

        var (removed, notIn, notFound) = (0, 0, 0);
        foreach (var assetId in assetIds.Distinct())
        {
            asset.Value = asked.Value = assetId;
            if (delete.ExecuteNonQuery() > 0)
            {
                removed++;
            }
            else if (exists.ExecuteScalar() is null)
            {
                notFound++;
            }
            else
            {
                notIn++;
            }
        }

        // And the file behind each comes out with it.
        foreach (var behind in PairStore.BehindOf(connection, transaction, assetIds.Distinct()))
        {
            asset.Value = behind;
            delete.ExecuteNonQuery();
        }

        return (removed, notIn, notFound);
    }
}
