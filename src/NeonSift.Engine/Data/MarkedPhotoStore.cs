using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Data;

/// <summary>
/// SQL for <c>MarkedPhotos</c>: the photos a person has put in an album or tagged. A marked
/// photo outlives the catalog row it points at. While it has one, a trigger keeps its last
/// known place and content up to date; when the row goes (its folder was removed), the marked
/// photo stays, pointing at nothing, until <see cref="Reattach"/> finds the photo again.
/// </summary>
internal static class MarkedPhotoStore
{
    /// <summary>
    /// The marked photo for an asset, made if there is none. One that ends up in no album and
    /// under no tag is removed by the next <see cref="Reattach"/>, so add it to something in
    /// the same transaction.
    /// </summary>
    /// <returns>Its id, or null when there is no such asset.</returns>
    public static long? Mark(SqliteConnection connection, SqliteTransaction transaction, long assetId)
    {
        using (var insert = connection.Command(
            """
            INSERT INTO MarkedPhotos (AssetId, VolumeId, RelativePath, ContentHash)
            SELECT AssetId, VolumeId, RelativePath, ContentHash FROM Assets WHERE AssetId = @asset
            ON CONFLICT (AssetId) DO NOTHING;
            """, transaction))
        {
            insert.With("@asset", assetId).ExecuteNonQuery();
        }

        using var find = connection.Command("SELECT PhotoId FROM MarkedPhotos WHERE AssetId = @asset;", transaction);
        return find.With("@asset", assetId).ExecuteScalar() as long?;
    }

    /// <summary>Whether any marked photo has lost its file, so that <see cref="Reattach"/> has something to look for.</summary>
    public static bool AnyLost(SqliteConnection connection)
    {
        using var command = connection.Command(
            """
            SELECT EXISTS (SELECT 1 FROM MarkedPhotos WHERE AssetId IS NULL)
                OR EXISTS (SELECT 1 FROM MarkedPhotos m JOIN Assets a ON a.AssetId = m.AssetId WHERE a.IsMissing = 1);
            """);
        return (long)command.ExecuteScalar()! != 0;
    }

    /// <summary>
    /// Finds the photos again that marked photos have lost. In this order, each finished for
    /// every photo before the next begins, so the order files were read in does not matter:
    /// <list type="number">
    /// <item>The same content in the same place: the folder was removed and added again.</item>
    /// <item>The same content anywhere, the same volume first: moved, also to another drive.
    /// This is asked too for a photo whose file is missing from a connected volume.</item>
    /// <item>The same place with other content: edited while its folder was not watched. Only
    /// once nothing on that volume waits to be hashed, or a file that was renamed, with
    /// another put in its place, would be taken for the wrong one.</item>
    /// </list>
    /// An asset has at most one marked photo, so two copies in an album stay two. What is not
    /// found is kept and looked for again after the next run.
    /// </summary>
    /// <returns>How many were found.</returns>
    public static int Reattach(SqliteConnection connection, SqliteTransaction transaction)
    {
        using (var unused = connection.Command(
            """
            DELETE FROM MarkedPhotos
            WHERE PhotoId NOT IN (SELECT PhotoId FROM AlbumPhotos) AND PhotoId NOT IN (SELECT PhotoId FROM PhotoTags);
            """, transaction))
        {
            unused.ExecuteNonQuery();
        }

        const string Unmarked = "NOT EXISTS (SELECT 1 FROM MarkedPhotos other WHERE other.AssetId = a.AssetId)";
        const string Detached = "SELECT PhotoId FROM MarkedPhotos WHERE AssetId IS NULL ORDER BY PhotoId;";

        var found = Pass(connection, transaction, Detached,
            $"""
            SELECT a.AssetId FROM MarkedPhotos m
            JOIN Assets a ON a.VolumeId = m.VolumeId AND a.RelativePath = m.RelativePath AND a.ContentHash = m.ContentHash
            WHERE m.PhotoId = @photo AND {Unmarked};
            """);

        found += Pass(connection, transaction,
            """
            SELECT m.PhotoId FROM MarkedPhotos m LEFT JOIN Assets a ON a.AssetId = m.AssetId
            WHERE m.AssetId IS NULL OR a.IsMissing = 1
            ORDER BY m.PhotoId;
            """,
            $"""
            SELECT a.AssetId FROM MarkedPhotos m
            JOIN Assets a ON a.ContentHash = m.ContentHash
            WHERE m.PhotoId = @photo AND a.IsMissing = 0 AND {Unmarked}
            ORDER BY a.VolumeId <> m.VolumeId, a.AssetId LIMIT 1;
            """);

        // Which volumes still have a file to hash is asked once, here, and not for each lost
        // photo: asked per photo it walks every row of the volume, 90 ms at 100,000 photos, and
        // this runs after every scan with the catalog's only writer held (measure-reattach).
        found += Pass(connection, transaction,
            """
            SELECT PhotoId FROM MarkedPhotos
            WHERE AssetId IS NULL
              AND VolumeId NOT IN (SELECT VolumeId FROM Assets WHERE PipelineState = 0 AND IsMissing = 0)
            ORDER BY PhotoId;
            """,
            $"""
            SELECT a.AssetId FROM MarkedPhotos m
            JOIN Assets a ON a.VolumeId = m.VolumeId AND a.RelativePath = m.RelativePath
            WHERE m.PhotoId = @photo AND a.ContentHash IS NOT NULL AND {Unmarked};
            """);

        return found;
    }

    private static int Pass(SqliteConnection connection, SqliteTransaction transaction, string lost, string candidate)
    {
        var photos = new List<long>();
        using (var list = connection.Command(lost, transaction))
        {
            using var reader = list.ExecuteReader();
            while (reader.Read())
            {
                photos.Add(reader.GetInt64(0));
            }
        }

        if (photos.Count == 0)
        {
            return 0;
        }

        using var find = connection.Command(candidate, transaction);
        var wanted = find.Parameters.Add("@photo", SqliteType.Integer);
        using var attach = connection.Command(
            """
            UPDATE MarkedPhotos
            SET (AssetId, VolumeId, RelativePath, ContentHash) =
                (SELECT AssetId, VolumeId, RelativePath, COALESCE(ContentHash, MarkedPhotos.ContentHash) FROM Assets WHERE AssetId = @asset)
            WHERE PhotoId = @photo;
            """, transaction);
        var photo = attach.Parameters.Add("@photo", SqliteType.Integer);
        var asset = attach.Parameters.Add("@asset", SqliteType.Integer);

        var found = 0;
        foreach (var photoId in photos)
        {
            wanted.Value = photoId;
            if (find.ExecuteScalar() is long assetId)
            {
                photo.Value = photoId;
                asset.Value = assetId;
                found += attach.ExecuteNonQuery();
            }
        }

        return found;
    }
}
