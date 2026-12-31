using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>
/// RAW+JPEG pairs (F2.2, #175): a RAW and the JPEG beside it are one photo, through the
/// engine's API over real scanned folders, and the rule itself over rows of the catalog. The
/// RAW files here are not pictures: a pair is of names, and a RAW that cannot be read is
/// still the RAW of its JPEG.
/// </summary>
public sealed class PairTests : IAsyncDisposable
{
    private readonly EngineFactory _factory = new();
    private readonly TempFolder _photos = new("neonsift-pairs");
    private readonly TempFolder _data = new("neonsift-pairs-data");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        SqliteConnection.ClearAllPools();
        _photos.Dispose();
        _data.Dispose();
    }

    private void Jpeg(string path, int width = 64) =>
        TestImages.WriteJpeg(_photos.Combine(path), TestImages.Quadrants(width, 48), TestImages.Exif(dateTimeOriginal: "2026:06:01 10:00:00"));

    private void Raw(string path, int seed) => _photos.WriteFile(path, seed);

    /// <summary>The photos listed once the library lists what is expected, by name; a scan is started when asked.</summary>
    private static async Task<Dictionary<string, AssetInfo>> ListedAsync(INeonSiftClient client, bool scan, params string[] expected)
    {
        if (scan)
        {
            await client.StartScanAsync(Token);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            // Read again once the scan rests: the page that first matched may be from the middle of
            // the scan, when a renamed file is still a missing one and a new one.
            if (await MatchesAsync() is not null && await client.GetIngestionStatusAsync(timeout.Token) is Idle && await MatchesAsync() is { } page)
            {
                Assert.Equal(expected.Length, page.Total);
                return page.Items.ToDictionary(photo => photo.FileName);
            }

            await Task.Delay(50, timeout.Token);
        }

        async Task<AssetPage?> MatchesAsync()
        {
            var page = await client.GetAssetsAsync(cancellationToken: timeout.Token);
            return page.Items.Select(photo => photo.FileName).Order().SequenceEqual(expected.Order()) ? page : null;
        }
    }

    /// <summary>
    /// The status once the scan has ended. A short scan never says it is scanning: until it ends the
    /// status is the idle one from before it, with the counts from before it, so a count of nothing
    /// while photos are listed is a scan still running.
    /// </summary>
    private static async Task<Idle> RestedAsync(INeonSiftClient client)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            if (await client.GetIngestionStatusAsync(timeout.Token) is Idle { Assets: > 0 } idle)
            {
                return idle;
            }

            await Task.Delay(50, timeout.Token);
        }
    }

    private static string[] Behind(AssetInfo photo) => [.. (photo.Paired ?? []).Select(file => file.FileName)];

    [Fact]
    public async Task A_folder_of_pairs_lists_half_as_many_photos_as_files_and_each_photo_names_its_raw()
    {
        Jpeg("trip/IMG_0001.JPG");
        Raw("trip/IMG_0001.CR2", 1);
        Jpeg("trip/img_0002.jpg", 72);
        Raw("trip/IMG_0002.rw2", 2);
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        var photos = await ListedAsync(client, scan: false, "IMG_0001.JPG", "img_0002.jpg");

        Assert.Equal(["IMG_0001.CR2"], Behind(photos["IMG_0001.JPG"]));
        var paired = Assert.Single(photos["img_0002.jpg"].Paired!);       // whatever the case of the letters
        Assert.Equal(("IMG_0002.rw2", "raw:rw2", 4096L, false), (paired.FileName, paired.MediaType, paired.FileSizeBytes, paired.IsMissing));

        // Counted once everywhere a person is told how many: the status, the identifiers of a selection, the details.
        Assert.Equal(2, Assert.Single(await client.GetRootsAsync(Token)).Photos);      // the folder's own count, on the Folders screen
        var idle = await RestedAsync(client);
        Assert.Equal((2, 2), (idle.Assets, idle.Browsable));
        var ids = await client.GetAssetIdsBetweenAsync(photos["IMG_0001.JPG"].AssetId, photos["img_0002.jpg"].AssetId, 0, 100, cancellationToken: Token);
        Assert.Equal(2, ids.Total);
        Assert.Equal(photos.Values.Select(photo => photo.AssetId).Order(), ids.Ids.Order());
        Assert.Equal(["IMG_0001.CR2"], Behind((await client.GetAssetAsync(photos["IMG_0001.JPG"].AssetId, Token))!.Asset));

        // The RAW is still a file with details of its own, for the one who asks for it by its id.
        Assert.Equal("IMG_0001.CR2", (await client.GetAssetAsync(photos["IMG_0001.JPG"].Paired![0].AssetId, Token))!.Asset.FileName);

        // A stretch of the list cannot begin at a file that is behind another: the list does not hold it.
        var stretch = await client.GetAssetIdsBetweenAsync(paired.AssetId, photos["IMG_0001.JPG"].AssetId, 0, 100, cancellationToken: Token);
        Assert.Equal([paired.AssetId], stretch.NotListed);
    }

    [Fact]
    public async Task The_odd_cases_several_raws_a_jpeg_made_from_a_raw_two_folders_and_a_raw_alone()
    {
        Jpeg("a/both.jpg");
        Raw("a/both.cr2", 1);
        Raw("a/both.dng", 2);               // the camera's RAW and a converted one: both are behind the JPEG
        Jpeg("a/IMG.JPG", 72);
        Raw("a/IMG.RW2", 3);
        Jpeg("a/IMG.RW2.jpg", 80);          // named IMG.RW2, not IMG: a photo of its own
        Jpeg("b/split.jpg", 88);
        Raw("c/split.cr2", 4);              // another folder: two photos
        Raw("a/alone.nef", 5);              // no JPEG: a photo of its own
        Raw("a/twins.cr2", 6);
        Raw("a/twins.dng", 7);              // two RAWs and no JPEG: two photos
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        var photos = await ListedAsync(client, scan: false, "both.jpg", "IMG.JPG", "IMG.RW2.jpg", "split.jpg", "split.cr2", "alone.nef", "twins.cr2", "twins.dng");

        Assert.Equal(["both.cr2", "both.dng"], Behind(photos["both.jpg"]));
        Assert.Equal(["IMG.RW2"], Behind(photos["IMG.JPG"]));
        Assert.All(new[] { "IMG.RW2.jpg", "split.jpg", "split.cr2", "alone.nef", "twins.cr2", "twins.dng" }, name => Assert.Null(photos[name].Paired));
    }

    [Fact]
    public async Task A_pair_follows_its_files_as_they_come_go_and_are_renamed()
    {
        Raw("trip/one.cr2", 1);
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        var alone = (await ListedAsync(client, scan: false, "one.cr2"))["one.cr2"];

        // The JPEG is put beside it: one photo, and it is the JPEG.
        Jpeg("trip/one.jpg");
        var paired = (await ListedAsync(client, scan: true, "one.jpg"))["one.jpg"];
        Assert.Equal(alone.AssetId, Assert.Single(paired.Paired!).AssetId);

        // The RAW is renamed: two photos.
        File.Move(_photos.Combine("trip/one.cr2"), _photos.Combine("trip/other.cr2"));
        var apart = await ListedAsync(client, scan: true, "one.jpg", "other.cr2");
        Assert.Null(apart["one.jpg"].Paired);

        // And back, and then the JPEG is deleted: the RAW is the photo, and the JPEG is listed as the missing file it is.
        File.Move(_photos.Combine("trip/other.cr2"), _photos.Combine("trip/one.cr2"));
        await ListedAsync(client, scan: true, "one.jpg");
        File.Delete(_photos.Combine("trip/one.jpg"));
        var left = await ListedAsync(client, scan: true, "one.jpg", "one.cr2");
        Assert.True(left["one.jpg"].IsMissing);
        Assert.Null(left["one.cr2"].Paired);

        // The RAW of a pair goes: the JPEG stays one photo, and says its RAW is missing.
        Jpeg("trip/one.jpg");
        await ListedAsync(client, scan: true, "one.jpg");
        File.Delete(_photos.Combine("trip/one.cr2"));
        await client.StartScanAsync(Token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while ((await client.GetAssetsAsync(cancellationToken: timeout.Token)).Items is not [{ Paired: [{ IsMissing: true }] }])
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    [Fact]
    public async Task A_filter_on_the_kind_of_file_finds_a_pair_by_either_file_and_offers_both_kinds()
    {
        Jpeg("trip/pair.jpg");
        Raw("trip/pair.cr2", 1);
        Jpeg("trip/plain.jpg", 72);
        Raw("trip/alone.nef", 2);
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        await ListedAsync(client, scan: false, "pair.jpg", "plain.jpg", "alone.nef");

        async Task<string[]> OfAsync(params string[] types) =>
            [.. (await client.GetAssetsAsync(filter: new PhotoFilter(FileTypes: types), cancellationToken: Token)).Items.Select(photo => photo.FileName).Order()];

        Assert.Equal(["pair.jpg"], await OfAsync("raw:cr2"));
        Assert.Equal(["alone.nef", "pair.jpg"], await OfAsync(PhotoFilter.AnyRaw));
        Assert.Equal(["pair.jpg", "plain.jpg"], await OfAsync("jpeg"));
        Assert.Equal(["alone.nef"], await OfAsync("raw:nef"));
        Assert.Single((await client.GetAssetsAsync(filter: new PhotoFilter(FileTypes: ["raw:cr2", "jpeg"]), take: 1, cancellationToken: Token)).Items);
        Assert.Equal(2, (await client.GetAssetsAsync(filter: new PhotoFilter(FileTypes: ["raw:cr2", "jpeg"]), cancellationToken: Token)).Total);

        // The kind that is only ever behind a JPEG is a kind to choose.
        Assert.Equal(["jpeg", "raw:cr2", "raw:nef"], (await client.GetFilterChoicesAsync(Token)).FileTypes);
    }

    [Fact]
    public async Task An_album_and_a_tag_hold_a_pair_as_one_photo_with_both_its_files()
    {
        Jpeg("trip/pair.jpg");
        Raw("trip/pair.cr2", 1);
        Jpeg("trip/plain.jpg", 72);
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        var photos = await ListedAsync(client, scan: false, "pair.jpg", "plain.jpg");
        var pair = photos["pair.jpg"];

        var album = await client.CreateAlbumAsync("Trip", Token);
        var added = await client.AddToAlbumAsync(album.AlbumId, [pair.AssetId, photos["plain.jpg"].AssetId], Token);
        Assert.Equal((2, 0, 2L), (added!.Changed, added.Unchanged, added.Album.Photos));       // two photos, not three files
        var tagged = await client.TagAsync("keep", [pair.AssetId], Token);
        Assert.Equal((1, 1L), (tagged.Changed, tagged.Tag!.Photos));
        Assert.Equal(2, (await client.GetAssetsAsync(filter: new PhotoFilter(Album: album.AlbumId), cancellationToken: Token)).Total);
        Assert.Equal(["pair.jpg"], (await client.GetAssetsAsync(filter: new PhotoFilter(Tags: [tagged.Tag.TagId]), cancellationToken: Token)).Items.Select(photo => photo.FileName));

        // Both files are in it: the file of albums and tags names the RAW too, so it is the photo still when its JPEG is gone.
        var kept = JsonSerializer.Deserialize(await client.ExportKeepAsync(Token), NeonSiftJsonContext.Default.KeepFile)!;
        Assert.Equal(3, kept.Albums.Single().Photos.Count);
        Assert.Equal(2, kept.Tags.Single().Photos.Count);
        File.Delete(_photos.Combine("trip/pair.jpg"));
        await ListedAsync(client, scan: true, "pair.jpg", "pair.cr2", "plain.jpg");
        Assert.Equal(
            ["pair.cr2", "plain.jpg"],
            (await client.GetAssetsAsync(filter: new PhotoFilter(Album: album.AlbumId), cancellationToken: Token)).Items.Select(photo => photo.FileName).Order());
        Assert.Equal(1, (await client.GetTagsAsync(Token)).Single().Photos);

        // Back together, it is taken out as one, and untagged as one.
        Jpeg("trip/pair.jpg");
        pair = (await ListedAsync(client, scan: true, "pair.jpg", "plain.jpg"))["pair.jpg"];
        var removed = await client.RemoveFromAlbumAsync(album.AlbumId, [pair.AssetId], Token);
        Assert.Equal((1, 1L), (removed!.Changed, removed.Album.Photos));
        Assert.Single(JsonSerializer.Deserialize(await client.ExportKeepAsync(Token), NeonSiftJsonContext.Default.KeepFile)!.Albums.Single().Photos);
        await client.UntagAsync(tagged.Tag.TagId, [pair.AssetId], Token);
        Assert.Empty(await client.GetTagsAsync(Token));
    }

    [Fact]
    public async Task What_was_done_with_the_raw_alone_is_the_pairs_once_its_jpeg_is_beside_it()
    {
        Raw("trip/one.cr2", 1);
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        var raw = (await ListedAsync(client, scan: false, "one.cr2"))["one.cr2"];
        var album = await client.CreateAlbumAsync("Trip", Token);
        await client.AddToAlbumAsync(album.AlbumId, [raw.AssetId], Token);
        await client.TagAsync("keep", [raw.AssetId], Token);

        Jpeg("trip/one.jpg");
        await ListedAsync(client, scan: true, "one.jpg");

        Assert.Equal(["one.jpg"], (await client.GetAssetsAsync(filter: new PhotoFilter(Album: album.AlbumId), cancellationToken: Token)).Items.Select(photo => photo.FileName));
        Assert.Equal(1, (await client.GetAlbumsAsync(Token)).Single().Photos);
        Assert.Equal(1, (await client.GetTagsAsync(Token)).Single().Photos);
    }

    [Fact]
    public async Task A_file_of_albums_that_names_the_jpeg_alone_puts_the_raw_in_the_album_too()
    {
        Jpeg("trip/pair.jpg");
        Raw("trip/pair.cr2", 1);
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        var pair = (await ListedAsync(client, scan: false, "pair.jpg"))["pair.jpg"];
        var album = await client.CreateAlbumAsync("Trip", Token);
        await client.AddToAlbumAsync(album.AlbumId, [pair.AssetId], Token);

        // As a file written before the RAW was beside the JPEG: it lists the JPEG only.
        var kept = JsonSerializer.Deserialize(await client.ExportKeepAsync(Token), NeonSiftJsonContext.Default.KeepFile)!;
        var jpeg = kept.Photos.Single(photo => photo.Path.EndsWith(".jpg", StringComparison.Ordinal));
        var alone = kept with { Photos = [jpeg], Albums = [kept.Albums.Single() with { Photos = [jpeg.Photo] }] };
        await client.DeleteAlbumAsync(album.AlbumId, Token);
        await client.ImportKeepAsync(JsonSerializer.Serialize(alone, NeonSiftJsonContext.Default.KeepFile), Token);

        Assert.Equal(2, JsonSerializer.Deserialize(await client.ExportKeepAsync(Token), NeonSiftJsonContext.Default.KeepFile)!.Albums.Single().Photos.Count);
        File.Delete(_photos.Combine("trip/pair.jpg"));
        await ListedAsync(client, scan: true, "pair.jpg", "pair.cr2");
        var back = Assert.Single(await client.GetAlbumsAsync(Token));
        Assert.Equal(["pair.cr2"], (await client.GetAssetsAsync(filter: new PhotoFilter(Album: back.AlbumId), cancellationToken: Token)).Items.Select(photo => photo.FileName));
    }

    [Fact]
    public async Task A_search_by_name_finds_a_pair_once_also_by_the_name_of_its_raw()
    {
        Jpeg("trip/harbor.jpg");
        Raw("trip/harbor.cr2", 1);
        Jpeg("trip/plain.jpg", 72);
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        await ListedAsync(client, scan: false, "harbor.jpg", "plain.jpg");

        var byWord = await client.SearchAsync(new SearchRequest("harbor"), Token);
        var hit = Assert.Single(byWord.Hits);
        Assert.Equal("harbor.jpg", hit.Asset.FileName);
        Assert.Equal(["harbor.cr2"], Behind(hit.Asset));

        var byRaw = await client.SearchAsync(new SearchRequest("harbor.cr2"), Token);
        Assert.Equal("harbor.jpg", Assert.Single(byRaw.Hits).Asset.FileName);
    }

    [Fact]
    public async Task A_catalog_from_before_pairs_has_them_when_the_engine_next_starts_without_a_scan()
    {
        // As version 0.1 and the earlier builds of 0.2 left it: two rows, and the RAW in an album.
        await using (var old = new CatalogDatabase(new CatalogOptions(_factory.DataDirectory), NullLogger<CatalogDatabase>.Instance, [.. Migrator.Embedded.Take(13)]))
        {
            await old.WriteAsync(
                (connection, transaction) =>
                {
                    Add(connection, transaction, @"trip\one.jpg", "jpeg");
                    var raw = Add(connection, transaction, @"trip\one.cr2", "raw:cr2");
                    Add(connection, transaction, @"trip\two.jpg", "jpeg");
                    using var album = connection.Command(
                        """
                        INSERT INTO Albums (AlbumId, Name, CreatedUtc) VALUES (1, 'Trip', '2026-01-01T00:00:00.0000000Z');
                        INSERT INTO MarkedPhotos (PhotoId, AssetId, VolumeId, RelativePath) SELECT 1, AssetId, VolumeId, RelativePath FROM Assets WHERE AssetId = @raw;
                        INSERT INTO AlbumPhotos (AlbumId, PhotoId, AddedUtc) VALUES (1, 1, '2026-01-01T00:00:00.0000000Z');
                        """, transaction);
                    return album.With("@raw", raw).ExecuteNonQuery();
                }, Token);
        }

        SqliteConnection.ClearAllPools();
        var client = _factory.CreateNeonSiftClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        AssetPage page;
        while ((page = await client.GetAssetsAsync(cancellationToken: timeout.Token)).Total != 2)
        {
            await Task.Delay(50, timeout.Token);
        }

        Assert.Equal(["one.cr2"], Behind(page.Items.Single(photo => photo.FileName == "one.jpg")));
        var album = Assert.Single(await client.GetAlbumsAsync(Token));
        Assert.Equal(1, album.Photos);
        Assert.Equal(["one.jpg"], (await client.GetAssetsAsync(filter: new PhotoFilter(Album: album.AlbumId), cancellationToken: Token)).Items.Select(photo => photo.FileName));
    }

    // ---- The rule, over rows.

    private CatalogDatabase Open() => new(new CatalogOptions(_data.Path), NullLogger<CatalogDatabase>.Instance);

    private static readonly Guid s_drive = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid s_other = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static long Add(SqliteConnection connection, SqliteTransaction transaction, string path, string type, Guid? drive = null, bool missing = false, int state = 2)
    {
        using var volume = connection.Command("INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES (@id, 'Disk', 0, '2026-01-01T00:00:00.0000000Z') ON CONFLICT DO NOTHING;", transaction);
        volume.With("@id", (drive ?? s_drive).ToDbText()).ExecuteNonQuery();
        using var command = connection.Command(
            """
            INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, IsMissing)
            VALUES (@volume, @path, 1, '2026-01-01T00:00:00.0000000Z', @type, @state, '2026-01-01T00:00:00.0000000Z', @missing) RETURNING AssetId;
            """, transaction);
        return (long)command.With("@volume", (drive ?? s_drive).ToDbText()).With("@path", path).With("@type", type).With("@state", state).With("@missing", missing ? 1 : 0).ExecuteScalar()!;
    }

    private static Dictionary<string, string?> Sides(SqliteConnection connection)
    {
        using var command = connection.Command("SELECT a.RelativePath, s.RelativePath FROM Assets a LEFT JOIN Assets s ON s.AssetId = a.PairedWith ORDER BY a.RelativePath;");
        using var reader = command.ExecuteReader();
        var sides = new Dictionary<string, string?>();
        while (reader.Read())
        {
            sides[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetString(1);
        }

        return sides;
    }

    [Fact]
    public async Task Which_file_is_shown_and_which_hides_nothing()
    {
        await using var database = Open();
        var changed = await database.WriteAsync(
            (connection, transaction) =>
            {
                Add(connection, transaction, @"d\heif.HIF", "heif");
                Add(connection, transaction, @"d\heif.cr3", "raw:cr3");                 // a HEIF is shown when there is no JPEG
                Add(connection, transaction, @"d\three.heic", "heif");
                Add(connection, transaction, @"d\three.jpg", "jpeg");
                Add(connection, transaction, @"d\three.dng", "raw:dng");                // the JPEG before the HEIF, which stays a photo of its own
                Add(connection, transaction, @"d\two.jpeg", "jpeg");
                Add(connection, transaction, @"d\two.jpg", "jpeg");
                Add(connection, transaction, @"d\two.arw", "raw:arw");                  // of two JPEGs, the one seen first
                Add(connection, transaction, @"d\failed.jpg", "jpeg", state: 100);
                Add(connection, transaction, @"d\failed.nef", "raw:nef");               // a JPEG that cannot be read hides nothing
                Add(connection, transaction, @"d\gone.jpg", "jpeg", missing: true);
                Add(connection, transaction, @"d\gone.nef", "raw:nef");                 // nor one whose file is gone
                Add(connection, transaction, @"d\lost.jpg", "jpeg");
                Add(connection, transaction, @"d\lost.nef", "raw:nef", missing: true);  // a RAW whose file is gone stays behind its JPEG
                Add(connection, transaction, @"d\new.jpg", "jpeg", state: 0);
                Add(connection, transaction, @"d\new.nef", "raw:nef", state: 0);        // found and not read yet: a pair already
                Add(connection, transaction, @"d\edit.tif", "tiff");
                Add(connection, transaction, @"d\edit.png", "png");
                Add(connection, transaction, @"d\edit.orf", "raw:orf");                 // a TIFF or a PNG is somebody's work, not the camera's JPEG
                Add(connection, transaction, @"d\drive.jpg", "jpeg");
                Add(connection, transaction, @"d\drive.raf", "raw:raf", s_other);       // the same folder and name on another drive
                Add(connection, transaction, @"top.jpg", "jpeg");
                Add(connection, transaction, @"top.pef", "raw:pef");                    // in no folder at all
                Add(connection, transaction, @"d.x\noext", "jpeg");
                Add(connection, transaction, @"d.x\noext.srw", "raw:srw");              // a dot in the folder's name is not the file's
                return PairStore.Refresh(connection, transaction);
            }, Token);

        Assert.Equal(7, changed);
        Assert.Equal(
            new Dictionary<string, string?>
            {
                [@"d\heif.cr3"] = @"d\heif.HIF", [@"d\three.dng"] = @"d\three.jpg", [@"d\two.arw"] = @"d\two.jpeg", [@"d\lost.nef"] = @"d\lost.jpg",
                [@"d\new.nef"] = @"d\new.jpg", [@"top.pef"] = @"top.jpg", [@"d.x\noext.srw"] = @"d.x\noext",
            },
            database.Read(Sides).Where(side => side.Value is not null).ToDictionary());

        // Asked again, nothing changes; and a row put behind another by anything else is set free.
        Assert.Equal(0, await database.WriteAsync(PairStore.Refresh, Token));
        var again = await database.WriteAsync(
            (connection, transaction) =>
            {
                using var wrong = connection.Command(@"UPDATE Assets SET PairedWith = (SELECT AssetId FROM Assets WHERE RelativePath = 'top.jpg') WHERE RelativePath IN ('d\edit.png', 'd\failed.nef');", transaction);
                wrong.ExecuteNonQuery();
                return PairStore.Refresh(connection, transaction);
            }, Token);
        Assert.Equal(2, again);
        Assert.Equal(7, database.Read(Sides).Count(side => side.Value is not null));
    }

    private static List<string> In(SqliteConnection connection, string table)
    {
        using var command = connection.Command($"SELECT a.RelativePath FROM {table} p JOIN MarkedPhotos m ON m.PhotoId = p.PhotoId JOIN Assets a ON a.AssetId = m.AssetId ORDER BY a.RelativePath;");
        using var reader = command.ExecuteReader();
        var paths = new List<string>();
        while (reader.Read())
        {
            paths.Add(reader.GetString(0));
        }

        return paths;
    }

    [Fact]
    public async Task Every_file_of_a_pair_is_in_what_any_of_them_is_in_however_and_whenever_it_got_there()
    {
        await using var database = Open();
        var now = DateTimeOffset.UtcNow;

        // Three files that become one photo, each somewhere the others are not: one RAW in an album, the other under a tag.
        var (album, jpeg) = await database.WriteAsync(
            (connection, transaction) =>
            {
                var cr2 = Add(connection, transaction, @"d\one.cr2", "raw:cr2");
                var dng = Add(connection, transaction, @"d\one.dng", "raw:dng");
                var shown = Add(connection, transaction, @"d\one.jpg", "jpeg");
                var made = AlbumStore.Create(connection, transaction, "Trip", now)!.Value;
                AlbumStore.Add(connection, transaction, made, [cr2], now);
                TagStore.Add(connection, transaction, "keep", [dng]);
                Assert.Equal(2, PairStore.Refresh(connection, transaction));
                return (made, shown);
            }, Token);
        Assert.Equal([@"d\one.cr2", @"d\one.dng", @"d\one.jpg"], database.Read(connection => In(connection, "AlbumPhotos")));
        Assert.Equal([@"d\one.cr2", @"d\one.dng", @"d\one.jpg"], database.Read(connection => In(connection, "PhotoTags")));
        Assert.Equal(1, database.Read(connection => AlbumStore.Get(connection, album))!.Photos);
        Assert.Equal(1, database.Read(connection => TagStore.List(connection)).Single().Photos);

        // A mark that reaches the JPEG after the pair is there, as a lost photo found again does and a file read in:
        // not through AlbumStore.Add. The next look puts the RAW files where the JPEG is.
        await database.WriteAsync(
            (connection, transaction) =>
            {
                using var second = connection.Command(
                    """
                    INSERT INTO Albums (Name, CreatedUtc) VALUES ('Later', '2026-01-01T00:00:00.0000000Z');
                    INSERT INTO AlbumPhotos (AlbumId, PhotoId, AddedUtc)
                    SELECT (SELECT AlbumId FROM Albums WHERE Name = 'Later'), PhotoId, '2026-01-01T00:00:00.0000000Z' FROM MarkedPhotos WHERE AssetId = @jpeg;
                    """, transaction);
                second.With("@jpeg", jpeg).ExecuteNonQuery();
                Assert.Equal(0, PairStore.Refresh(connection, transaction));        // no pair changed, and still
                return 0;
            }, Token);
        Assert.Equal(6, database.Read(connection => In(connection, "AlbumPhotos")).Count);
        Assert.Equal(0, await database.WriteAsync(PairStore.Share, Token));          // and nothing more the next time

        // A pair nobody put anywhere gets no mark: only what is used is kept track of.
        await database.WriteAsync(
            (connection, transaction) =>
            {
                Add(connection, transaction, @"d\two.cr2", "raw:cr2");
                Add(connection, transaction, @"d\two.jpg", "jpeg");
                return PairStore.Refresh(connection, transaction);
            }, Token);
        Assert.Equal(3L, database.Read(connection => (long)connection.Command("SELECT COUNT(*) FROM MarkedPhotos;").ExecuteScalar()!));
    }

    [Fact]
    public async Task Many_pairs_at_once_go_into_an_album_with_their_raw_files_and_a_first_look_can_be_given_up()
    {
        await using var database = Open();
        var now = DateTimeOffset.UtcNow;
        var jpegs = await database.WriteAsync(
            (connection, transaction) =>
            {
                var ids = new List<long>();
                for (var i = 0; i < 1200; i++)
                {
                    ids.Add(Add(connection, transaction, $@"d\{i}.jpg", "jpeg"));
                    Add(connection, transaction, $@"d\{i}.nef", "raw:nef");
                }

                return ids;
            }, Token);

        // Given up part way: nothing of it is kept, and the next look does all of it.
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => database.WriteAsync((connection, transaction) => PairStore.Refresh(connection, transaction, stopped.Token), Token));
        Assert.Equal(2400, database.Read(AssetStore.CountAll));
        Assert.Equal(1200, await database.WriteAsync(PairStore.Refresh, Token));

        // More than are asked about one at a time (PairStore.BehindOf).
        var album = await database.WriteAsync(
            (connection, transaction) =>
            {
                var made = AlbumStore.Create(connection, transaction, "All", now)!.Value;
                Assert.Equal((1200, 0, 0), AlbumStore.Add(connection, transaction, made, jpegs, now));
                return made;
            }, Token);
        Assert.Equal(1200, database.Read(connection => AlbumStore.Get(connection, album))!.Photos);
        Assert.Equal(2400, database.Read(connection => In(connection, "AlbumPhotos")).Count);
        Assert.Equal((600, 0, 0), await database.WriteAsync((connection, transaction) => AlbumStore.Remove(connection, transaction, album, jpegs.Take(600)), Token));
        Assert.Equal(1200, database.Read(connection => In(connection, "AlbumPhotos")).Count);
    }

    [Fact]
    public async Task When_the_shown_files_row_goes_its_raw_is_a_photo_again_and_the_grid_is_read_from_its_indexes()
    {
        await using var database = Open();
        await database.WriteAsync(
            (connection, transaction) =>
            {
                Add(connection, transaction, @"d\one.jpg", "jpeg");
                Add(connection, transaction, @"d\one.cr2", "raw:cr2");
                PairStore.Refresh(connection, transaction);
                using var delete = connection.Command(@"DELETE FROM Assets WHERE RelativePath = 'd\one.jpg';", transaction);
                return delete.ExecuteNonQuery();
            }, Token);
        Assert.Equal(new Dictionary<string, string?> { [@"d\one.cr2"] = null }, database.Read(Sides));
        Assert.Equal(1, database.Read(AssetStore.CountAll));

        // The queries AssetStore runs. The indexes are partial: SQLite uses them only while the
        // WHERE here is what migration 014 says, and a page that sorts instead fails this.
        string Plan(string sql) => database.Read(connection =>
        {
            using var command = connection.Command("EXPLAIN QUERY PLAN " + sql);
            using var reader = command.ExecuteReader();
            var steps = new List<string>();
            while (reader.Read())
            {
                steps.Add(reader.GetString(3));
            }

            return string.Join(" | ", steps);
        });

        var page = Plan($"SELECT AssetId FROM Assets WHERE {PairStore.Shown} ORDER BY COALESCE(CapturedAt, FirstSeenUtc) DESC, AssetId DESC LIMIT 100 OFFSET 50000;");
        Assert.Contains("IX_Assets_Browse", page, StringComparison.Ordinal);
        Assert.DoesNotContain("TEMP B-TREE", page, StringComparison.Ordinal);
        Assert.Contains("IX_Assets_Browse", Plan($"SELECT COUNT(*) FROM Assets WHERE {PairStore.Shown};"), StringComparison.Ordinal);
        Assert.Contains("IX_Assets_Behind", Plan(PairStore.Behind), StringComparison.Ordinal);
        Assert.Contains("IX_Assets_Behind", Plan("SELECT AssetId FROM Assets WHERE PairedWith = 5;"), StringComparison.Ordinal);       // what a deleted row's RAW is found by
        using var filtered = database.Read(connection => AssetStore.FilteredCommand(connection, new PhotoFilter(FileTypes: ["raw:cr2"])));
        Assert.DoesNotContain("TEMP B-TREE", Plan(filtered.CommandText.Replace("@type0", "'raw:cr2'", StringComparison.Ordinal)), StringComparison.Ordinal);
    }
}
