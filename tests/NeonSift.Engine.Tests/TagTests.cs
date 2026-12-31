using System.Net;
using System.Net.Http.Json;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>
/// Tags through the engine's API, over real scanned photos (F2.13). What happens to a marked
/// photo when its file moves or loses its folder is in <see cref="MarkedPhotoTests"/>, through
/// the store tags share with albums.
/// </summary>
public sealed class TagTests : IAsyncDisposable
{
    private readonly EngineFactory _factory = new();
    private readonly TempFolder _photos = new("neonsift-tags");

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

    private static (string, long)[] Shape(IEnumerable<TagInfo> tags) => [.. tags.Select(tag => (tag.Name, tag.Photos))];

    [Fact]
    public async Task A_tag_is_made_by_putting_it_on_photos_once_each_and_is_gone_with_its_last_photo()
    {
        var (client, june, may, april) = await ScanAsync();
        Assert.Empty(await client.GetTagsAsync(Token));

        // Many in one request; one named twice, and one the library does not hold. The spaces around the word are not the word.
        var put = await client.TagAsync("  beach ", [may.AssetId, april.AssetId, may.AssetId, 987_654], Token);
        Assert.Equal((2, 0, 1), (put.Changed, put.Unchanged, put.NotFound));
        Assert.Equal(("beach", 2L), (put.Tag!.Name, put.Tag.Photos));

        // The same word in other letters is the same tag, and keeps the name it has.
        var again = await client.TagAsync("BEACH", [may.AssetId, june.AssetId], Token);
        Assert.Equal((1, 1, 0, put.Tag.TagId, "beach", 3L), (again.Changed, again.Unchanged, again.NotFound, again.Tag!.TagId, again.Tag.Name, again.Tag.Photos));
        await client.TagAsync("Dog", [june.AssetId], Token);
        Assert.Equal([("beach", 3L), ("Dog", 1L)], Shape(await client.GetTagsAsync(Token)));      // by name, whatever the case

        // A photo's own tags come with its details, and the tags of several say how many of them each is on.
        Assert.Equal(["beach", "Dog"], (await client.GetAssetAsync(june.AssetId, Token))!.Tags!.Select(tag => tag.Name));
        Assert.Equal(["beach"], (await client.GetAssetAsync(april.AssetId, Token))!.Tags!.Select(tag => tag.Name));
        Assert.Equal([("beach", 2L), ("Dog", 1L)], Shape(await client.GetTagsOfAsync([june.AssetId, april.AssetId, 987_654], Token)));
        Assert.Empty(await client.GetTagsOfAsync([], Token));

        // Taken off: counted as what it did, and the files are as they were.
        var off = (await client.UntagAsync(put.Tag.TagId, [june.AssetId, june.AssetId, 987_654], Token))!;
        Assert.Equal((1, 0, 1, 2L), (off.Changed, off.Unchanged, off.NotFound, off.Tag!.Photos));
        off = (await client.UntagAsync(put.Tag.TagId, [june.AssetId], Token))!;
        Assert.Equal((0, 1, 0), (off.Changed, off.Unchanged, off.NotFound));
        Assert.True(File.Exists(_photos.Combine("june.jpg")));

        // Off its last photo, the tag is gone; there is no tag on nothing.
        off = (await client.UntagAsync(put.Tag.TagId, [may.AssetId, april.AssetId], Token))!;
        Assert.Equal((2, (TagInfo?)null), (off.Changed, off.Tag));
        Assert.Equal(["Dog"], (await client.GetTagsAsync(Token)).Select(tag => tag.Name));
        Assert.Null(await client.UntagAsync(put.Tag.TagId, [may.AssetId], Token));

        // A tag made after one has gone does not get its id: a filter or an address that
        // still names the old one must not come to mean the new one.
        var gone = (await client.TagAsync("shore", [june.AssetId], Token)).Tag!;
        await client.UntagAsync(gone.TagId, [june.AssetId], Token);
        var after = (await client.TagAsync("work", [june.AssetId], Token)).Tag!;
        Assert.True(after.TagId > gone.TagId);
        Assert.Empty((await client.GetAssetsAsync(filter: new PhotoFilter(Tags: [gone.TagId]), cancellationToken: Token)).Items);
        await client.UntagAsync(after.TagId, [june.AssetId], Token);

        // Nor is one made for photos that are not there.
        var none = await client.TagAsync("ghost", [987_654], Token);
        Assert.Equal((0, 1, (TagInfo?)null), (none.Changed, none.NotFound, none.Tag));
        Assert.Equal(["Dog"], (await client.GetTagsAsync(Token)).Select(tag => tag.Name));
    }

    [Fact]
    public async Task A_tag_is_renamed_and_removed_everywhere_and_no_two_are_one_word()
    {
        var (client, june, may, _) = await ScanAsync();
        var beach = (await client.TagAsync("beach", [june.AssetId, may.AssetId], Token)).Tag!;
        var summer = (await client.TagAsync("Été", [june.AssetId], Token)).Tag!;

        // Letters other than A to Z fold too, and a letter with its accent as one character or as two is the same letter.
        Assert.Equal(summer.TagId, (await client.TagAsync("e\u0301te\u0301", [may.AssetId], Token)).Tag!.TagId);
        Assert.Equal("name_taken", (await Assert.ThrowsAsync<NeonSiftApiException>(() => client.RenameTagAsync(beach.TagId, "ÉTÉ", Token))).Error.Code);

        // In other alphabets too. The folding is letter for letter, so "ß" and "ss" are two words.
        var greek = (await client.TagAsync("Θάλασσα", [june.AssetId], Token)).Tag!;
        Assert.Equal(greek.TagId, (await client.TagAsync("ΘΆΛΑΣΣΑ", [may.AssetId], Token)).Tag!.TagId);
        var cyrillic = (await client.TagAsync("Море", [june.AssetId], Token)).Tag!;
        Assert.Equal(cyrillic.TagId, (await client.TagAsync("МОРЕ", [may.AssetId], Token)).Tag!.TagId);
        Assert.NotEqual((await client.TagAsync("Straße", [june.AssetId], Token)).Tag!.TagId, (await client.TagAsync("STRASSE", [june.AssetId], Token)).Tag!.TagId);
        foreach (var tag in (await client.GetTagsAsync(Token)).Where(tag => tag.TagId != beach.TagId && tag.TagId != summer.TagId))
        {
            await client.DeleteTagAsync(tag.TagId, Token);
        }

        // Its own word written another way, and any word nobody has; on every photo at once.
        Assert.Equal("Beach", (await client.RenameTagAsync(beach.TagId, "Beach", Token))!.Name);
        var coast = (await client.RenameTagAsync(beach.TagId, " coast ", Token))!;
        Assert.Equal(("coast", 2L, beach.TagId), (coast.Name, coast.Photos, coast.TagId));
        Assert.Equal(["coast", "Été"], (await client.GetAssetAsync(june.AssetId, Token))!.Tags!.Select(tag => tag.Name));
        Assert.Null(await client.RenameTagAsync(987, "nothing", Token));

        // Removed from every photo; the photos stay.
        Assert.True(await client.DeleteTagAsync(beach.TagId, Token));
        Assert.False(await client.DeleteTagAsync(beach.TagId, Token));
        Assert.Equal(["Été"], (await client.GetAssetAsync(june.AssetId, Token))!.Tags!.Select(tag => tag.Name));
        Assert.Equal(3L, (await client.GetAssetsAsync(cancellationToken: Token)).Total);
        Assert.True(File.Exists(_photos.Combine("june.jpg")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two\nlines")]
    [InlineData("\u200B")]            // a zero-width space: nothing that shows
    [InlineData("\u2060\u200D")]
    [InlineData("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]     // 51 characters
    public async Task A_word_that_cannot_be_a_tag_is_refused_with_the_reason(string name)
    {
        var (client, june, _, _) = await ScanAsync();
        var tag = (await client.TagAsync("beach", [june.AssetId], Token)).Tag!;

        Assert.Equal("invalid_name", (await Assert.ThrowsAsync<NeonSiftApiException>(() => client.TagAsync(name, [june.AssetId], Token))).Error.Code);
        Assert.Equal("invalid_name", (await Assert.ThrowsAsync<NeonSiftApiException>(() => client.RenameTagAsync(tag.TagId, name, Token))).Error.Code);
        Assert.Equal("beach", Assert.Single(await client.GetTagsAsync(Token)).Name);
    }

    [Fact]
    public async Task A_tag_is_one_more_filter_and_several_let_through_a_photo_with_any_of_them()
    {
        var (client, june, may, april) = await ScanAsync();
        var beach = (await client.TagAsync("beach", [june.AssetId, april.AssetId], Token)).Tag!;
        var dog = (await client.TagAsync("dog", [may.AssetId, april.AssetId], Token)).Tag!;

        var tagged = await client.GetAssetsAsync(filter: new PhotoFilter(Tags: [beach.TagId]), cancellationToken: Token);
        Assert.Equal([june, april], tagged.Items);              // exactly those, in the list's own order
        Assert.Equal(2L, tagged.Total);
        Assert.Equal([june, may, april], (await client.GetAssetsAsync(filter: new PhotoFilter(Tags: [dog.TagId, beach.TagId]), cancellationToken: Token)).Items);
        Assert.Empty((await client.GetAssetsAsync(filter: new PhotoFilter(Tags: [987]), cancellationToken: Token)).Items);

        // With the other filters, and inside an album, it narrows what they let through.
        Assert.Equal([april], (await client.GetAssetsAsync(filter: new PhotoFilter(Cameras: ["Other 1"], Tags: [beach.TagId]), cancellationToken: Token)).Items);
        Assert.Equal([june], (await client.GetAssetsAsync(filter: new PhotoFilter(CapturedFrom: new DateOnly(2026, 5, 1), Tags: [beach.TagId]), cancellationToken: Token)).Items);
        var album = await client.CreateAlbumAsync("Trip", Token);
        await client.AddToAlbumAsync(album.AlbumId, [june.AssetId, may.AssetId], Token);
        Assert.Equal([june], (await client.GetAssetsAsync(filter: new PhotoFilter(Album: album.AlbumId, Tags: [beach.TagId]), cancellationToken: Token)).Items);
        Assert.Equal([june.AssetId], (await client.GetAssetIdsBetweenAsync(june.AssetId, june.AssetId, 0, 10, new PhotoFilter(Album: album.AlbumId, Tags: [beach.TagId]), Token)).Ids);

        // A change is in the very next page: the list kept in memory is not served stale.
        await client.UntagAsync(beach.TagId, [june.AssetId], Token);
        Assert.Equal([april], (await client.GetAssetsAsync(filter: new PhotoFilter(Tags: [beach.TagId]), cancellationToken: Token)).Items);

        // A photo in an album and under a tag keeps the one when the other goes.
        await client.TagAsync("beach", [june.AssetId], Token);
        Assert.True(await client.DeleteAlbumAsync(album.AlbumId, Token));
        Assert.Equal([june, april], (await client.GetAssetsAsync(filter: new PhotoFilter(Tags: [beach.TagId]), cancellationToken: Token)).Items);
    }

    [Fact]
    public async Task A_photo_whose_file_is_gone_keeps_its_tag_and_is_not_counted_until_it_is_back()
    {
        var (client, june, may, _) = await ScanAsync();
        var beach = (await client.TagAsync("beach", [june.AssetId, may.AssetId], Token)).Tag!;
        var saved = await File.ReadAllBytesAsync(_photos.Combine("june.jpg"), Token);

        File.Delete(_photos.Combine("june.jpg"));
        await RescanAsync(client);
        Assert.Equal(1L, Assert.Single(await client.GetTagsAsync(Token)).Photos);
        Assert.Equal([may], (await client.GetAssetsAsync(filter: new PhotoFilter(Tags: [beach.TagId]), cancellationToken: Token)).Items);

        // Taken off the one that is left, the tag stays: it is still on the photo that is away.
        var off = (await client.UntagAsync(beach.TagId, [may.AssetId], Token))!;
        Assert.Equal(0L, off.Tag!.Photos);

        await File.WriteAllBytesAsync(_photos.Combine("june.jpg"), saved, Token);
        await RescanAsync(client);
        Assert.Equal(1L, Assert.Single(await client.GetTagsAsync(Token)).Photos);
        Assert.Equal(["june.jpg"], (await client.GetAssetsAsync(filter: new PhotoFilter(Tags: [beach.TagId]), cancellationToken: Token)).Items.Select(photo => photo.FileName));
    }

    private static async Task RescanAsync(INeonSiftClient client)
    {
        await client.StartScanAsync(Token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await Task.Delay(200, timeout.Token);
        while (await client.GetIngestionStatusAsync(timeout.Token) is not Idle)
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    [Fact]
    public async Task What_is_sent_wrong_is_refused_and_changes_nothing()
    {
        var (client, june, _, _) = await ScanAsync();
        var tag = (await client.TagAsync("beach", [june.AssetId], Token)).Tag!;
        var http = _factory.CreateClient();

        using var noBody = await http.PostAsync("/api/v1/tags/photos", JsonContent.Create(new { }), Token);
        using var noName = await http.PostAsync("/api/v1/tags/photos", JsonContent.Create(new { assetIds = new[] { june.AssetId } }), Token);
        using var noPhotos = await http.PostAsync($"/api/v1/tags/{tag.TagId}/photos/remove", JsonContent.Create(new { }), Token);
        using var notANumber = await http.DeleteAsync("/api/v1/tags/beach", Token);
        var tooMany = Enumerable.Range(1, TagPhotosRequest.MaxPhotos + 1).Select(id => (long)id).ToArray();
        using var manyPhotos = await http.PostAsync("/api/v1/tags/photos", JsonContent.Create(new { name = "sea", assetIds = tooMany }), Token);
        using var manyOf = await http.PostAsync("/api/v1/tags/of", JsonContent.Create(new { assetIds = tooMany }), Token);
        using var noneOf = await http.PostAsync("/api/v1/tags/of", JsonContent.Create(new { }), Token);
        using var manyOff = await http.PostAsync($"/api/v1/tags/{tag.TagId}/photos/remove", JsonContent.Create(new { assetIds = tooMany }), Token);
        using var manyTags = await http.GetAsync("/api/v1/assets?" + string.Join('&', Enumerable.Range(1, 101).Select(id => $"tag={id}")), Token);

        Assert.Equal(HttpStatusCode.BadRequest, noBody.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noName.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noPhotos.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notANumber.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, manyTags.StatusCode);
        foreach (var refused in new[] { manyPhotos, manyOf, noneOf, manyOff })
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Equal("too_many_photos", (await refused.Content.ReadFromJsonAsync<ApiError>(Token))!.Code);
        }

        Assert.Equal(("beach", 1L), Shape(await client.GetTagsAsync(Token))[0]);
    }
}
