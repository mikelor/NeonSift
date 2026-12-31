using System.Net;
using System.Net.Http.Json;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>
/// Albums through the engine's API, over real scanned photos (F2.12). What happens to an album
/// when its photos move, are edited or lose their folder is in <see cref="MarkedPhotoTests"/>,
/// through the same store.
/// </summary>
public sealed class AlbumTests : IAsyncDisposable
{
    private readonly EngineFactory _factory = new();
    private readonly TempFolder _photos = new("neonsift-albums");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        _photos.Dispose();
    }

    // Three photos, newest first: june, may, april. The first two were taken with the same camera.
    private async Task<(INeonSiftClient Client, AssetInfo June, AssetInfo May, AssetInfo April)> ScanAsync()
    {
        TestImages.WriteJpeg(_photos.Combine("june.jpg"), TestImages.Quadrants(64, 48), TestImages.Exif(model: "Snapper 3", dateTimeOriginal: "2026:06:01 10:00:00"));
        TestImages.WriteJpeg(_photos.Combine("may.jpg"), TestImages.Quadrants(48, 64), TestImages.Exif(model: "Snapper 3", dateTimeOriginal: "2026:05:01 10:00:00"));
        TestImages.WriteJpeg(_photos.Combine("april.jpg"), TestImages.Quadrants(80, 48), TestImages.Exif(model: "Other 1", dateTimeOriginal: "2026:04:01 10:00:00"));
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!(await client.GetIngestionStatusAsync(timeout.Token) is Idle { Browsable: 3 }))
        {
            await Task.Delay(50, timeout.Token);
        }

        var photos = (await client.GetAssetsAsync(cancellationToken: Token)).Items;
        Assert.Equal(["june.jpg", "may.jpg", "april.jpg"], photos.Select(photo => photo.FileName));
        return (client, photos[0], photos[1], photos[2]);
    }

    [Fact]
    public async Task An_album_is_made_listed_renamed_and_deleted_and_no_two_have_one_name()
    {
        var client = _factory.CreateNeonSiftClient();
        Assert.Empty(await client.GetAlbumsAsync(Token));

        var trip = await client.CreateAlbumAsync("  Trip to the coast ", Token);
        Assert.Equal(("Trip to the coast", 0L, (AssetInfo?)null), (trip.Name, trip.Photos, trip.Cover));       // the spaces around it are not its name
        var birds = await client.CreateAlbumAsync("birds", Token);
        Assert.Equal(["birds", "Trip to the coast"], (await client.GetAlbumsAsync(Token)).Select(album => album.Name));    // by name, whatever the case

        // The same name in other letters is the same name.
        var taken = await Assert.ThrowsAsync<NeonSiftApiException>(() => client.CreateAlbumAsync("BIRDS", Token));
        Assert.Equal("name_taken", taken.Error.Code);
        taken = await Assert.ThrowsAsync<NeonSiftApiException>(() => client.RenameAlbumAsync(trip.AlbumId, "Birds", Token));
        Assert.Equal("name_taken", taken.Error.Code);

        // An album may have its own name written another way, and any name nobody has.
        Assert.Equal("Birds", (await client.RenameAlbumAsync(birds.AlbumId, "Birds", Token))!.Name);
        Assert.Equal("Garden birds", (await client.RenameAlbumAsync(birds.AlbumId, "Garden birds", Token))!.Name);
        Assert.Null(await client.RenameAlbumAsync(987, "Nothing", Token));

        // Letters other than A to Z too, which SQLite's own comparison does not fold; and a
        // letter with its accent as one character or as two is the same letter.
        var summer = await client.CreateAlbumAsync("Été", Token);
        Assert.Equal("name_taken", (await Assert.ThrowsAsync<NeonSiftApiException>(() => client.CreateAlbumAsync("été", Token))).Error.Code);
        Assert.Equal("name_taken", (await Assert.ThrowsAsync<NeonSiftApiException>(() => client.CreateAlbumAsync("e\u0301te\u0301", Token))).Error.Code);
        Assert.Equal("name_taken", (await Assert.ThrowsAsync<NeonSiftApiException>(() => client.RenameAlbumAsync(trip.AlbumId, "ÉTÉ", Token))).Error.Code);
        Assert.Equal("été", (await client.RenameAlbumAsync(summer.AlbumId, "e\u0301te\u0301", Token))!.Name);       // its own name, in small letters, stored the one way
        Assert.Equal(["été", "Garden birds", "Trip to the coast"], (await client.GetAlbumsAsync(Token)).Select(album => album.Name));   // É with E, not after Z
        Assert.True(await client.DeleteAlbumAsync(summer.AlbumId, Token));

        Assert.True(await client.DeleteAlbumAsync(birds.AlbumId, Token));
        Assert.False(await client.DeleteAlbumAsync(birds.AlbumId, Token));
        Assert.Equal([trip.AlbumId], (await client.GetAlbumsAsync(Token)).Select(album => album.AlbumId));
        var again = await client.CreateAlbumAsync("birds", Token);
        Assert.Equal("birds", again.Name);        // the name is free again

        // But not the id: an address that still names the deleted album must not come to mean this one.
        Assert.True(again.AlbumId > summer.AlbumId);
        Assert.Empty((await client.GetAssetsAsync(filter: new PhotoFilter(Album: birds.AlbumId), cancellationToken: Token)).Items);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two\nlines")]
    [InlineData("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]     // 101 characters
    public async Task A_name_that_cannot_be_an_albums_is_refused_with_the_reason(string name)
    {
        var client = _factory.CreateNeonSiftClient();
        var album = await client.CreateAlbumAsync("Trip", Token);

        Assert.Equal("invalid_name", (await Assert.ThrowsAsync<NeonSiftApiException>(() => client.CreateAlbumAsync(name, Token))).Error.Code);
        Assert.Equal("invalid_name", (await Assert.ThrowsAsync<NeonSiftApiException>(() => client.RenameAlbumAsync(album.AlbumId, name, Token))).Error.Code);
        Assert.Equal("Trip", Assert.Single(await client.GetAlbumsAsync(Token)).Name);
    }

    [Fact]
    public async Task Photos_are_put_in_once_however_often_they_are_added_and_taken_out_without_being_touched()
    {
        var (client, june, may, april) = await ScanAsync();
        var album = await client.CreateAlbumAsync("Trip", Token);

        // Many in one request; one named twice, and one the library does not hold.
        var added = (await client.AddToAlbumAsync(album.AlbumId, [may.AssetId, april.AssetId, may.AssetId, 987_654], Token))!;
        Assert.Equal((2, 0, 1, 2L), (added.Changed, added.Unchanged, added.NotFound, added.Album.Photos));
        Assert.Equal(may, added.Album.Cover);                   // the newest photo in it

        var again = (await client.AddToAlbumAsync(album.AlbumId, [may.AssetId, june.AssetId], Token))!;
        Assert.Equal((1, 1, 0, 3L), (again.Changed, again.Unchanged, again.NotFound, again.Album.Photos));
        Assert.Equal(june, again.Album.Cover);

        var removed = (await client.RemoveFromAlbumAsync(album.AlbumId, [june.AssetId, june.AssetId, 987_654], Token))!;
        Assert.Equal((1, 0, 1, 2L), (removed.Changed, removed.Unchanged, removed.NotFound, removed.Album.Photos));
        Assert.Equal((0, 1), ((await client.RemoveFromAlbumAsync(album.AlbumId, [june.AssetId], Token))!.Changed, 1));
        Assert.Equal(1, (await client.RemoveFromAlbumAsync(album.AlbumId, [june.AssetId], Token))!.Unchanged);    // it was not in it

        // An album there is not, and more photos than one request names.
        Assert.Null(await client.AddToAlbumAsync(987, [may.AssetId], Token));
        Assert.Null(await client.RemoveFromAlbumAsync(987, [may.AssetId], Token));
        var many = await Assert.ThrowsAsync<NeonSiftApiException>(
            () => client.AddToAlbumAsync(album.AlbumId, [.. Enumerable.Range(1, AlbumPhotosRequest.MaxPhotos + 1).Select(id => (long)id)], Token));
        Assert.Equal("too_many_photos", many.Error.Code);

        // Nothing was done to a photo or a file by any of it.
        Assert.Equal([june, may, april], (await client.GetAssetsAsync(cancellationToken: Token)).Items);
        Assert.All(new[] { "june.jpg", "may.jpg", "april.jpg" }, name => Assert.True(File.Exists(_photos.Combine(name))));
    }

    [Fact]
    public async Task An_album_is_one_more_filter_for_the_photo_list_with_the_others_or_alone()
    {
        var (client, june, may, april) = await ScanAsync();
        var album = await client.CreateAlbumAsync("Trip", Token);
        var other = await client.CreateAlbumAsync("Other", Token);
        await client.AddToAlbumAsync(album.AlbumId, [june.AssetId, april.AssetId], Token);
        await client.AddToAlbumAsync(other.AlbumId, [may.AssetId], Token);

        var inAlbum = await client.GetAssetsAsync(filter: new PhotoFilter(Album: album.AlbumId), cancellationToken: Token);
        Assert.Equal([june, april], inAlbum.Items);            // in the list's own order
        Assert.Equal(2L, inAlbum.Total);
        Assert.Equal([april], (await client.GetAssetsAsync(filter: new PhotoFilter(Cameras: ["Other 1"], Album: album.AlbumId), cancellationToken: Token)).Items);
        Assert.Empty((await client.GetAssetsAsync(filter: new PhotoFilter(Cameras: ["Other 1"], Album: other.AlbumId), cancellationToken: Token)).Items);
        Assert.Empty((await client.GetAssetsAsync(filter: new PhotoFilter(Album: 987), cancellationToken: Token)).Items);
        Assert.Empty((await client.GetAssetsAsync(filter: new PhotoFilter(Album: -1), cancellationToken: Token)).Items);

        // With several choices of one kind, with a volume, and with days: the album narrows what they let through.
        var both = new PhotoFilter(Cameras: ["Snapper 3", "Other 1"], Album: album.AlbumId);
        Assert.Equal([june, april], (await client.GetAssetsAsync(filter: both, cancellationToken: Token)).Items);
        Assert.Equal([june, april], (await client.GetAssetsAsync(filter: both with { Volumes = [june.VolumeId, Guid.NewGuid()] }, cancellationToken: Token)).Items);
        Assert.Empty((await client.GetAssetsAsync(filter: both with { Volumes = [Guid.NewGuid()] }, cancellationToken: Token)).Items);
        Assert.Equal([june], (await client.GetAssetsAsync(filter: both with { CapturedFrom = new DateOnly(2026, 5, 1), CapturedTo = new DateOnly(2026, 6, 30) }, cancellationToken: Token)).Items);
        Assert.Equal([april], (await client.GetAssetsAsync(filter: new PhotoFilter(FileTypes: ["jpeg"], CapturedTo: new DateOnly(2026, 4, 30), Album: album.AlbumId), cancellationToken: Token)).Items);

        // The identifiers of a stretch are of the album too: what a selection made in it holds.
        Assert.Equal([june.AssetId, april.AssetId], (await client.GetAssetIdsBetweenAsync(april.AssetId, june.AssetId, 0, 10, new PhotoFilter(Album: album.AlbumId), Token)).Ids);
        Assert.Equal([may.AssetId], (await client.GetAssetIdsBetweenAsync(june.AssetId, may.AssetId, 0, 10, new PhotoFilter(Album: album.AlbumId), Token)).NotListed);

        // A change to the album is in the very next page: the list kept in memory is not served stale.
        await client.RemoveFromAlbumAsync(album.AlbumId, [june.AssetId], Token);
        Assert.Equal([april], (await client.GetAssetsAsync(filter: new PhotoFilter(Album: album.AlbumId), cancellationToken: Token)).Items);

        // Deleting it leaves every photo, and the other album, as they were.
        Assert.True(await client.DeleteAlbumAsync(album.AlbumId, Token));
        Assert.Empty((await client.GetAssetsAsync(filter: new PhotoFilter(Album: album.AlbumId), cancellationToken: Token)).Items);
        Assert.Equal([june, may, april], (await client.GetAssetsAsync(cancellationToken: Token)).Items);
        Assert.Equal(1L, Assert.Single(await client.GetAlbumsAsync(Token)).Photos);
    }

    [Fact]
    public async Task What_is_sent_wrong_is_refused_and_changes_nothing()
    {
        var client = _factory.CreateNeonSiftClient();
        var album = await client.CreateAlbumAsync("Trip", Token);
        var http = _factory.CreateClient();

        using var noBody = await http.PostAsync($"/api/v1/albums/{album.AlbumId}/photos", JsonContent.Create(new { }), Token);
        using var noName = await http.PostAsync("/api/v1/albums", JsonContent.Create(new { }), Token);
        using var notANumber = await http.DeleteAsync("/api/v1/albums/trip", Token);

        Assert.Equal(HttpStatusCode.BadRequest, noBody.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noName.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notANumber.StatusCode);
        Assert.Equal("Trip", Assert.Single(await client.GetAlbumsAsync(Token)).Name);
    }
}
