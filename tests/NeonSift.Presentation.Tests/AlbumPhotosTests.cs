using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

/// <summary>Which photos an album command means, and the requests putting them in or taking them out takes.</summary>
public sealed class AlbumPhotosTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static LibraryClient Library(int count)
    {
        var client = new LibraryClient();
        for (var i = 0; i < count; i++)
        {
            client.Assets.Add(LibraryClient.Photo(i + 1, new DateTime(2026, 12, 15)));
        }

        client.Albums[7] = [];
        return client;
    }

    private static Task<PhotoPages> OpenAsync(LibraryClient client, PhotoFilter? filter = null) =>
        PhotoPages.OpenAsync(client, filter ?? PhotoFilter.None, TimeProvider.System, CancellationToken.None, (_, _) => { }, _ => TimeSpan.FromMilliseconds(20), Token);

    [Fact]
    public void A_search_in_an_album_is_asked_within_it_and_the_filters_the_person_sees_do_not_hold_it()
    {
        var shown = new SearchQuery("beach", Filter: new PhotoFilter(Cameras: ["Maker Model 7"]));

        var asked = AlbumPhotos.In(shown, 7);

        Assert.Equal(7, asked.Filter.Album);
        Assert.Equal(7, asked.ToRequest().Filter?.Album);
        Assert.Equal(["Maker Model 7"], asked.Filter.Cameras);
        Assert.Null(shown.Filter.Album);

        // "Clear the filters" clears what the person sees. What is asked next is still in the album.
        var cleared = shown with { Filter = PhotoFilter.None };
        Assert.False(cleared.HasFilters);
        Assert.Equal(7, AlbumPhotos.In(cleared, 7).Narrowed.Album);
    }

    [Fact]
    public void Outside_an_album_a_search_is_asked_as_it_is()
    {
        var shown = new SearchQuery("beach");

        Assert.Same(shown, AlbumPhotos.In(shown, null));
    }

    [Fact]
    public async Task The_photos_selected_one_by_one_are_the_ones_a_command_is_for_however_many()
    {
        var client = Library(300);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        selection.Extend(Enumerable.Range(1, 250).Select(id => (long)id));

        var ids = await AlbumPhotos.IdsAsync(pages, selection.Targets(null, int.MaxValue), Token);

        Assert.Equal(Enumerable.Range(1, 250).Select(id => (long)id), ids.Order());
    }

    [Fact]
    public async Task A_command_asked_on_a_photo_beside_the_selection_is_for_that_photo()
    {
        var client = Library(10);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        selection.Toggle(pages.At(0).Asset!);

        var ids = await AlbumPhotos.IdsAsync(pages, selection.Targets(pages.At(5).Asset, int.MaxValue), Token);

        Assert.Equal([pages.At(5).Asset!.AssetId], ids);
    }

    [Fact]
    public async Task With_everything_selected_the_photos_are_the_whole_list_less_the_ones_taken_out_and_pages_never_looked_at_count()
    {
        // 450 photos, of which the first page is all the screen has fetched.
        var client = Library(450);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        selection.All(pages.Count);
        selection.Toggle(pages.At(3).Asset!);       // one taken out

        var ids = await AlbumPhotos.IdsAsync(pages, selection.Targets(null, int.MaxValue), Token);

        Assert.Equal(449, ids.Count);
        Assert.DoesNotContain(pages.At(3).Asset!.AssetId, ids);
        Assert.Contains(450L, ids);
    }

    [Fact]
    public async Task With_everything_selected_in_a_filtered_list_only_that_list_is_meant()
    {
        var client = Library(40);
        client.Assets[5] = client.Assets[5] with { CameraModel = "Other 1" };
        client.Assets[30] = client.Assets[30] with { CameraModel = "Other 1" };
        var pages = await OpenAsync(client, new PhotoFilter(Cameras: ["Other 1"]));
        var selection = new PhotoSelection();
        selection.All(pages.Count);

        var ids = await AlbumPhotos.IdsAsync(pages, selection.Targets(null, int.MaxValue), Token);

        Assert.Equal([6L, 31L], ids.Order());
    }

    [Fact]
    public async Task Everything_selected_in_what_a_search_found_is_what_it_found()
    {
        var found = Enumerable.Range(1, 5).Select(id => LibraryClient.Photo(id)).ToArray();
        var pages = PhotoPages.Found(found);
        var selection = new PhotoSelection();
        selection.All(pages.Count);

        var ids = await AlbumPhotos.IdsAsync(pages, selection.Targets(null, int.MaxValue), Token);

        Assert.Equal([1L, 2L, 3L, 4L, 5L], ids);
    }

    [Fact]
    public async Task Everything_selected_in_an_empty_list_is_nothing()
    {
        var pages = await OpenAsync(Library(0));
        var selection = new PhotoSelection();

        Assert.Empty(await AlbumPhotos.IdsAsync(pages, new PhotoTargets([], FromTheStart: true, Asked: 0), Token));
        Assert.Empty(await AlbumPhotos.IdsAsync(null, new PhotoTargets([], FromTheStart: true, Asked: 0), Token));
    }

    [Fact]
    public async Task Adding_says_how_many_went_in_how_many_were_in_already_and_how_many_are_gone()
    {
        var client = Library(10);
        client.Albums[7].Add(2);

        var change = await AlbumPhotos.AddAsync(client, 7, [1, 2, 3, 99], Token);

        Assert.Equal((2, 1, 1), (change.Changed, change.Unchanged, change.NotFound));
        Assert.False(change.AlbumGone);
        Assert.Equal(3, change.Album!.Photos);
        Assert.Equal([1L, 2L, 3L], client.Albums[7].Order());
    }

    [Fact]
    public async Task More_photos_than_one_request_takes_go_in_several_and_are_counted_together()
    {
        var client = Library(3);
        var ids = Enumerable.Range(1, AlbumPhotosRequest.MaxPhotos + 10).Select(id => (long)id).ToArray();

        var change = await AlbumPhotos.AddAsync(client, 7, ids, Token);

        Assert.Equal([AlbumPhotosRequest.MaxPhotos, 10], client.AlbumRequests);
        Assert.Equal((3, 0, ids.Length - 3), (change.Changed, change.Unchanged, change.NotFound));
    }

    [Fact]
    public async Task An_album_deleted_meanwhile_is_said_to_be_gone_and_nothing_more_is_asked()
    {
        var client = Library(3);
        var ids = Enumerable.Range(1, AlbumPhotosRequest.MaxPhotos + 10).Select(id => (long)id).ToArray();

        var change = await AlbumPhotos.AddAsync(client, albumId: 8, ids, Token);

        Assert.True(change.AlbumGone);
        Assert.Single(client.AlbumRequests);
        Assert.Equal(AlbumsText.Gone, AlbumsText.Added(change, "Summer"));
    }

    [Fact]
    public async Task Taking_out_leaves_the_photos_in_the_library()
    {
        var client = Library(5);
        client.Albums[7].UnionWith([1, 2, 3]);

        var change = await AlbumPhotos.RemoveAsync(client, 7, [2, 3, 4], Token);

        Assert.Equal((2, 1, 0), (change.Changed, change.Unchanged, change.NotFound));
        Assert.Equal([1L], client.Albums[7]);
        Assert.Equal(5, client.Assets.Count);
    }

    [Fact]
    public async Task A_command_means_the_photos_it_was_given_for_though_the_selection_is_cleared_while_the_list_is_read()
    {
        // 450 photos, all selected but one. The engine is slow to say which photos the list
        // holds, and "Select none" is pressed meanwhile. The photo taken out stays out.
        var client = Library(450);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        selection.All(pages.Count);
        var spared = pages.At(3).Asset!;
        selection.Toggle(spared);
        var held = new TaskCompletionSource();
        client.BeforeIds = () => held.Task;

        var targets = selection.Targets(null, int.MaxValue);
        var reading = AlbumPhotos.IdsAsync(pages, targets, Token);
        selection.Clear();
        held.SetResult();
        var ids = await reading;

        Assert.Equal(449, ids.Count);
        Assert.DoesNotContain(spared.AssetId, ids);
    }

    [Fact]
    public void The_photos_taken_out_of_all_are_a_copy_that_a_later_change_does_not_reach()
    {
        var selection = new PhotoSelection();
        selection.All(10);
        selection.Toggle(LibraryClient.Photo(4));

        var targets = selection.Targets(null, int.MaxValue);
        selection.Toggle(LibraryClient.Photo(5));

        Assert.Equal([4L], targets.Except);
    }

    [Theory]
    [InlineData(true, false, false, true)]      // an album, nothing open, nothing to go back to
    [InlineData(true, true, false, false)]      // an open photo is closed first
    [InlineData(true, false, true, false)]      // a search made in the album is gone back to first
    [InlineData(false, false, false, false)]    // Photos is left by nothing
    public void Back_leaves_an_album_only_when_there_is_nothing_else_to_go_back_to(bool inAlbum, bool photoOpen, bool canGoBack, bool leaves) =>
        Assert.Equal(leaves, AlbumPhotos.BackLeaves(inAlbum, photoOpen, canGoBack));

    [Fact]
    public void Taking_out_one_photo_beside_the_selection_leaves_the_selection_and_taking_out_the_selection_ends_it()
    {
        var selection = new PhotoSelection();
        selection.Toggle(LibraryClient.Photo(1));

        Assert.False(AlbumPhotos.WasTheSelection(selection, LibraryClient.Photo(2)));      // from the menu of a photo that is not selected
        Assert.True(AlbumPhotos.WasTheSelection(selection, LibraryClient.Photo(1)));       // from the menu of one that is
        Assert.True(AlbumPhotos.WasTheSelection(selection, null));                         // from the button above the photos
    }
}
