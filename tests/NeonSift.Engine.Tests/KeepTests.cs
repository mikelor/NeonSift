using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NeonSift.Client;
using NeonSift.Contracts;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Engine.Api;
using NeonSift.Engine.Data;
using NeonSift.Engine.Volumes;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>
/// Albums and tags as a file, and read back in (F2.14, #174), through the engine's API over
/// real scanned photos: into the catalog they came from, and into one made anew.
/// </summary>
public sealed class KeepTests : IAsyncDisposable
{
    private readonly EngineFactory _factory = new();
    private readonly TempFolder _photos = new("neonsift-keep");
    private readonly List<EngineFactory> _others = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        foreach (var other in _others)
        {
            await other.DisposeAsync();
        }

        _photos.Dispose();
    }

    /// <summary>An engine with a catalog of its own, as after <c>catalog.db</c> was deleted.</summary>
    private INeonSiftClient Anew()
    {
        _others.Add(new EngineFactory());
        return _others[^1].CreateNeonSiftClient();
    }

    private void Write()
    {
        TestImages.WriteJpeg(_photos.Combine("trip/june.jpg"), TestImages.Quadrants(64, 48), TestImages.Exif(dateTimeOriginal: "2026:06:01 10:00:00"));
        TestImages.WriteJpeg(_photos.Combine("trip/may.jpg"), TestImages.Quadrants(48, 64), TestImages.Exif(dateTimeOriginal: "2026:05:01 10:00:00"));
        TestImages.WriteJpeg(_photos.Combine("home/april.jpg"), TestImages.Quadrants(80, 48), TestImages.Exif(dateTimeOriginal: "2026:04:01 10:00:00"));
    }

    private async Task<Dictionary<string, AssetInfo>> WatchAsync(INeonSiftClient client, string folder, int photos)
    {
        await client.AddRootAsync(folder, Token);
        return await ScannedAsync(client, photos);
    }

    private static async Task<Dictionary<string, AssetInfo>> ScannedAsync(INeonSiftClient client, int photos)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!(await client.GetIngestionStatusAsync(timeout.Token) is Idle idle && idle.Browsable == photos))
        {
            await Task.Delay(50, timeout.Token);
        }

        return (await client.GetAssetsAsync(cancellationToken: Token)).Items.ToDictionary(photo => photo.FileName);
    }

    /// <summary>The album "Coast" with june and may, the empty album "Empty", "beach" on may and april, "Été" on june.</summary>
    private static async Task MakeAsync(INeonSiftClient client, Dictionary<string, AssetInfo> photos)
    {
        var coast = await client.CreateAlbumAsync("Coast", Token);
        await client.AddToAlbumAsync(coast.AlbumId, [photos["june.jpg"].AssetId, photos["may.jpg"].AssetId], Token);
        await client.CreateAlbumAsync("Empty", Token);
        await client.TagAsync("beach", [photos["may.jpg"].AssetId, photos["april.jpg"].AssetId], Token);
        await client.TagAsync("Été", [photos["june.jpg"].AssetId], Token);
    }

    private static async Task<string[]> InAsync(INeonSiftClient client, string album) =>
        [.. (await client.GetAssetsAsync(filter: new PhotoFilter(Album: (await client.GetAlbumsAsync(Token)).Single(one => one.Name == album).AlbumId), cancellationToken: Token)).Items.Select(photo => photo.FileName)];

    private static async Task<string[]> TaggedAsync(INeonSiftClient client, string tag) =>
        [.. (await client.GetAssetsAsync(filter: new PhotoFilter(Tags: [(await client.GetTagsAsync(Token)).Single(one => one.Name == tag).TagId]), cancellationToken: Token)).Items.Select(photo => photo.FileName)];

    [Fact]
    public async Task The_file_is_json_a_person_can_read_and_names_each_photo_by_its_place_and_content()
    {
        Write();
        var client = _factory.CreateNeonSiftClient();
        await MakeAsync(client, await WatchAsync(client, _photos.Path, 3));

        var text = await client.ExportKeepAsync(Token);

        // Lines, the names of the format, and letters as they are.
        Assert.Contains("\n  \"format\": \"neonsift-albums-and-tags\",", text, StringComparison.Ordinal);
        Assert.Contains("\"name\": \"Été\"", text, StringComparison.Ordinal);
        var file = JsonSerializer.Deserialize(text, NeonSiftJsonContext.Default.KeepFile)!;
        Assert.Equal((KeepFile.FormatName, 1), (file.Format, file.Version));

        // Three photos, each with the path from its drive's root and the hash of what it held; no number of the catalog is needed to find one.
        Assert.Equal(3, file.Photos.Count);
        Assert.All(file.Photos, photo => Assert.Matches("^[0-9a-f]{32}$", photo.Hash));
        Assert.Equal(["april.jpg", "june.jpg", "may.jpg"], file.Photos.Select(photo => Path.GetFileName(photo.Path)).Order());
        Assert.All(file.Photos, photo => Assert.False(Path.IsPathRooted(photo.Path)));
        var drive = Assert.Single(file.Volumes);
        Assert.All(file.Photos, photo => Assert.Equal(drive.Volume, photo.Volume));

        string[] Of(IEnumerable<long> photos) => [.. photos.Select(id => Path.GetFileName(file.Photos.Single(photo => photo.Photo == id).Path)).Order()];
        Assert.Equal(["Coast", "Empty"], file.Albums.Select(album => album.Name));
        Assert.Equal(["june.jpg", "may.jpg"], Of(file.Albums[0].Photos));
        Assert.Empty(file.Albums[1].Photos);
        Assert.Equal(["beach", "Été"], file.Tags.Select(tag => tag.Name));
        Assert.Equal(["april.jpg", "may.jpg"], Of(file.Tags[0].Photos));

        // A library with nothing made is still a file, with nothing in it.
        var empty = JsonSerializer.Deserialize(await Anew().ExportKeepAsync(Token), NeonSiftJsonContext.Default.KeepFile)!;
        Assert.Equal((0, 0, 0), (empty.Photos.Count, empty.Albums.Count, empty.Tags.Count));
    }

    [Fact]
    public async Task Read_into_the_catalog_it_came_from_the_file_changes_nothing_and_brings_back_what_was_removed_since()
    {
        Write();
        var client = _factory.CreateNeonSiftClient();
        var photos = await WatchAsync(client, _photos.Path, 3);
        await MakeAsync(client, photos);
        var text = await client.ExportKeepAsync(Token);

        var same = await client.ImportKeepAsync(text, Token);
        Assert.Equal((0, 2, 0, 2), (same.AlbumsMade, same.AlbumsThere, same.TagsMade, same.TagsThere));
        Assert.Equal((3, 3, 0, 0, 0), (same.Photos, same.Found, same.Waiting, same.NotFound, same.Added));
        Assert.Empty(same.WaitingNames);
        Assert.Empty(same.NotFoundNames);

        // An album deleted, a photo taken out of nothing else, a tag gone with its last photo, and things made since.
        var albums = await client.GetAlbumsAsync(Token);
        await client.DeleteAlbumAsync(albums.Single(album => album.Name == "Coast").AlbumId, Token);
        await client.UntagAsync((await client.GetTagsAsync(Token)).Single(tag => tag.Name == "Été").TagId, [photos["june.jpg"].AssetId], Token);
        var later = await client.CreateAlbumAsync("Later", Token);
        await client.AddToAlbumAsync(later.AlbumId, [photos["april.jpg"].AssetId], Token);
        await client.TagAsync("BEACH", [photos["june.jpg"].AssetId], Token);

        var back = await client.ImportKeepAsync(text, Token);
        Assert.Equal((1, 1, 1, 1), (back.AlbumsMade, back.AlbumsThere, back.TagsMade, back.TagsThere));
        Assert.Equal((3, 3, 3), (back.Photos, back.Found, back.Added));     // two in the album, one tag put back

        // What the file holds is back; nothing made since is removed or renamed.
        Assert.Equal(["june.jpg", "may.jpg"], await InAsync(client, "Coast"));
        Assert.Equal(["april.jpg"], await InAsync(client, "Later"));
        Assert.Equal(["june.jpg"], await TaggedAsync(client, "Été"));
        Assert.Equal(["june.jpg", "may.jpg", "april.jpg"], await TaggedAsync(client, "beach"));
        Assert.Equal(["Coast", "Empty", "Later"], (await client.GetAlbumsAsync(Token)).Select(album => album.Name));

        // And a third time is nothing more.
        Assert.Equal(0, (await client.ImportKeepAsync(text, Token)).Added);
    }

    [Fact]
    public async Task Albums_and_tags_come_back_in_a_catalog_made_anew_once_the_folders_are_added_again()
    {
        Write();
        var first = _factory.CreateNeonSiftClient();
        await MakeAsync(first, await WatchAsync(first, _photos.Path, 3));
        var text = await first.ExportKeepAsync(Token);

        // The catalog is gone. Before any folder is added the new one knows no drive: nothing can be kept, and every photo is named.
        var client = Anew();
        var early = await client.ImportKeepAsync(text, Token);
        Assert.Equal((3, 0, 0, 3, 0), (early.Photos, early.Found, early.Waiting, early.NotFound, early.Added));
        Assert.Equal(3, early.NotFoundNames.Count);
        Assert.Contains(early.NotFoundNames, name => name.EndsWith(Path.Combine("trip", "june.jpg"), StringComparison.Ordinal));
        Assert.Equal(["Coast", "Empty"], (await client.GetAlbumsAsync(Token)).Select(album => album.Name));       // the albums are made; they hold nothing yet
        Assert.Empty(await client.GetTagsAsync(Token));

        // One of the two folders is added: its photos are found, and the one in the other folder waits, by name.
        await WatchAsync(client, _photos.Combine("trip"), 2);
        var some = await client.ImportKeepAsync(text, Token);
        Assert.Equal((3, 2, 1, 0), (some.Photos, some.Found, some.Waiting, some.NotFound));
        Assert.EndsWith(Path.Combine("home", "april.jpg"), Assert.Single(some.WaitingNames), StringComparison.Ordinal);
        Assert.Equal(["june.jpg", "may.jpg"], await InAsync(client, "Coast"));
        Assert.Equal(["may.jpg"], await TaggedAsync(client, "beach"));
        Assert.Equal(["june.jpg"], await TaggedAsync(client, "Été"));

        // The other folder is added: the photo that waited has its tag with no file read in again.
        await WatchAsync(client, _photos.Combine("home"), 3);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while ((await TaggedAsync(client, "beach")).Length < 2)
        {
            await Task.Delay(50, timeout.Token);
        }

        Assert.Equal(["may.jpg", "april.jpg"], await TaggedAsync(client, "beach"));
        var all = await client.ImportKeepAsync(text, Token);
        Assert.Equal((3, 3, 0, 0, 0), (all.Photos, all.Found, all.Waiting, all.NotFound, all.Added));
        Assert.Equal(new[] { 2L, 0L }, (await client.GetAlbumsAsync(Token)).Select(album => album.Photos));
    }

    [Fact]
    public async Task A_photo_moved_or_edited_since_the_file_was_written_is_still_the_same_photo()
    {
        Write();
        var first = _factory.CreateNeonSiftClient();
        await MakeAsync(first, await WatchAsync(first, _photos.Path, 3));
        var text = await first.ExportKeepAsync(Token);

        // Moved to another folder and renamed; and another edited where it is.
        Directory.CreateDirectory(_photos.Combine("elsewhere"));
        File.Move(_photos.Combine("trip/may.jpg"), _photos.Combine("elsewhere/renamed.jpg"));
        TestImages.WriteJpeg(_photos.Combine("trip/june.jpg"), TestImages.Quadrants(72, 40), TestImages.Exif(dateTimeOriginal: "2026:06:01 10:00:00"));

        var client = Anew();
        await WatchAsync(client, _photos.Path, 3);
        var read = await client.ImportKeepAsync(text, Token);

        Assert.Equal((3, 3, 0, 0), (read.Photos, read.Found, read.Waiting, read.NotFound));
        Assert.Equal(["june.jpg", "renamed.jpg"], await InAsync(client, "Coast"));
        Assert.Equal(["renamed.jpg", "april.jpg"], await TaggedAsync(client, "beach"));
    }

    [Fact]
    public async Task A_photo_renamed_is_found_by_what_it_holds_though_another_now_has_its_name_and_is_tagged()
    {
        Write();
        var first = _factory.CreateNeonSiftClient();
        await MakeAsync(first, await WatchAsync(first, _photos.Path, 3));
        var text = await first.ExportKeepAsync(Token);

        // As a camera that starts its numbers again: the old photo is renamed, and a new picture has its name.
        File.Move(_photos.Combine("trip/june.jpg"), _photos.Combine("trip/june-old.jpg"));
        TestImages.WriteJpeg(_photos.Combine("trip/june.jpg"), TestImages.Quadrants(72, 40), TestImages.Exif(dateTimeOriginal: "2026:07:01 10:00:00"));

        var client = Anew();
        var photos = await WatchAsync(client, _photos.Path, 4);
        await client.TagAsync("new", [photos["june.jpg"].AssetId], Token);
        var read = await client.ImportKeepAsync(text, Token);

        Assert.Equal((3, 3, 0, 0), (read.Photos, read.Found, read.Waiting, read.NotFound));
        Assert.Equal(["june-old.jpg", "may.jpg"], await InAsync(client, "Coast"));
        Assert.Equal(["june-old.jpg"], await TaggedAsync(client, "Été"));
        Assert.Equal(["june.jpg"], await TaggedAsync(client, "new"));
    }

    [Theory]
    [InlineData("a.jpg")]
    [InlineData("b.jpg")]
    public async Task Of_two_copies_the_one_still_in_its_place_is_not_given_to_the_one_that_was_moved(string moved)
    {
        // Whichever of the two is moved, and so whichever the file names first or the catalog numbers lower.
        TestImages.WriteJpeg(_photos.Combine("twins/a.jpg"), TestImages.Quadrants(64, 48), TestImages.Exif(dateTimeOriginal: "2026:06:01 10:00:00"));
        File.Copy(_photos.Combine("twins/a.jpg"), _photos.Combine("twins/b.jpg"));
        var first = _factory.CreateNeonSiftClient();
        var photos = await WatchAsync(first, _photos.Path, 2);
        var twins = await first.CreateAlbumAsync("Twins", Token);
        await first.AddToAlbumAsync(twins.AlbumId, [photos["b.jpg"].AssetId, photos["a.jpg"].AssetId], Token);
        var text = await first.ExportKeepAsync(Token);

        File.Move(_photos.Combine("twins/" + moved), _photos.Combine("twins/z.jpg"));
        var client = Anew();
        await WatchAsync(client, _photos.Path, 2);
        var read = await client.ImportKeepAsync(text, Token);

        Assert.Equal((2, 2, 0, 0, 2), (read.Photos, read.Found, read.Waiting, read.NotFound, read.Added));
        Assert.Equal([moved == "a.jpg" ? "b.jpg" : "a.jpg", "z.jpg"], (await InAsync(client, "Twins")).Order());
        Assert.Equal(0, (await client.ImportKeepAsync(text, Token)).Added);
    }

    [Fact]
    public async Task Every_photo_of_the_file_is_found_or_waits_or_is_left_out_and_two_that_were_one_file_are_not_counted_as_one()
    {
        // The file names two photos that held the same picture; only one such file is here now.
        TestImages.WriteJpeg(_photos.Combine("twins/a.jpg"), TestImages.Quadrants(64, 48), TestImages.Exif(dateTimeOriginal: "2026:06:01 10:00:00"));
        File.Copy(_photos.Combine("twins/a.jpg"), _photos.Combine("twins/b.jpg"));
        var first = _factory.CreateNeonSiftClient();
        var photos = await WatchAsync(first, _photos.Path, 2);
        var twins = await first.CreateAlbumAsync("Twins", Token);
        await first.AddToAlbumAsync(twins.AlbumId, [photos["a.jpg"].AssetId, photos["b.jpg"].AssetId], Token);
        var text = await first.ExportKeepAsync(Token);

        File.Delete(_photos.Combine("twins/b.jpg"));
        var client = Anew();
        await WatchAsync(client, _photos.Path, 1);
        var read = await client.ImportKeepAsync(text, Token);

        Assert.Equal((2, 1, 1, 0), (read.Photos, read.Found, read.Waiting, read.NotFound));
        Assert.EndsWith(Path.Combine("twins", "b.jpg"), Assert.Single(read.WaitingNames), StringComparison.Ordinal);
        Assert.Equal(["a.jpg"], await InAsync(client, "Twins"));
    }

    [Fact]
    public void A_drive_is_told_by_its_id_then_its_volume_path_then_its_serial_number_with_its_name_and_size()
    {
        var seen = DateTimeOffset.UnixEpoch;
        var (c, card, twin, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        VolumeRecord[] known =
        [
            new(c, @"\\?\Volume{1}\", 11, "Windows", "NTFS", 500, false, @"C:\", seen),
            new(card, @"\\?\Volume{2}\", 22, "CARD", "exFAT", 64, true, @"E:\", seen),
            new(twin, null, 33, "BACKUP", "NTFS", 1000, false, null, seen),
            new(other, null, 33, "BACKUP", "NTFS", 1000, false, null, seen),
        ];

        var drives = KeepStore.Drives(
            known,
            [
                new KeptVolume(1, "Renamed since", 99, 1, @"\\?\Volume{9}\", c),                     // by id, whatever else changed
                new KeptVolume(2, "Windows", 11, 500, @"\\?\VOLUME{2}\", Guid.NewGuid()),             // by volume path, before the serial number that is another drive's
                new KeptVolume(3, "CARD", 22, 64, @"\\?\Volume{other machine}\", Guid.NewGuid()),     // on another computer: serial number, name and size
                new KeptVolume(4, "CARD", 22, 128, null, Guid.NewGuid()),                                 // another size is another card
                new KeptVolume(5, "card", 22, 64, null, Guid.NewGuid()),                                  // another name is another card
                new KeptVolume(6, "CARD", 22, null, null, null),                                          // a file with no size for it goes by number and name
                new KeptVolume(7, "BACKUP", 33, 1000, null, Guid.NewGuid()),                              // two drives it could be: neither
                new KeptVolume(8, "Old card"),                                                            // nothing to tell it by
            ]);

        Assert.Equal(
            new Dictionary<int, Guid> { [1] = c, [2] = card, [3] = card, [6] = card }.OrderBy(pair => pair.Key),
            drives.OrderBy(pair => pair.Key));
    }

    [Fact]
    public async Task No_file_is_given_out_that_holds_more_than_can_be_read_back_in()
    {
        // One album more than a file may name, made in the catalog directly.
        var client = _factory.CreateNeonSiftClient();
        var database = _factory.Services.GetRequiredService<CatalogDatabase>();
        await database.WriteDurablyAsync(
            (connection, transaction) =>
            {
                for (var i = 0; i < KeepFile.MaxNames; i++)
                {
                    AlbumStore.Create(connection, transaction, $"Album {i}", DateTimeOffset.UnixEpoch);
                }

                return 0;
            }, Token);
        var most = JsonSerializer.Deserialize(await client.ExportKeepAsync(Token), NeonSiftJsonContext.Default.KeepFile)!;
        Assert.Equal(KeepFile.MaxNames, most.Albums.Count);
        Assert.Null(KeepStore.Problem(most));       // what is given out at the limit is read back in

        await client.CreateAlbumAsync("One more", Token);
        var refused = await Assert.ThrowsAsync<NeonSiftApiException>(() => client.ExportKeepAsync(Token));
        Assert.Equal("too_much", refused.Error.Code);
        Assert.Contains("Nothing was saved", refused.Message, StringComparison.Ordinal);

        // And a file with more, wherever it came from, is refused whole.
        var more = most with { Albums = [.. most.Albums, new KeptAlbum("One more", DateTimeOffset.UnixEpoch, [])] };
        Assert.Contains("more than NeonSift reads", KeepStore.Problem(more), StringComparison.Ordinal);
        Assert.Contains("more than NeonSift reads", KeepStore.Problem(most with { Photos = [.. Enumerable.Range(0, KeepFile.MaxPhotos + 1).Select(i => new KeptPhoto(i, most.Volumes.Count == 0 ? 1 : most.Volumes[0].Volume, "p.jpg"))], Volumes = [new KeptVolume(1, "x")] }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_that_is_not_one_or_has_something_wrong_in_it_is_refused_whole_with_the_reason()
    {
        Write();
        var client = _factory.CreateNeonSiftClient();
        await MakeAsync(client, await WatchAsync(client, _photos.Path, 3));
        var text = await client.ExportKeepAsync(Token);
        var file = JsonSerializer.Deserialize(text, NeonSiftJsonContext.Default.KeepFile)!;
        string With(KeepFile changed) => JsonSerializer.Serialize(changed, NeonSiftJsonContext.Default.KeepFile);

        async Task<string> RefusedAsync(string sent)
        {
            var refused = await Assert.ThrowsAsync<NeonSiftApiException>(() => client.ImportKeepAsync(sent, Token));
            Assert.Equal("invalid_file", refused.Error.Code);
            return refused.Error.Message;
        }

        Assert.Contains("not a file of albums and tags", await RefusedAsync("these are not the droids"), StringComparison.Ordinal);
        Assert.Contains("not a file of albums and tags", await RefusedAsync("{}"), StringComparison.Ordinal);
        Assert.Contains("not a file of albums and tags", await RefusedAsync("null"), StringComparison.Ordinal);
        Assert.Contains("not a file of albums and tags", await RefusedAsync(With(file with { Format = "something-else" })), StringComparison.Ordinal);
        Assert.Contains("newer NeonSift", await RefusedAsync(With(file with { Version = 2 })), StringComparison.Ordinal);
        Assert.Contains("not complete", await RefusedAsync("""{"format":"neonsift-albums-and-tags","version":1}"""), StringComparison.Ordinal);
        Assert.Contains("photos is damaged", await RefusedAsync(With(file with { Photos = [.. file.Photos, file.Photos[0]] })), StringComparison.Ordinal);
        Assert.Contains("photos is damaged", await RefusedAsync(With(file with { Photos = [file.Photos[0] with { Hash = "xyz" }, .. file.Photos.Skip(1)] })), StringComparison.Ordinal);
        Assert.Contains("photos is damaged", await RefusedAsync(With(file with { Photos = [file.Photos[0] with { Volume = 99 }, .. file.Photos.Skip(1)] })), StringComparison.Ordinal);
        Assert.Contains("album in the file is damaged", await RefusedAsync(With(file with { Albums = [new KeptAlbum("New", DateTimeOffset.UnixEpoch, [987])] })), StringComparison.Ordinal);
        Assert.Contains("An album needs a name", await RefusedAsync(With(file with { Albums = [new KeptAlbum("  ", DateTimeOffset.UnixEpoch, [])] })), StringComparison.Ordinal);
        Assert.Contains("tag in the file is damaged", await RefusedAsync(With(file with { Tags = [new KeptTag("new", [987])] })), StringComparison.Ordinal);
        Assert.Contains("control characters", await RefusedAsync(With(file with { Tags = [new KeptTag("two\nlines", [file.Photos[0].Photo])] })), StringComparison.Ordinal);

        // A good album before a bad tag is not read in either: all of a file or none of it.
        await RefusedAsync(With(file with { Albums = [new KeptAlbum("Not made", DateTimeOffset.UnixEpoch, [])], Tags = [new KeptTag("", [])] }));
        Assert.Equal(["Coast", "Empty"], (await client.GetAlbumsAsync(Token)).Select(album => album.Name));
        Assert.Equal(["beach", "Été"], (await client.GetTagsAsync(Token)).Select(tag => tag.Name));
    }

    [Fact]
    public async Task Names_in_other_letters_are_the_albums_and_tags_there_are_and_a_tag_with_no_photo_here_is_not_made()
    {
        Write();
        var client = _factory.CreateNeonSiftClient();
        var photos = await WatchAsync(client, _photos.Path, 3);
        await MakeAsync(client, photos);
        var file = JsonSerializer.Deserialize(await client.ExportKeepAsync(Token), NeonSiftJsonContext.Default.KeepFile)!;
        var april = file.Photos.Single(photo => photo.Path.EndsWith("april.jpg", StringComparison.Ordinal));
        var nowhere = new KeptPhoto(5000, 77, @"gone\nowhere.jpg", new string('a', 32));

        var read = await client.ImportKeepAsync(
            JsonSerializer.Serialize(
                new KeepFile(
                    KeepFile.FormatName, 1, DateTimeOffset.UnixEpoch, [.. file.Volumes, new KeptVolume(77, "Old card")], [april, nowhere],
                    [new KeptAlbum("  COAST ", DateTimeOffset.UnixEpoch, [april.Photo, april.Photo, nowhere.Photo]), new KeptAlbum("coast", DateTimeOffset.UnixEpoch, [april.Photo])],
                    [new KeptTag("E\u0301TE\u0301", [april.Photo]), new KeptTag(" été", [april.Photo]), new KeptTag("only elsewhere", [nowhere.Photo])]),
                NeonSiftJsonContext.Default.KeepFile),
            Token);

        Assert.Equal((0, 1, 0, 1), (read.AlbumsMade, read.AlbumsThere, read.TagsMade, read.TagsThere));
        Assert.Equal((2, 1, 0, 1, 2), (read.Photos, read.Found, read.Waiting, read.NotFound, read.Added));
        Assert.Equal([@"Old card: gone\nowhere.jpg"], read.NotFoundNames);
        Assert.Equal(["june.jpg", "may.jpg", "april.jpg"], await InAsync(client, "Coast"));
        Assert.Equal(["june.jpg", "april.jpg"], await TaggedAsync(client, "Été"));
        Assert.Equal(["beach", "Été"], (await client.GetTagsAsync(Token)).Select(tag => tag.Name));
    }

    [Fact]
    public async Task Only_the_person_at_the_computer_exports_or_reads_in_not_a_page_in_their_browser_nor_another_machine()
    {
        var http = _factory.CreateClient();

        async Task<(HttpStatusCode, string?)> AskedAsync(HttpMethod method, string path, Action<HttpRequestMessage>? change = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = method == HttpMethod.Post ? JsonContent.Create(new { }) : null };
            change?.Invoke(request);
            using var response = await http.SendAsync(request, Token);
            return (response.StatusCode, response.IsSuccessStatusCode ? null : (await response.Content.ReadFromJsonAsync<ApiError>(Token))?.Code);
        }

        Assert.Equal((HttpStatusCode.OK, null), await AskedAsync(HttpMethod.Get, "/api/v1/keep/export"));

        // A page open in a browser on this machine names itself; NeonSift's own app does not.
        Assert.Equal((HttpStatusCode.Forbidden, "local_only"), await AskedAsync(HttpMethod.Get, "/api/v1/keep/export", request => request.Headers.Add("Origin", "https://example.test")));
        Assert.Equal((HttpStatusCode.Forbidden, "local_only"), await AskedAsync(HttpMethod.Post, "/api/v1/keep/import", request => request.Headers.Add("Sec-Fetch-Site", "cross-site")));

        _factory.ArrivesFrom = IPAddress.Parse("192.168.1.20");
        Assert.Equal((HttpStatusCode.Forbidden, "local_only"), await AskedAsync(HttpMethod.Get, "/api/v1/keep/export"));
        Assert.Equal((HttpStatusCode.Forbidden, "local_only"), await AskedAsync(HttpMethod.Post, "/api/v1/keep/import"));

        // Nor a paired device, on any network: neither is on the list of what one may ask.
        Assert.False(TokenGate.DeviceMay("GET", new Microsoft.AspNetCore.Http.PathString("/api/v1/keep/export")));
        Assert.False(TokenGate.DeviceMay("POST", new Microsoft.AspNetCore.Http.PathString("/api/v1/keep/import")));
    }
}
