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
        Assert.Equal(["Assets", "Roots", "Volumes"], database.Read(Tables));
        Assert.Equal("wal", database.Read(connection => Scalar(connection, "PRAGMA journal_mode;")));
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
