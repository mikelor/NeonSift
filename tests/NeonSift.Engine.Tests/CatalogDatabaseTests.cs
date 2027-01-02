using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

public sealed class CatalogDatabaseTests : IDisposable
{
    private static readonly int s_latest = Migrator.Embedded.Count;

    private static readonly Migration s_second = new(s_latest + 1, "next_test", "CREATE TABLE TestOnly (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL);");

    private readonly TempFolder _data = new("neonsift-data");

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task A_fresh_catalog_is_created_at_the_latest_version_in_wal_mode()
    {
        await using var database = Open();

        Assert.True(File.Exists(database.Path));
        Assert.Equal(Migrator.Embedded.Count, database.SchemaVersion);
        // The two indexes of names keep their own tables beside them; those are the index's, not the catalog's.
        Assert.Equal(
            ["AlbumIdMark", "AlbumPhotos", "Albums", "AssetIdMark", "Assets", "Devices", "Embeddings", "LabelNames", "MarkedPhotos", "ModelFiles", "Models", "PhotoNames", "PhotoTags", "Roots", "TagIdMark", "Tags", "Volumes"],
            database.Read(Tables).Where(table => !table.StartsWith("LabelNames_", StringComparison.Ordinal) && !table.StartsWith("PhotoNames_", StringComparison.Ordinal)));
        Assert.Equal("wal", database.Read(connection => Scalar(connection, "PRAGMA journal_mode;")));
    }

    [Fact]
    public async Task What_a_person_made_waits_for_the_disk_and_nothing_else_does()
    {
        // 1 is NORMAL: the last writes can be lost in a power cut, which a scan repairs. 2 is
        // FULL: the commit is on the disk before the write is answered.
        await using var database = Open();
        static string Mode(SqliteConnection connection, SqliteTransaction transaction)
        {
            using var command = connection.Command("PRAGMA synchronous;", transaction);
            return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
        }

        Assert.Equal("1", await database.WriteAsync(Mode, TestContext.Current.CancellationToken));
        Assert.Equal("2", await database.WriteDurablyAsync(Mode, TestContext.Current.CancellationToken));
        Assert.Equal("1", await database.WriteAsync(Mode, TestContext.Current.CancellationToken));

        // Also after one that failed, and its failure reaches the caller as any other does.
        await Assert.ThrowsAsync<InvalidOperationException>(() => database.WriteDurablyAsync<int>(
            (_, _) => throw new InvalidOperationException("no"), TestContext.Current.CancellationToken));
        Assert.Equal("1", await database.WriteAsync(Mode, TestContext.Current.CancellationToken));
        var before = database.WriteVersion;
        await database.WriteDurablyAsync((_, _) => 0, TestContext.Current.CancellationToken);
        Assert.Equal(before + 1, database.WriteVersion);
    }

    [Fact]
    public async Task Reopening_keeps_the_data_and_applies_nothing()
    {
        await using (var first = Open())
        {
            await first.WriteAsync(
                (connection, transaction) => Execute(connection, transaction, "INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('v', 'Label', 0, 'now');"),
                TestContext.Current.CancellationToken);
        }

        await using var second = Open();

        Assert.Equal(Migrator.Embedded.Count, second.SchemaVersion);
        Assert.Equal("1", second.Read(connection => Scalar(connection, "SELECT COUNT(*) FROM Volumes;")));
    }

    [Fact]
    public async Task An_older_catalog_is_upgraded_in_place()
    {
        await using (var old = Open())
        {
            await old.WriteAsync(
                (connection, transaction) => Execute(connection, transaction, "INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('v', 'Label', 0, 'now');"),
                TestContext.Current.CancellationToken);
        }

        await using var upgraded = Open([.. Migrator.Embedded, s_second]);

        Assert.Equal(s_latest + 1, upgraded.SchemaVersion);
        Assert.Contains("TestOnly", upgraded.Read(Tables));
        Assert.Equal("1", upgraded.Read(connection => Scalar(connection, "SELECT COUNT(*) FROM Volumes;")));
    }

    [Fact]
    public async Task A_catalog_from_a_newer_build_is_refused_and_left_alone()
    {
        await using (var newer = Open([.. Migrator.Embedded, s_second]))
        {
            Assert.Equal(s_latest + 1, newer.SchemaVersion);
        }

        var ex = Assert.Throws<CatalogVersionException>(() => Open());

        Assert.Equal(s_latest + 1, ex.DatabaseVersion);
        Assert.Equal(s_latest, ex.SupportedVersion);

        await using var stillThere = Open([.. Migrator.Embedded, s_second]);
        Assert.Contains("TestOnly", stillThere.Read(Tables));
    }

    [Fact]
    public async Task A_migration_that_fails_leaves_the_previous_version()
    {
        var broken = new Migration(s_latest + 1, "next_broken", "CREATE TABLE Half (Id INTEGER); THIS IS NOT SQL;");

        Assert.Throws<SqliteException>(() => Open([.. Migrator.Embedded, broken]));

        await using var database = Open();
        Assert.Equal(s_latest, database.SchemaVersion);
        Assert.DoesNotContain("Half", database.Read(Tables));
    }

    [Fact]
    public async Task A_sprint_3_catalog_keeps_its_capture_times_through_the_offset_migration()
    {
        await using (var old = Open([.. Migrator.Embedded.Take(1)]))
        {
            await old.WriteAsync(
                (connection, transaction) => Execute(
                    connection,
                    transaction,
                    """
                    INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('v', 'Label', 0, 'now');
                    INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, CapturedAtUtc)
                    VALUES ('v', 'a.jpg', 1, 'then', 'jpeg', 1, 'now', '2026-06-01T10:00:00');
                    """),
                TestContext.Current.CancellationToken);
        }

        await using var upgraded = Open();

        Assert.Equal(s_latest, upgraded.SchemaVersion);
        Assert.Equal("2026-06-01T10:00:00", upgraded.Read(connection => Scalar(connection, "SELECT CapturedAt FROM Assets;")));
        Assert.Equal("1", upgraded.Read(connection => Scalar(connection, "SELECT COUNT(*) FROM Assets WHERE CapturedAtOffsetMinutes IS NULL;")));
    }

    [Fact]
    public async Task Browsing_is_newest_first_by_capture_time_falling_back_to_first_seen_and_reads_the_index()
    {
        await using var database = Open();
        await database.WriteAsync(
            (connection, transaction) => Execute(
                connection,
                transaction,
                """
                INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('00000000-0000-0000-0000-000000000001', 'Label', 0, 'now');
                INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, CapturedAt) VALUES
                    ('00000000-0000-0000-0000-000000000001', 'old.jpg',     1, 'then', 'jpeg', 1, '2026-12-01T00:00:00', '2019-05-01T10:00:00'),
                    ('00000000-0000-0000-0000-000000000001', 'undated.png', 1, 'then', 'png',  1, '2026-12-02T00:00:00', NULL),
                    ('00000000-0000-0000-0000-000000000001', 'new.jpg',     1, 'then', 'jpeg', 1, '2026-12-01T00:00:00', '2026-06-01T10:00:00'),
                    ('00000000-0000-0000-0000-000000000001', 'twin.jpg',    1, 'then', 'jpeg', 1, '2026-12-01T00:00:00', '2026-06-01T10:00:00');
                """),
            TestContext.Current.CancellationToken);

        var names = database.Read(connection => AssetStore.List(connection, 0, 10)).Select(asset => asset.RelativePath);
        var paged = database.Read(connection => AssetStore.List(connection, 1, 2)).Select(asset => asset.RelativePath);

        // Equal times fall back to the identifier, so the order is the same on every request.
        Assert.Equal(["undated.png", "twin.jpg", "new.jpg", "old.jpg"], names);
        Assert.Equal(["twin.jpg", "new.jpg"], paged);

        // The same ORDER BY as AssetStore.List, from either end: it must walk the index, not sort the table.
        string Plan(string order) => database.Read(connection =>
        {
            using var command = connection.Command(
                $"EXPLAIN QUERY PLAN SELECT AssetId FROM Assets WHERE PairedWith IS NULL ORDER BY COALESCE(CapturedAt, FirstSeenUtc) {order}, AssetId {order} LIMIT 100 OFFSET 50000;");
            using var reader = command.ExecuteReader();
            var steps = new List<string>();
            while (reader.Read())
            {
                steps.Add(reader.GetString(3));
            }

            return string.Join(" | ", steps);
        });
        Assert.All((string[])[Plan("DESC"), Plan("ASC")], plan =>
        {
            Assert.Contains("IX_Assets_Browse", plan, StringComparison.Ordinal);
            Assert.DoesNotContain("TEMP B-TREE", plan, StringComparison.Ordinal);
        });
    }

    private const string TwoCopiesAndOneAlone =
        """
        INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('00000000-0000-0000-0000-000000000001', 'Label', 0, 'now');
        INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash) VALUES
            ('00000000-0000-0000-0000-000000000001', 'a.jpg',         700, '2026-12-01T00:00:00Z', 'jpeg', 1, '2026-12-01T00:00:00', x'000102030405060708090A0B0C0D0E0F'),
            ('00000000-0000-0000-0000-000000000001', 'copy\a.jpg',    700, '2026-12-02T00:00:00Z', 'jpeg', 1, '2026-12-01T00:00:00', x'000102030405060708090A0B0C0D0E0F'),
            ('00000000-0000-0000-0000-000000000001', 'alone.jpg',     700, '2026-12-01T00:00:00Z', 'jpeg', 1, '2026-12-01T00:00:00', x'FF0102030405060708090A0B0C0D0E0F');
        """;

    [Fact]
    public async Task A_catalog_with_photos_takes_the_identical_files_migration_and_lists_its_groups()
    {
        // As a v0.2 catalog was before 009: the photos are there and hashed, the index is not.
        await using (var old = Open([.. Migrator.Embedded.Take(8)]))
        {
            Assert.Equal(8, old.SchemaVersion);
            await old.WriteAsync((connection, transaction) => Execute(connection, transaction, TwoCopiesAndOneAlone), TestContext.Current.CancellationToken);
        }

        await using var upgraded = Open();

        Assert.Equal(s_latest, upgraded.SchemaVersion);
        Assert.Equal("3", upgraded.Read(connection => Scalar(connection, "SELECT COUNT(*) FROM Assets;")));
        Assert.Equal((1L, 1L, 700L, 3L), upgraded.Read(connection => AssetStore.CountDuplicates(connection)));       // the last: files 1 and 2 are the group
        var group = Assert.Single(upgraded.Read(connection => AssetStore.ListDuplicates(connection, 0, 50)));
        Assert.Equal(["a.jpg", @"copy\a.jpg"], group.Select(copy => copy.File.RelativePath));
    }

    [Fact]
    public async Task A_catalog_with_photos_takes_the_ids_once_migration_and_no_id_is_given_twice_after_it()
    {
        // As a v0.2 catalog was before 010: three photos, ids 1 to 3, and nothing that remembers the highest.
        await using (var old = Open([.. Migrator.Embedded.Take(9)]))
        {
            Assert.Equal(9, old.SchemaVersion);
            await old.WriteAsync((connection, transaction) => Execute(connection, transaction, TwoCopiesAndOneAlone), TestContext.Current.CancellationToken);
        }

        await using var upgraded = Open();
        Assert.Equal(s_latest, upgraded.SchemaVersion);
        Assert.Equal("3", upgraded.Read(connection => Scalar(connection, "SELECT COUNT(*) FROM Assets;")));
        Assert.Equal("3", upgraded.Read(connection => Scalar(connection, "SELECT Highest FROM AssetIdMark;")));

        // The newest photo goes, and the next one found does not get its id, whichever way it is put in.
        var volume = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var found = new FoundFile("new.jpg", 10, "2026-12-01T00:00:00Z", "jpeg");
        var ids = await upgraded.WriteAsync(
            (connection, transaction) =>
            {
                Execute(connection, transaction, "DELETE FROM Assets WHERE AssetId = 3;");
                return AssetStore.Upsert(connection, transaction, volume, [found], DateTimeOffset.UnixEpoch);
            },
            TestContext.Current.CancellationToken);
        Assert.Equal([4L], ids);

        // Found again, it is the same photo with the same id; and a row put in by hand is counted.
        var again = await upgraded.WriteAsync(
            (connection, transaction) =>
            {
                var same = AssetStore.Upsert(connection, transaction, volume, [found], DateTimeOffset.UnixEpoch);
                Execute(connection, transaction, "INSERT INTO Assets (AssetId, VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc) SELECT 40, VolumeId, 'by-hand.jpg', 1, 'now', 'jpeg', 0, 'now' FROM Assets LIMIT 1;");
                Execute(connection, transaction, "DELETE FROM Assets WHERE AssetId = 40;");
                return (Same: same[0], Next: AssetStore.Upsert(connection, transaction, volume, [found with { RelativePath = "next.jpg" }], DateTimeOffset.UnixEpoch)[0]);
            },
            TestContext.Current.CancellationToken);
        Assert.Equal((4L, 41L), again);
    }

    private const string ATagAndAnAlbum =
        """
        INSERT INTO MarkedPhotos (PhotoId, AssetId, VolumeId, RelativePath) SELECT AssetId, AssetId, VolumeId, RelativePath FROM Assets;
        INSERT INTO Tags (TagId, Name) VALUES (1, 'harbor'), (2, 'Winter light');
        INSERT INTO PhotoTags (TagId, PhotoId) VALUES (1, 1), (2, 3);
        INSERT INTO Albums (AlbumId, Name, CreatedUtc) VALUES (1, 'Grandmother''s house', '2026-12-01T00:00:00Z');
        INSERT INTO AlbumPhotos (AlbumId, PhotoId, AddedUtc) VALUES (1, 2, '2026-12-01T00:00:00Z');
        UPDATE Assets SET CameraMake = 'Snapper', CameraModel = 'Three', LensModel = 'Wide 24' WHERE AssetId = 3;
        """;

    [Fact]
    public async Task A_catalog_with_photos_tags_and_albums_takes_the_name_index_migration_and_each_is_found_by_its_name()
    {
        // As a v0.2 catalog was before 011: photos, two tags and an album, and no index of names.
        await using (var old = Open([.. Migrator.Embedded.Take(10)]))
        {
            Assert.Equal(10, old.SchemaVersion);
            await old.WriteAsync(
                (connection, transaction) =>
                {
                    Execute(connection, transaction, TwoCopiesAndOneAlone);
                    Execute(connection, transaction, ATagAndAnAlbum);
                    return 0;
                },
                TestContext.Current.CancellationToken);
        }

        // One that fails part way leaves the catalog as it was: the script and the version are one transaction.
        var eleventh = Migrator.Embedded[10];
        Assert.Throws<SqliteException>(() => Open([.. Migrator.Embedded.Take(10), eleventh with { Sql = eleventh.Sql + "\nINSERT INTO NoSuchTable VALUES (1);" }]));
        await using (var still = Open([.. Migrator.Embedded.Take(10)]))
        {
            Assert.Equal(10, still.SchemaVersion);
            Assert.DoesNotContain("PhotoNames", still.Read(Tables));
            Assert.DoesNotContain("LabelNames", still.Read(Tables));
            Assert.Equal("3", still.Read(connection => Scalar(connection, "SELECT COUNT(*) FROM Assets;")));
        }

        await using var upgraded = Open();
        Assert.Equal(s_latest, upgraded.SchemaVersion);

        // Every photo that was there is found by its file's and its folder's name, its camera and its lens.
        Assert.Equal([3L], upgraded.Read(connection => NameStore.Photos(connection, "alone", 10)).Select(photo => photo.AssetId));
        Assert.Equal([2L], upgraded.Read(connection => NameStore.Photos(connection, "copy", 10)).Select(photo => photo.AssetId));
        Assert.Equal([3L], upgraded.Read(connection => NameStore.Photos(connection, "snapper three", 10)).Select(photo => photo.AssetId));
        Assert.Equal([3L], upgraded.Read(connection => NameStore.Photos(connection, "wide 24", 10)).Select(photo => photo.AssetId));
        Assert.Equal(3, upgraded.Read(connection => NameStore.Photos(connection, "jpg", 10)).Count);

        // And so is every tag and album that was there.
        static string Labels(SqliteConnection connection, string typed)
        {
            var (tags, albums) = NameStore.Labels(connection, typed);
            return $"tags {string.Join(' ', tags)}, albums {string.Join(' ', albums)}";
        }

        Assert.Equal("tags 1, albums ", upgraded.Read(connection => Labels(connection, "harbor")));
        Assert.Equal("tags 2, albums ", upgraded.Read(connection => Labels(connection, "winter")));
        Assert.Equal("tags , albums 1", upgraded.Read(connection => Labels(connection, "grandmother")));

        // A tag made after the upgrade does not get the id of one that went (012).
        Assert.Equal("2", upgraded.Read(connection => Scalar(connection, "SELECT Highest FROM TagIdMark;")));
        var next = await upgraded.WriteAsync(
            (connection, transaction) =>
            {
                TagStore.Delete(connection, transaction, 2);
                return TagStore.Add(connection, transaction, "new", [1]).TagId;
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(3L, next);

        // Nor does an album get the id of one that was deleted (013), whichever way a row was put in.
        Assert.Equal("1", upgraded.Read(connection => Scalar(connection, "SELECT Highest FROM AlbumIdMark;")));
        var albums = await upgraded.WriteAsync(
            (connection, transaction) =>
            {
                AlbumStore.Delete(connection, transaction, 1);
                var second = AlbumStore.Create(connection, transaction, "Second", DateTimeOffset.UnixEpoch);
                Execute(connection, transaction, "INSERT INTO Albums (AlbumId, Name, CreatedUtc) VALUES (40, 'By hand', 'now');");
                Execute(connection, transaction, "DELETE FROM Albums WHERE AlbumId = 40;");
                return (second, AlbumStore.Create(connection, transaction, "Third", DateTimeOffset.UnixEpoch));
            },
            TestContext.Current.CancellationToken);
        Assert.Equal((2L, 41L), albums);
    }

    [Fact]
    public async Task The_groups_of_identical_files_are_found_by_walking_their_index()
    {
        await using var database = Open();
        await database.WriteAsync((connection, transaction) => Execute(connection, transaction, TwoCopiesAndOneAlone), TestContext.Current.CancellationToken);

        // The query AssetStore runs, not a copy of it: the index is partial, and SQLite uses it
        // only while its WHERE is what AssetStore.CanBeCopy says. Drift there fails here.
        var plan = database.Read(connection =>
        {
            using var command = connection.Command("EXPLAIN QUERY PLAN " + AssetStore.DuplicateGroups);
            using var reader = command.ExecuteReader();
            var steps = new List<string>();
            while (reader.Read())
            {
                steps.Add(reader.GetString(3));
            }

            return string.Join(" | ", steps);
        });
        Assert.Contains("USING INDEX IX_Assets_Copies", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("TEMP B-TREE", plan, StringComparison.Ordinal);       // grouped in the index's own order
    }

    [Fact]
    public async Task Photos_are_counted_under_their_own_folder_only()
    {
        var volume = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var other = Guid.Parse("00000000-0000-0000-0000-000000000002");
        await using var database = Open();
        await database.WriteAsync(
            (connection, transaction) => Execute(
                connection,
                transaction,
                """
                INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES
                    ('00000000-0000-0000-0000-000000000001', 'One', 0, 'now'),
                    ('00000000-0000-0000-0000-000000000002', 'Two', 0, 'now');
                INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc) VALUES
                    ('00000000-0000-0000-0000-000000000001', 'top.jpg',            1, 'then', 'jpeg', 1, 'now'),
                    ('00000000-0000-0000-0000-000000000001', 'a\1.jpg',           1, 'then', 'jpeg', 1, 'now'),
                    ('00000000-0000-0000-0000-000000000001', 'a\deep\er\2.jpg', 1, 'then', 'jpeg', 1, 'now'),
                    ('00000000-0000-0000-0000-000000000001', 'a b\3.jpg',         1, 'then', 'jpeg', 1, 'now'),
                    ('00000000-0000-0000-0000-000000000001', 'a.jpg',              1, 'then', 'jpeg', 1, 'now'),
                    ('00000000-0000-0000-0000-000000000001', 'ab\4.jpg',          1, 'then', 'jpeg', 1, 'now'),
                    ('00000000-0000-0000-0000-000000000001', 'a]\5.jpg',          1, 'then', 'jpeg', 1, 'now'),
                    ('00000000-0000-0000-0000-000000000001', 'Été\6.jpg',         1, 'then', 'jpeg', 1, 'now'),
                    ('00000000-0000-0000-0000-000000000001', 'Été 2\7.jpg',       1, 'then', 'jpeg', 1, 'now'),
                    ('00000000-0000-0000-0000-000000000002', 'a\8.jpg',           1, 'then', 'jpeg', 1, 'now');
                """),
            TestContext.Current.CancellationToken);

        long Under(Guid id, string folder) => database.Read(connection => AssetStore.CountUnder(connection, id, folder));

        Assert.Equal(9, Under(volume, ""));             // the whole volume, and only this volume
        Assert.Equal(2, Under(volume, "a"));            // not "a b", "ab", "a]" or the file "a.jpg"
        Assert.Equal(1, Under(volume, "a b"));
        Assert.Equal(1, Under(volume, "ab"));
        Assert.Equal(1, Under(volume, "a]"));
        Assert.Equal(1, Under(volume, @"a\deep"));
        Assert.Equal(1, Under(volume, "Été"));
        Assert.Equal(1, Under(volume, "Été 2"));
        Assert.Equal(0, Under(volume, "missing"));
        Assert.Equal(1, Under(other, "a"));
    }

    [Fact]
    public void Migrations_must_be_numbered_without_gaps()
    {
        var gap = new Migration(s_latest + 2, "gap", "SELECT 1;");

        Assert.Throws<InvalidOperationException>(() => Open([.. Migrator.Embedded, gap]));
    }

    [Fact]
    public async Task A_write_that_throws_is_rolled_back_and_the_writer_keeps_working()
    {
        await using var database = Open();
        var cancellationToken = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<InvalidOperationException>(() => database.WriteAsync(
            (connection, transaction) =>
            {
                Execute(connection, transaction, "INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('lost', 'Label', 0, 'now');");
                throw new InvalidOperationException("boom");
            },
            cancellationToken));

        await database.WriteAsync(
            (connection, transaction) => Execute(connection, transaction, "INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('kept', 'Label', 0, 'now');"),
            cancellationToken);

        Assert.Equal("kept", database.Read(connection => Scalar(connection, "SELECT group_concat(VolumeId) FROM Volumes;")));
    }

    [Fact]
    public async Task Many_callers_write_at_once_through_the_single_writer()
    {
        await using var database = Open();
        var cancellationToken = TestContext.Current.CancellationToken;

        await Task.WhenAll(Enumerable.Range(0, 200).Select(i => Task.Run(
            () => database.WriteAsync(
                (connection, transaction) =>
                {
                    using var command = connection.Command(
                        "INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES (@id, 'Label', 0, 'now');", transaction);
                    command.With("@id", i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ExecuteNonQuery();
                },
                cancellationToken),
            cancellationToken)));

        Assert.Equal("200", database.Read(connection => Scalar(connection, "SELECT COUNT(*) FROM Volumes;")));
    }

    [Fact]
    public async Task Foreign_keys_are_enforced()
    {
        await using var database = Open();

        await Assert.ThrowsAsync<SqliteException>(() => database.WriteAsync(
            (connection, transaction) => Execute(connection, transaction, "INSERT INTO Roots (VolumeId, RelativePath) VALUES ('no-such-volume', 'Photos');"),
            TestContext.Current.CancellationToken));
    }

    private CatalogDatabase Open(IReadOnlyList<Migration>? migrations = null) =>
        new(new CatalogOptions(_data.Path), NullLogger<CatalogDatabase>.Instance, migrations ?? Migrator.Embedded);

    private static List<string> Tables(SqliteConnection connection)
    {
        using var command = connection.Command("SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;");
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static string Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.Command(sql);
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.Command(sql, transaction);
        command.ExecuteNonQuery();
    }
}
