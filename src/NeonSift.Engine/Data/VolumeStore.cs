using Microsoft.Data.Sqlite;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Data;

/// <summary>SQL for the <c>Volumes</c> and <c>Roots</c> tables.</summary>
internal static class VolumeStore
{
    public static List<VolumeRecord> ListVolumes(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command(
            """
            SELECT VolumeId, VolumeGuidPath, SerialNumber, Label, FileSystem, TotalSizeBytes, IsRemovable, LastMountPath, LastSeenUtc
            FROM Volumes ORDER BY Label, VolumeId;
            """,
            transaction);
        using var reader = command.ExecuteReader();

        var volumes = new List<VolumeRecord>();
        while (reader.Read())
        {
            volumes.Add(new VolumeRecord(
                Guid.Parse(reader.GetString(0)),
                reader.GetNullableString(1),
                (uint?)reader.GetNullableInt64(2),
                reader.GetString(3),
                reader.GetNullableString(4),
                reader.GetNullableInt64(5),
                reader.GetInt64(6) != 0,
                reader.GetNullableString(7),
                SqlExtensions.ParseDbTime(reader.GetString(8))));
        }

        return volumes;
    }

    public static void InsertVolume(SqliteConnection connection, SqliteTransaction transaction, VolumeRecord volume)
    {
        using var command = connection.Command(
            """
            INSERT INTO Volumes (VolumeId, VolumeGuidPath, SerialNumber, Label, FileSystem, TotalSizeBytes, IsRemovable, LastMountPath, LastSeenUtc)
            VALUES (@id, @guidPath, @serial, @label, @fileSystem, @size, @removable, @mount, @seen);
            """,
            transaction);
        Bind(command, volume).ExecuteNonQuery();
    }

    /// <summary>Records where a known volume is mounted now, and anything that can drift (label, GUID path).</summary>
    public static void UpdateVolume(SqliteConnection connection, SqliteTransaction transaction, VolumeRecord volume)
    {
        using var command = connection.Command(
            """
            UPDATE Volumes
            SET VolumeGuidPath = @guidPath, SerialNumber = @serial, Label = @label, FileSystem = @fileSystem,
                TotalSizeBytes = @size, IsRemovable = @removable, LastMountPath = @mount, LastSeenUtc = @seen
            WHERE VolumeId = @id;
            """,
            transaction);
        Bind(command, volume).ExecuteNonQuery();
    }

    public static List<RootRecord> ListRoots(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command("SELECT RootId, VolumeId, RelativePath FROM Roots ORDER BY RootId;", transaction);
        using var reader = command.ExecuteReader();

        var roots = new List<RootRecord>();
        while (reader.Read())
        {
            roots.Add(new RootRecord(reader.GetInt64(0), Guid.Parse(reader.GetString(1)), reader.GetString(2)));
        }

        return roots;
    }

    /// <summary>Adds a root, or returns the existing one for the same folder.</summary>
    public static (RootRecord Root, bool Created) AddRoot(
        SqliteConnection connection, SqliteTransaction transaction, Guid volumeId, string relativePath)
    {
        using (var insert = connection.Command(
            "INSERT INTO Roots (VolumeId, RelativePath) VALUES (@volume, @path) ON CONFLICT DO NOTHING;", transaction))
        {
            var created = insert.With("@volume", volumeId.ToDbText()).With("@path", relativePath).ExecuteNonQuery() == 1;

            using var select = connection.Command(
                "SELECT RootId FROM Roots WHERE VolumeId = @volume AND RelativePath = @path;", transaction);
            var rootId = (long)select.With("@volume", volumeId.ToDbText()).With("@path", relativePath).ExecuteScalar()!;
            return (new RootRecord(rootId, volumeId, relativePath), created);
        }
    }

    /// <summary>
    /// Removes a root and the assets only it covered. Assets under another remaining root on
    /// the same volume stay. Only catalog rows are deleted; files are never touched.
    /// </summary>
    /// <returns>False when there is no such root.</returns>
    public static bool RemoveRoot(SqliteConnection connection, SqliteTransaction transaction, long rootId)
    {
        var root = ListRoots(connection, transaction).FirstOrDefault(r => r.RootId == rootId);
        if (root is null)
        {
            return false;
        }

        using (var delete = connection.Command("DELETE FROM Roots WHERE RootId = @id;", transaction))
        {
            delete.With("@id", rootId).ExecuteNonQuery();
        }

        var remaining = ListRoots(connection, transaction).Where(r => r.VolumeId == root.VolumeId).ToList();

        using var assets = connection.CreateCommand();
        assets.Transaction = transaction;
        var sql = new System.Text.StringBuilder("DELETE FROM Assets WHERE VolumeId = @volume");
        assets.With("@volume", root.VolumeId.ToDbText());
        AppendUnder(sql, assets, "d", root.RelativePath, negate: false);
        for (var i = 0; i < remaining.Count; i++)
        {
            AppendUnder(sql, assets, FormattableString.Invariant($"k{i}"), remaining[i].RelativePath, negate: true);
        }

        assets.CommandText = sql.Append(';').ToString();
        assets.ExecuteNonQuery();
        return true;
    }

    /// <summary>
    /// The half-open range of stored paths under a folder: <c>["dir\", "dir]")</c>. A range
    /// instead of LIKE, so folder names containing % or _ need no escaping and the unique
    /// index on (VolumeId, RelativePath) is used. ']' is the character after '\'.
    /// </summary>
    public static (string From, string To)? PathRange(string relativeRoot) =>
        relativeRoot.Length == 0 ? null : (relativeRoot + '\\', relativeRoot + ']');

    private static void AppendUnder(System.Text.StringBuilder sql, SqliteCommand command, string name, string relativeRoot, bool negate)
    {
        var range = PathRange(relativeRoot);
        if (range is null)
        {
            // The whole volume: matches everything.
            if (negate)
            {
                sql.Append(" AND 0");
            }

            return;
        }

        sql.Append(negate ? " AND NOT " : " AND ")
           .Append("(RelativePath >= @").Append(name).Append("f AND RelativePath < @").Append(name).Append("t)");
        command.With("@" + name + "f", range.Value.From).With("@" + name + "t", range.Value.To);
    }

    private static SqliteCommand Bind(SqliteCommand command, VolumeRecord volume) => command
        .With("@id", volume.VolumeId.ToDbText())
        .With("@guidPath", volume.VolumeGuidPath)
        .With("@serial", (long?)volume.SerialNumber)
        .With("@label", volume.Label)
        .With("@fileSystem", volume.FileSystem)
        .With("@size", volume.TotalSizeBytes)
        .With("@removable", volume.IsRemovable ? 1 : 0)
        .With("@mount", volume.LastMountPath)
        .With("@seen", volume.LastSeenUtc.ToDbText());
}

/// <summary>A row of the <c>Roots</c> table: a folder the user asked NeonSift to watch.</summary>
internal sealed record RootRecord(long RootId, Guid VolumeId, string RelativePath);
