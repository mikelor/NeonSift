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
    // Counted and pictured from the photos that are in the catalog now, in the order the grid shows them.
    private const string Columns =
        """
        a.AlbumId, a.Name, a.CreatedUtc,
        (SELECT COUNT(*) FROM AlbumPhotos p JOIN MarkedPhotos m ON m.PhotoId = p.PhotoId
         WHERE p.AlbumId = a.AlbumId AND m.AssetId IS NOT NULL),
        (SELECT s.AssetId FROM AlbumPhotos p JOIN MarkedPhotos m ON m.PhotoId = p.PhotoId JOIN Assets s ON s.AssetId = m.AssetId
         WHERE p.AlbumId = a.AlbumId
         ORDER BY COALESCE(s.CapturedAt, s.FirstSeenUtc) DESC, s.AssetId DESC LIMIT 1)
        """;

    /// <summary>Every album, by name.</summary>
    public static List<AlbumRow> List(SqliteConnection connection)
    {
        using var command = connection.Command($"SELECT {Columns} FROM Albums a ORDER BY a.Name COLLATE NOCASE, a.AlbumId;");
        using var reader = command.ExecuteReader();
        var albums = new List<AlbumRow>();
        while (reader.Read())
        {
            albums.Add(Read(reader));
        }

        return albums;
    }

    /// <summary>The photos of an album that are in the catalog now, in no order. Empty for an album there is not.</summary>
    public static HashSet<long> AssetIds(SqliteConnection connection, long albumId)
    {
        using var command = connection.Command(
            "SELECT m.AssetId FROM AlbumPhotos p JOIN MarkedPhotos m ON m.PhotoId = p.PhotoId WHERE p.AlbumId = @album AND m.AssetId IS NOT NULL;");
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
        return reader.Read() ? Read(reader) : null;
    }

    private static AlbumRow Read(SqliteDataReader reader) => new(
        reader.GetInt64(0), reader.GetString(1), SqlExtensions.ParseDbTime(reader.GetString(2)), reader.GetInt64(3), reader.GetNullableInt64(4));

    /// <summary>Makes an album.</summary>
    /// <returns>Its id, or null when an album has that name already, whatever the case of its letters.</returns>
    public static long? Create(SqliteConnection connection, SqliteTransaction transaction, string name, DateTimeOffset now)
    {
        if (Named(connection, transaction, name) is not null)
        {
            return null;
        }

        using var command = connection.Command("INSERT INTO Albums (Name, CreatedUtc) VALUES (@name, @now) RETURNING AlbumId;", transaction);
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

    private static long? Named(SqliteConnection connection, SqliteTransaction transaction, string name)
    {
        using var command = connection.Command("SELECT AlbumId FROM Albums WHERE Name = @name COLLATE NOCASE;", transaction);
        return command.With("@name", name).ExecuteScalar() as long?;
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

        return (added, already, notFound);
    }

    /// <summary>Takes photos out of an album. The photos and their files stay as they are.</summary>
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

        return (removed, notIn, notFound);
    }
}
