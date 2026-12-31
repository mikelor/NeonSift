using System.Globalization;
using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Data;

/// <summary>A tag as stored, with how many photos it is counted on.</summary>
internal sealed record TagRow(long TagId, string Name, long Photos);

/// <summary>
/// SQL for <c>Tags</c> and <c>PhotoTags</c>. Like an album, a tag is on marked photos
/// (<see cref="MarkedPhotoStore"/>), never on rows of <c>Assets</c>, so it stays on a photo
/// whose folder was removed and added again. A tag is there while it is on a photo: the one
/// taken off its last photo is gone, and there is no tag on nothing. Everything here that
/// writes is for <see cref="CatalogDatabase.WriteDurablyAsync{T}"/>.
/// </summary>
internal static class TagStore
{
    private const string NotMissing = "m.AssetId NOT IN (SELECT AssetId FROM Assets INDEXED BY IX_Assets_Missing WHERE IsMissing = 1)";

    // The photos a tag is shown on: those with a row in the catalog whose file is not gone, as
    // for an album, and a pair once: the file behind the one shown has the tag too and is not counted.
    private const string Shown =
        "FROM PhotoTags p JOIN MarkedPhotos m ON m.PhotoId = p.PhotoId WHERE m.AssetId IS NOT NULL AND " + NotMissing +
        " AND m.AssetId NOT IN (" + PairStore.Behind + ")";

    private const string Columns = $"t.TagId, t.Name, (SELECT COUNT(*) {Shown} AND p.TagId = t.TagId)";

    // Compared here and not by SQLite, whose NOCASE knows the letters A to Z alone, as for albums.
    private static readonly StringComparer s_order = StringComparer.Create(CultureInfo.InvariantCulture, ignoreCase: true);

    internal static bool SameName(string one, string other) =>
        string.Equals(one.Normalize(), other.Normalize(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The photos that have one of some tags, as a condition on <c>AssetId</c>. The tags'
    /// ids are written into the text: they are numbers, never what a person typed.
    /// </summary>
    internal static string With(IEnumerable<long> tagIds) =>
        $"AssetId IN (SELECT m.AssetId {Shown} AND p.TagId IN ({string.Join(", ", tagIds.Select(id => id.ToString(CultureInfo.InvariantCulture)))}))";

    /// <summary>Every tag, by name.</summary>
    public static List<TagRow> List(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command($"SELECT {Columns} FROM Tags t;", transaction);
        return Sorted(ReadAll(command));
    }

    public static TagRow? Get(SqliteConnection connection, long tagId, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command($"SELECT {Columns} FROM Tags t WHERE t.TagId = @tag;", transaction);
        return ReadAll(command.With("@tag", tagId)).FirstOrDefault();
    }

    /// <summary>The tags on one photo, by name, each with how many photos it is on in all.</summary>
    public static List<TagRow> OfAsset(SqliteConnection connection, long assetId)
    {
        using var command = connection.Command(
            $"""
            SELECT {Columns} FROM Tags t
            WHERE t.TagId IN (SELECT p.TagId FROM PhotoTags p JOIN MarkedPhotos m ON m.PhotoId = p.PhotoId WHERE m.AssetId = @asset);
            """);
        return Sorted(ReadAll(command.With("@asset", assetId)));
    }

    /// <summary>The tags on some photos, by name, each with how many of those photos it is on.</summary>
    public static List<TagRow> Of(SqliteConnection connection, IEnumerable<long> assetIds)
    {
        using var command = connection.Command(
            "SELECT p.TagId FROM PhotoTags p JOIN MarkedPhotos m ON m.PhotoId = p.PhotoId WHERE m.AssetId = @asset;");
        var asset = command.Parameters.Add("@asset", SqliteType.Integer);
        var counts = new Dictionary<long, long>();
        foreach (var assetId in assetIds.Distinct())
        {
            asset.Value = assetId;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var tagId = reader.GetInt64(0);
                counts[tagId] = counts.GetValueOrDefault(tagId) + 1;
            }
        }

        using var named = connection.Command("SELECT Name FROM Tags WHERE TagId = @tag;");
        var tag = named.Parameters.Add("@tag", SqliteType.Integer);
        var tags = new List<TagRow>(counts.Count);
        foreach (var (tagId, photos) in counts)
        {
            tag.Value = tagId;
            if (named.ExecuteScalar() is string name)
            {
                tags.Add(new(tagId, name, photos));
            }
        }

        return Sorted(tags);
    }

    /// <summary>The photos one of some tags is shown on, in no order.</summary>
    public static HashSet<long> AssetIds(SqliteConnection connection, IReadOnlyCollection<long> tagIds)
    {
        var ids = new HashSet<long>();
        if (tagIds.Count == 0)
        {
            return ids;
        }

        using var command = connection.Command($"SELECT AssetId FROM Assets WHERE {With(tagIds)};");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }

    /// <summary>The tag of a name, whatever the case of its letters; null when there is none.</summary>
    // Every name is read: a person's tags are tens or hundreds, and the one writer is the
    // only one who adds a name, so no other can slip in between this look and an insert.
    public static long? Named(SqliteConnection connection, string name, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command("SELECT TagId, Name FROM Tags;", transaction);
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

    /// <summary>Puts a tag on photos, making the tag if there is none of that name. One that has it already has it once.</summary>
    /// <returns>The tag, and how many photos it was put on, had it already, and are not in the catalog. No tag is made for photos that are all not there.</returns>
    public static (long? TagId, int Added, int Already, int NotFound) Add(
        SqliteConnection connection, SqliteTransaction transaction, string name, IEnumerable<long> assetIds)
    {
        var tagId = Named(connection, name, transaction);
        if (tagId is null)
        {
            // The id after the highest ever given (012), so no tag gets the id of one that is gone.
            using var create = connection.Command("INSERT INTO Tags (TagId, Name) VALUES ((SELECT Highest + 1 FROM TagIdMark), @name) RETURNING TagId;", transaction);
            tagId = (long)create.With("@name", name).ExecuteScalar()!;
        }

        using var insert = connection.Command("INSERT INTO PhotoTags (TagId, PhotoId) VALUES (@tag, @photo) ON CONFLICT DO NOTHING;", transaction);
        insert.With("@tag", tagId!.Value);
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

        // A pair is tagged as one photo: the file behind the one named has the tag too, and is not counted.
        foreach (var behind in PairStore.BehindOf(connection, transaction, assetIds.Distinct()))
        {
            if (MarkedPhotoStore.Mark(connection, transaction, behind) is { } photoId)
            {
                photo.Value = photoId;
                insert.ExecuteNonQuery();
            }
        }

        return (DropIfUnused(connection, transaction, tagId.Value) ? null : tagId, added, already, notFound);
    }

    /// <summary>Puts a tag on marked photos, making the tag if there is none of that name: for a file read back in (<see cref="KeepStore"/>).</summary>
    /// <returns>The tag, whether it was made, and how many of the photos did not have it.</returns>
    public static (long TagId, bool Made, int Added) AddMarked(SqliteConnection connection, SqliteTransaction transaction, string name, IReadOnlyList<long> photoIds)
    {
        var tagId = Named(connection, name, transaction);
        var made = tagId is null;
        if (made)
        {
            using var create = connection.Command("INSERT INTO Tags (TagId, Name) VALUES ((SELECT Highest + 1 FROM TagIdMark), @name) RETURNING TagId;", transaction);
            tagId = (long)create.With("@name", name).ExecuteScalar()!;
        }

        using var insert = connection.Command("INSERT INTO PhotoTags (TagId, PhotoId) VALUES (@tag, @photo) ON CONFLICT DO NOTHING;", transaction);
        insert.With("@tag", tagId!.Value);
        var photo = insert.Parameters.Add("@photo", SqliteType.Integer);
        var added = 0;
        foreach (var photoId in photoIds)
        {
            photo.Value = photoId;
            added += insert.ExecuteNonQuery();
        }

        return (tagId.Value, made, added);
    }

    /// <summary>
    /// Takes a tag off photos. The photos and their files stay as they are. Taken off its last
    /// photo, the tag is gone; one still on a photo whose file is nowhere stays, and counts none.
    /// </summary>
    /// <returns>How many it was taken off, did not have it, and are not in the catalog; null when there is no such tag.</returns>
    public static (int Removed, int NotOn, int NotFound)? Remove(
        SqliteConnection connection, SqliteTransaction transaction, long tagId, IEnumerable<long> assetIds)
    {
        if (Get(connection, tagId, transaction) is null)
        {
            return null;
        }

        using var exists = connection.Command("SELECT 1 FROM Assets WHERE AssetId = @asset;", transaction);
        var asked = exists.Parameters.Add("@asset", SqliteType.Integer);
        using var delete = connection.Command(
            "DELETE FROM PhotoTags WHERE TagId = @tag AND PhotoId = (SELECT PhotoId FROM MarkedPhotos WHERE AssetId = @asset);", transaction);
        delete.With("@tag", tagId);
        var asset = delete.Parameters.Add("@asset", SqliteType.Integer);

        var (removed, notOn, notFound) = (0, 0, 0);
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
                notOn++;
            }
        }

        // And off the file behind each.
        foreach (var behind in PairStore.BehindOf(connection, transaction, assetIds.Distinct()))
        {
            asset.Value = behind;
            delete.ExecuteNonQuery();
        }

        DropIfUnused(connection, transaction, tagId);
        return (removed, notOn, notFound);
    }

    /// <summary>Gives a tag another name, on every photo it is on. Its own name in other letters is another name.</summary>
    /// <returns>Null when there is no such tag; false when another tag has the name.</returns>
    public static bool? Rename(SqliteConnection connection, SqliteTransaction transaction, long tagId, string name)
    {
        if (Get(connection, tagId, transaction) is null)
        {
            return null;
        }

        if (Named(connection, name, transaction) is { } other && other != tagId)
        {
            return false;
        }

        using var command = connection.Command("UPDATE Tags SET Name = @name WHERE TagId = @tag;", transaction);
        command.With("@name", name).With("@tag", tagId).ExecuteNonQuery();
        return true;
    }

    /// <summary>Removes a tag from every photo. No photo and no file is touched.</summary>
    /// <returns>Whether there was such a tag.</returns>
    public static bool Delete(SqliteConnection connection, SqliteTransaction transaction, long tagId)
    {
        using var command = connection.Command("DELETE FROM Tags WHERE TagId = @tag;", transaction);
        return command.With("@tag", tagId).ExecuteNonQuery() > 0;
    }

    private static bool DropIfUnused(SqliteConnection connection, SqliteTransaction transaction, long tagId)
    {
        using var command = connection.Command(
            "DELETE FROM Tags WHERE TagId = @tag AND NOT EXISTS (SELECT 1 FROM PhotoTags WHERE TagId = @tag);", transaction);
        return command.With("@tag", tagId).ExecuteNonQuery() > 0;
    }

    private static List<TagRow> ReadAll(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var tags = new List<TagRow>();
        while (reader.Read())
        {
            tags.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2)));
        }

        return tags;
    }

    private static List<TagRow> Sorted(IEnumerable<TagRow> tags) => [.. tags.OrderBy(tag => tag.Name, s_order).ThenBy(tag => tag.TagId)];
}
