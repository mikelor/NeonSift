using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>
/// What a person put in an album or tagged stays there (design 8.5, F2.14), whatever happens
/// to the file or to the folder it is in. Run through the real pipeline over real files.
/// </summary>
public sealed class MarkedPhotoTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_photo_moved_or_renamed_stays_in_its_album_and_under_its_tag()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "a.jpg", 1);
        await harness.RunAsync(Token);
        await AddToAlbumAsync(harness, "Trip", "a.jpg");
        await TagAsync(harness, "boat", "a.jpg");

        Directory.CreateDirectory(PathOf(harness, "sorted"));
        File.Move(PathOf(harness, "a.jpg"), PathOf(harness, @"sorted\b.jpg"));
        await harness.RunAsync(Token);

        Assert.Equal([@"sorted\b.jpg"], Album(harness, "Trip"));
        Assert.Equal([@"sorted\b.jpg"], Tagged(harness, "boat"));
    }

    [Fact]
    public async Task A_photo_edited_in_place_stays_and_its_new_content_is_remembered()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "a.jpg", 1);
        await harness.RunAsync(Token);
        await AddToAlbumAsync(harness, "Trip", "a.jpg");

        Write(harness, "a.jpg", 2, length: 80);
        await harness.RunAsync(Token);
        Assert.Equal(["a.jpg"], Album(harness, "Trip"));

        // The remembered content is the edited one: found by it under another name.
        await RemoveFolderAsync(harness);
        File.Move(PathOf(harness, "a.jpg"), PathOf(harness, "b.jpg"));
        await AddFolderAgainAsync(harness);
        Assert.Equal(["b.jpg"], Album(harness, "Trip"));
    }

    [Fact]
    public async Task A_drive_that_is_away_changes_nothing()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "a.jpg", 1);
        await harness.RunAsync(Token);
        await AddToAlbumAsync(harness, "Trip", "a.jpg");

        harness.Probe.Online = false;
        await harness.RunAsync(Token);
        Assert.Equal(["a.jpg"], Album(harness, "Trip"));

        harness.Probe.Online = true;
        await harness.RunAsync(Token);
        Assert.Equal(["a.jpg"], Album(harness, "Trip"));
    }

    [Fact]
    public async Task A_folder_removed_and_added_again_brings_its_photos_back_to_their_albums()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "same.jpg", 1);
        Write(harness, "renamed.jpg", 2);
        Write(harness, "edited.jpg", 3);
        Write(harness, "deleted.jpg", 4);
        await harness.RunAsync(Token);
        await AddToAlbumAsync(harness, "Trip", "same.jpg", "renamed.jpg", "edited.jpg", "deleted.jpg");

        await RemoveFolderAsync(harness);
        Assert.Empty(Album(harness, "Trip"));

        // While nobody was looking: one renamed with another photo put in its place, one edited, one deleted.
        File.Move(PathOf(harness, "renamed.jpg"), PathOf(harness, "z-new-name.jpg"));
        Write(harness, "renamed.jpg", 5);
        Write(harness, "edited.jpg", 6);
        File.Delete(PathOf(harness, "deleted.jpg"));
        await AddFolderAgainAsync(harness);

        Assert.Equal(["edited.jpg", "same.jpg", "z-new-name.jpg"], Album(harness, "Trip"));
        Assert.Equal(4, Count(harness, "AlbumPhotos"));      // the deleted one is remembered

        Write(harness, "back.jpg", 4);
        await harness.RunAsync(Token);
        Assert.Contains("back.jpg", Album(harness, "Trip"));
    }

    [Fact]
    public async Task Another_photo_never_takes_the_place_of_one_whose_folder_was_removed()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "a.jpg", 1);
        await harness.RunAsync(Token);
        await AddToAlbumAsync(harness, "Trip", "a.jpg");
        var before = harness.Asset("a.jpg")!.AssetId;
        await RemoveFolderAsync(harness);

        File.Delete(PathOf(harness, "a.jpg"));
        Write(harness, "other.jpg", 2);
        await AddFolderAgainAsync(harness);

        Assert.Empty(Album(harness, "Trip"));

        // Nor does it get its id (010): a selection made before the folder went still names the
        // first photo, which is not there, and putting it in an album puts in nothing.
        Assert.NotEqual(before, harness.Asset("other.jpg")!.AssetId);
        var album = harness.Database.Read(c => AlbumStore.List(c)).Single().AlbumId;
        Assert.Equal((0, 0, 1), await harness.Database.WriteDurablyAsync((c, t) => AlbumStore.Add(c, t, album, [before], DateTimeOffset.UtcNow), Token));
        Assert.Empty(Album(harness, "Trip"));
    }

    [Fact]
    public async Task A_photo_whose_file_is_deleted_is_not_counted_or_shown_and_is_back_when_the_file_is()
    {
        // Not a removed folder and not a drive that is away: the folder is watched, the drive
        // is there, and the only copy of the file is gone. Its row stays, marked missing.
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "a.jpg", 1);
        Write(harness, "b.jpg", 2);
        await harness.RunAsync(Token);
        await AddToAlbumAsync(harness, "Trip", "a.jpg", "b.jpg");
        var a = harness.Asset("a.jpg")!.AssetId;

        File.Delete(PathOf(harness, "a.jpg"));
        await harness.RunAsync(Token);

        Assert.True(harness.Asset("a.jpg")!.IsMissing);
        Assert.Equal(["b.jpg"], Album(harness, "Trip"));        // the list, and the count and cover with it
        var album = harness.Database.Read(c => AlbumStore.List(c)).Single();
        Assert.Equal((1L, harness.Asset("b.jpg")!.AssetId), (album.Photos, album.CoverAssetId));
        Assert.DoesNotContain(a, harness.Database.Read(c => AlbumStore.AssetIds(c, album.AlbumId)));       // what a search in the album scans
        Assert.Equal(2, Count(harness, "AlbumPhotos"));         // remembered

        Write(harness, "a.jpg", 1);
        await harness.RunAsync(Token);
        Assert.Equal(["a.jpg", "b.jpg"], Album(harness, "Trip"));
    }

    [Fact]
    public async Task Two_identical_files_are_two_photos_and_only_the_one_added_is_in_the_album()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "one.jpg", 1);
        Write(harness, "two.jpg", 1);
        await harness.RunAsync(Token);
        await AddToAlbumAsync(harness, "One", "two.jpg");
        await AddToAlbumAsync(harness, "Both", "one.jpg", "two.jpg");

        await RemoveFolderAsync(harness);
        await AddFolderAgainAsync(harness);

        Assert.Equal(["two.jpg"], Album(harness, "One"));
        Assert.Equal(["one.jpg", "two.jpg"], Album(harness, "Both"));
    }

    [Fact]
    public async Task A_deleted_photo_with_a_copy_elsewhere_is_shown_by_the_copy()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "a.jpg", 1);
        Write(harness, "copy.jpg", 1);
        await harness.RunAsync(Token);
        await AddToAlbumAsync(harness, "Trip", "a.jpg");

        File.Delete(PathOf(harness, "a.jpg"));
        await harness.RunAsync(Token);

        Assert.Equal(["copy.jpg"], Album(harness, "Trip"));
    }

    [Fact]
    public async Task Content_is_looked_for_on_the_same_drive_first_and_then_on_any()
    {
        using var data = new TempFolder("neonsift-data");
        await using var database = new CatalogDatabase(new CatalogOptions(data.Path), NullLogger<CatalogDatabase>.Instance);
        const string Setup =
            """
            INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('one', 'One', 0, 'now'), ('two', 'Two', 0, 'now');
            INSERT INTO Assets (AssetId, VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash) VALUES
                (1, 'two', 'x.jpg', 1, 'then', 'jpeg', 1, 'now', x'01'),
                (2, 'one', 'y.jpg', 1, 'then', 'jpeg', 1, 'now', x'01'),
                (3, 'two', 'moved.jpg', 1, 'then', 'jpeg', 1, 'now', x'02');
            INSERT INTO MarkedPhotos (PhotoId, VolumeId, RelativePath, ContentHash) VALUES (10, 'one', 'gone.jpg', x'01'), (11, 'one', 'gone too.jpg', x'02'), (12, 'one', 'unused.jpg', x'03');
            INSERT INTO Tags (TagId, Name) VALUES (1, 'boat');
            INSERT INTO PhotoTags (TagId, PhotoId) VALUES (1, 10), (1, 11);
            """;
        await database.WriteAsync((c, t) => Execute(c, t, Setup), Token);

        Assert.True(database.Read(MarkedPhotoStore.AnyLost));
        Assert.Equal(2, await database.WriteAsync(MarkedPhotoStore.Reattach, Token));

        // The third belonged to nothing, so it is gone.
        Assert.Equal("10=2,11=3", database.Read(c => Scalar(c, "SELECT group_concat(PhotoId || '=' || AssetId) FROM (SELECT * FROM MarkedPhotos ORDER BY PhotoId);")));
        Assert.False(database.Read(MarkedPhotoStore.AnyLost));
    }

    [Fact]
    public async Task A_place_is_not_enough_while_files_on_that_drive_wait_to_be_read()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "a.jpg", 1);
        await harness.RunAsync(Token);
        await AddToAlbumAsync(harness, "Trip", "a.jpg");
        await RemoveFolderAsync(harness);
        Write(harness, "a.jpg", 2);
        await AddFolderAgainAsync(harness, run: false);

        var volume = harness.Root.VolumeId.ToDbText();
        await harness.Database.WriteAsync((c, t) => Execute(c, t,
            $"""
             INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash)
             SELECT VolumeId, RelativePath, 1, 'then', 'jpeg', 1, 'now', x'99' FROM MarkedPhotos;
             INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc)
             VALUES ('{volume}', 'not read yet.jpg', 1, 'then', 'jpeg', 0, 'now');
             """), Token);

        Assert.Equal(0, await harness.Database.WriteAsync(MarkedPhotoStore.Reattach, Token));
        await harness.Database.WriteAsync((c, t) => Execute(c, t, "UPDATE Assets SET PipelineState = 1, ContentHash = x'98' WHERE PipelineState = 0;"), Token);
        Assert.Equal(1, await harness.Database.WriteAsync(MarkedPhotoStore.Reattach, Token));
    }

    [Fact]
    public async Task Files_waiting_on_one_drive_do_not_hold_back_a_place_on_another()
    {
        using var data = new TempFolder("neonsift-data");
        await using var database = new CatalogDatabase(new CatalogOptions(data.Path), NullLogger<CatalogDatabase>.Instance);

        // A photo was edited in place on each drive, so only its place finds it. The first
        // drive still has a file nobody has read, which may yet turn out to be that photo.
        const string Setup =
            """
            INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('one', 'One', 0, 'now'), ('two', 'Two', 0, 'now');
            INSERT INTO Assets (AssetId, VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash) VALUES
                (1, 'one', 'a.jpg', 1, 'then', 'jpeg', 1, 'now', x'91'),
                (2, 'two', 'b.jpg', 1, 'then', 'jpeg', 1, 'now', x'92'),
                (3, 'one', 'not read yet.jpg', 1, 'then', 'jpeg', 0, 'now', NULL);
            INSERT INTO MarkedPhotos (PhotoId, VolumeId, RelativePath, ContentHash) VALUES (10, 'one', 'a.jpg', x'01'), (11, 'two', 'b.jpg', x'02');
            INSERT INTO Tags (TagId, Name) VALUES (1, 'boat');
            INSERT INTO PhotoTags (TagId, PhotoId) VALUES (1, 10), (1, 11);
            """;
        await database.WriteAsync((c, t) => Execute(c, t, Setup), Token);

        Assert.Equal(1, await database.WriteAsync(MarkedPhotoStore.Reattach, Token));
        Assert.Equal("10=,11=2", database.Read(c => Scalar(c, "SELECT group_concat(PhotoId || '=' || COALESCE(AssetId, '')) FROM (SELECT * FROM MarkedPhotos ORDER BY PhotoId);")));

        await database.WriteAsync((c, t) => Execute(c, t, "UPDATE Assets SET PipelineState = 1, ContentHash = x'93' WHERE AssetId = 3;"), Token);
        Assert.Equal(1, await database.WriteAsync(MarkedPhotoStore.Reattach, Token));
    }

    [Fact]
    public async Task Deleting_an_album_leaves_its_photos_and_their_tags()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "a.jpg", 1);
        Write(harness, "b.jpg", 2);
        await harness.RunAsync(Token);
        await AddToAlbumAsync(harness, "Trip", "a.jpg", "b.jpg");
        await TagAsync(harness, "boat", "a.jpg");

        var album = harness.Database.Read(c => AlbumStore.List(c)).Single().AlbumId;
        await harness.Database.WriteDurablyAsync(
            (c, t) =>
            {
                Assert.True(AlbumStore.Delete(c, t, album));
                return MarkedPhotoStore.Reattach(c, t);
            }, Token);

        Assert.Equal(2, harness.Counts().Assets);
        Assert.Equal(["a.jpg"], Tagged(harness, "boat"));
        Assert.Equal((0, 1), (Count(harness, "AlbumPhotos"), Count(harness, "MarkedPhotos")));
    }

    [Fact]
    public async Task Marking_twice_gives_the_same_photo_and_an_unknown_asset_gives_none()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        Write(harness, "a.jpg", 1);
        await harness.RunAsync(Token);
        var asset = harness.Asset("a.jpg")!.AssetId;

        var first = await harness.Database.WriteAsync((c, t) => MarkedPhotoStore.Mark(c, t, asset), Token);
        var second = await harness.Database.WriteAsync((c, t) => MarkedPhotoStore.Mark(c, t, asset), Token);

        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.Null(await harness.Database.WriteAsync((c, t) => MarkedPhotoStore.Mark(c, t, 999), Token));
    }

    private static string PathOf(IngestionHarness harness, string name) => Path.Combine(harness.Photos.Path, name);

    // The pipeline here stops after hashing, so any bytes will do for a photo.
    private static void Write(IngestionHarness harness, string name, byte content, int length = 64)
    {
        var path = PathOf(harness, name);
        var bytes = new byte[length];
        Array.Fill(bytes, content);
        var earlier = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : (DateTime?)null;
        File.WriteAllBytes(path, bytes);
        if (earlier is { } time)
        {
            File.SetLastWriteTimeUtc(path, time.AddSeconds(5));     // a change the scan is sure to see
        }
    }

    private static Task RemoveFolderAsync(IngestionHarness harness) => harness.Database.WriteAsync(
        (c, t) =>
        {
            Assert.True(VolumeStore.RemoveRoot(c, t, harness.Root.RootId));
            MarkedPhotoStore.Reattach(c, t);
        }, Token);

    // The folder may get the same RootId again, which the harness's Root then names.
    private static async Task AddFolderAgainAsync(IngestionHarness harness, bool run = true)
    {
        await harness.AddRootAsync(harness.Photos.Path, Token);
        if (run)
        {
            await harness.RunAsync(Token);
        }
    }

    // Through the store the engine's endpoints use, so every case here is a case of a real album.
    private static Task AddToAlbumAsync(IngestionHarness harness, string album, params string[] names) => harness.Database.WriteDurablyAsync(
        (c, t) =>
        {
            var made = AlbumStore.Create(c, t, album, DateTimeOffset.UtcNow)!.Value;
            Assert.Equal((names.Length, 0, 0), AlbumStore.Add(c, t, made, names.Select(name => harness.Asset(name)!.AssetId), DateTimeOffset.UtcNow));
            return made;
        }, Token);

    private static Task TagAsync(IngestionHarness harness, string tag, string name) => harness.Database.WriteAsync(
        (c, t) =>
        {
            Execute(c, t, $"INSERT INTO Tags (Name) VALUES ('{tag}');");
            var photo = MarkedPhotoStore.Mark(c, t, harness.Asset(name)!.AssetId);
            Execute(c, t, $"INSERT INTO PhotoTags (TagId, PhotoId) SELECT TagId, {photo} FROM Tags WHERE Name = '{tag}';");
        }, Token);

    /// <summary>The photos an album shows, by name within the photo folder: what the photo list gives with the album as its filter, and what the album counts.</summary>
    private static List<string> Album(IngestionHarness harness, string album) => harness.Database.Read(connection =>
    {
        var row = AlbumStore.List(connection).Single(listed => listed.Name == album);
        var shown = AssetStore.ListFiltered(connection, new NeonSift.Contracts.PhotoFilter(Album: row.AlbumId));
        Assert.Equal(row.Photos, shown.Length);
        Assert.Equal(shown.Length == 0, row.CoverAssetId is null);
        return shown.Select(id => Path.GetRelativePath(harness.Root.RelativePath, AssetStore.GetListing(connection, id)!.RelativePath)).Order(StringComparer.Ordinal).ToList();
    });

    private static List<string> Tagged(IngestionHarness harness, string tag) => Names(harness,
        $"SELECT PhotoId FROM PhotoTags JOIN Tags USING (TagId) WHERE Name = '{tag}'");

    private static List<string> Names(IngestionHarness harness, string photos) => harness.Database.Read(connection =>
    {
        using var command = connection.Command(
            $"SELECT a.RelativePath FROM MarkedPhotos m JOIN Assets a ON a.AssetId = m.AssetId WHERE m.PhotoId IN ({photos}) ORDER BY a.RelativePath;");
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(Path.GetRelativePath(harness.Root.RelativePath, reader.GetString(0)));
        }

        return names;
    });

    private static int Count(IngestionHarness harness, string table) =>
        harness.Database.Read(connection => int.Parse(Scalar(connection, $"SELECT COUNT(*) FROM {table};"), System.Globalization.CultureInfo.InvariantCulture));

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
