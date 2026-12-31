using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

/// <summary>Selecting from one photo to another, and reading the photos a command is for.</summary>
public sealed class PhotoStretcherTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static LibraryClient Library(int count)
    {
        var client = new LibraryClient();
        for (var i = 0; i < count; i++)
        {
            client.Assets.Add(LibraryClient.Photo(i + 1, new DateTime(2026, 12, 15)));
        }

        return client;
    }

    private static Task<PhotoPages> OpenAsync(LibraryClient client, PhotoFilter? filter = null) =>
        PhotoPages.OpenAsync(client, filter ?? PhotoFilter.None, TimeProvider.System, CancellationToken.None, (_, _) => { }, _ => TimeSpan.FromMilliseconds(20), Token);

    [Fact]
    public async Task A_stretch_begins_at_the_photo_last_ticked_wherever_a_scan_has_moved_it_to()
    {
        // A, B, C with A ticked. A scan moves A to the end: B, C, A. Shift with a click on C
        // is from A to C, which is now C and A; by places it was B and C, without A.
        var client = Library(3);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        using var stretcher = new PhotoStretcher(selection);
        var (a, c) = (pages.At(0).Asset!, pages.At(2).Asset!);
        selection.Toggle(a);
        pages.At(0).Changed += () => { };       // on screen, so that a refresh asks for it again

        client.Assets.RemoveAt(0);
        client.Assets.Add(a);
        await pages.RefreshAsync();
        Assert.Equal(StretchOutcome.Selected, await stretcher.ToAsync(pages, c, from: null, keep: false, Token));

        Assert.Equal([a.AssetId, c.AssetId], selection.Ids.Order());
        Assert.Equal(a.AssetId, selection.Anchor);
    }

    [Fact]
    public async Task A_stretch_to_a_photo_far_off_ends_at_that_photo_though_it_moved_since_the_page_was_read()
    {
        // 300 photos, photo 1 ticked. Photo 250 is moved to the front in the engine, which the
        // app has not heard of yet. From photo 1 to photo 250 is then those two, not 250 places.
        var client = Library(300);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        using var stretcher = new PhotoStretcher(selection);
        selection.Toggle(pages.At(0).Asset!);
        var far = client.Assets[249];
        client.Assets.RemoveAt(249);
        client.Assets.Insert(0, far);

        await stretcher.ToAsync(pages, far, from: null, keep: false, Token);

        Assert.Equal([1L, 250L], selection.Ids.Order());
    }

    [Fact]
    public async Task Escape_while_a_stretch_is_being_asked_for_leaves_nothing_selected_when_its_answer_comes()
    {
        var client = Library(300);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        using var stretcher = new PhotoStretcher(selection);
        selection.Toggle(pages.At(0).Asset!);
        var held = new TaskCompletionSource();
        client.BeforeIds = () => held.Task;

        var asking = stretcher.ToAsync(pages, client.Assets[249], from: null, keep: false, Token);
        selection.Clear();                      // Escape
        held.SetResult();

        Assert.Equal(StretchOutcome.Superseded, await asking);
        Assert.Equal(0, selection.Count);
    }

    [Fact]
    public async Task Select_all_or_a_tick_while_a_stretch_is_being_asked_for_is_not_undone_by_its_answer()
    {
        var client = Library(300);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        using var stretcher = new PhotoStretcher(selection);
        selection.Toggle(pages.At(0).Asset!);
        var held = new TaskCompletionSource();
        client.BeforeIds = () => held.Task;

        var first = stretcher.ToAsync(pages, client.Assets[249], from: null, keep: false, Token);
        selection.All(300);
        var second = stretcher.ToAsync(pages, client.Assets[199], from: null, keep: true, Token);
        selection.Toggle(pages.At(5).Asset!);   // taken out of all
        held.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);       // a newer stretch was asked for
        Assert.Equal(StretchOutcome.Superseded, await second);
        Assert.True(selection.IsAll);
        Assert.Equal(299, selection.Count);
    }

    [Fact]
    public async Task When_the_photo_a_stretch_began_at_has_left_the_list_the_one_clicked_is_selected_and_begins_the_next()
    {
        var client = Library(300);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        using var stretcher = new PhotoStretcher(selection);
        selection.Toggle(pages.At(0).Asset!);
        selection.Toggle(pages.At(3).Asset!);       // the anchor
        client.Assets.RemoveAt(3);

        Assert.Equal(StretchOutcome.AnchorGone, await stretcher.ToAsync(pages, client.Assets[250], from: null, keep: false, Token));
        Assert.Equal([client.Assets[250].AssetId], selection.Ids);
        Assert.Equal(client.Assets[250].AssetId, selection.Anchor);

        // And a photo clicked that has itself left: nothing is done.
        var left = client.Assets[260];
        client.Assets.RemoveAt(260);
        Assert.Equal(StretchOutcome.Gone, await stretcher.ToAsync(pages, left, from: null, keep: false, Token));
        Assert.Equal(1, selection.Count);
    }

    [Fact]
    public async Task With_nothing_ticked_a_stretch_begins_at_the_photo_the_keyboard_was_on()
    {
        var client = Library(50);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        using var stretcher = new PhotoStretcher(selection);

        await stretcher.ToAsync(pages, pages.At(6).Asset!, from: pages.At(4).Asset!.AssetId, keep: false, Token);

        Assert.Equal([5L, 6L, 7L], selection.Ids.Order());
        Assert.Equal(5, selection.Anchor);
    }

    [Fact]
    public async Task A_stretch_of_a_filtered_list_is_of_the_photos_that_pass_and_select_all_counts_only_those()
    {
        // Every third photo is in December; the filter shows those alone.
        var client = new LibraryClient();
        for (var i = 0; i < 300; i++)
        {
            client.Assets.Add(LibraryClient.Photo(i + 1, i % 3 == 0 ? new DateTime(2026, 12, 15) : new DateTime(2026, 6, 15)));
        }

        var december = new PhotoFilter(CapturedFrom: new DateOnly(2026, 12, 1), CapturedTo: new DateOnly(2026, 12, 31));
        var pages = await OpenAsync(client, december);
        Assert.Equal(100, pages.Count);
        var selection = new PhotoSelection();
        using var stretcher = new PhotoStretcher(selection);
        selection.Toggle(pages.At(0).Asset!);

        await stretcher.ToAsync(pages, client.Assets[297], from: null, keep: false, Token);      // the last one that passes
        Assert.Equal(100, selection.Count);
        Assert.All(selection.Ids, id => Assert.Equal(1, id % 3));

        selection.All(pages.Count);             // Ctrl+A
        Assert.Equal(100, selection.Count);
        Assert.True(selection.IsSelected(client.Assets[0]));
    }

    [Fact]
    public async Task Photos_held_only_by_identifier_are_asked_for_together_and_one_that_left_is_left_out()
    {
        var client = Library(600);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        selection.Toggle(pages.At(0).Asset!);                               // known
        selection.Extend(Enumerable.Range(2, 449).Select(id => (long)id), keep: true);     // 449 more, by identifier alone
        client.Assets.RemoveAll(asset => asset.AssetId == 7);               // one has left the library since

        var targets = selection.Targets(on: null, most: 200);
        var photos = await SelectedPhotos.ReadAsync(client, pages, selection, targets, most: 200, Token);

        Assert.Equal(450, targets.Asked);
        Assert.Equal(199, photos.Count);                                    // 200 taken, one of them gone
        Assert.DoesNotContain(photos, photo => photo.AssetId == 7);
        Assert.Single(client.Lookups);                                      // one request, not one for each photo
        Assert.Equal(199, client.Lookups[0].Count);                         // the known one is not asked for

        client.Lookups.Clear();
        selection.Extend(Enumerable.Range(1, 450).Select(id => (long)id));
        await SelectedPhotos.ReadAsync(client, pages, selection, selection.Targets(on: null, most: 450), most: 450, Token);
        Assert.Equal([AssetBatch.MaxIds, AssetBatch.MaxIds, 50], client.Lookups.Select(asked => asked.Count));
    }

    [Fact]
    public async Task With_everything_selected_the_photos_are_the_lists_own_less_the_ones_taken_out()
    {
        var client = Library(300);
        var pages = await OpenAsync(client);
        var selection = new PhotoSelection();
        selection.All(pages.Count);
        selection.Toggle(pages.At(1).Asset!);

        var photos = await SelectedPhotos.ReadAsync(client, pages, selection, selection.Targets(on: null, most: 150), most: 150, Token);

        Assert.Equal(150, photos.Count);
        Assert.Equal([1L, 3L, 4L], photos.Take(3).Select(photo => photo.AssetId));
        Assert.Empty(client.Lookups);
        Assert.Equal(151, photos[^1].AssetId);          // across the second page, which was fetched for it
    }
}
