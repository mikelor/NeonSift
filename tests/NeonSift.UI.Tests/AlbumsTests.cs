using Bunit;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.UI.Components;
using NeonSift.UI.Pages;

namespace NeonSift.UI.Tests;

/// <summary>The albums on a phone or in a browser: to look at, with nothing that changes one.</summary>
public sealed class AlbumsTests : UiTestContext
{
    public AlbumsTests()
    {
        for (var i = 1; i <= 5; i++)
        {
            Library.Assets.Add(LibraryClient.Photo(i, new DateTime(2026, 6, i, 10, 0, 0)));
        }
    }

    private void Album(long id, string name, params long[] photos)
    {
        Library.Albums[id] = [.. photos];
        var cover = Library.Assets.Where(asset => photos.Contains(asset.AssetId)).OrderByDescending(asset => asset.CapturedAt).FirstOrDefault();
        Library.AlbumList.Add(new AlbumInfo(id, name, photos.Length, cover, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void The_albums_are_listed_with_their_cover_name_and_count_and_each_leads_to_its_photos()
    {
        Album(1, "Summer", 1, 2, 3);
        Album(2, "Empty one");

        var page = Render<Albums>();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".ns-album").Count));
        var summer = page.FindAll(".ns-album")[0];
        Assert.Equal("albums/1", summer.GetAttribute("href"));
        Assert.Equal("Summer, 3 photos", summer.GetAttribute("aria-label"));
        Assert.Equal($"thumbs/{3:x32}_grid", summer.QuerySelector("img")!.GetAttribute("src"));        // the newest of its photos
        Assert.Contains("3 photos", summer.TextContent, StringComparison.Ordinal);

        // An album with no photo to show has no picture, and is still there to open.
        var empty = page.FindAll(".ns-album")[1];
        Assert.Null(empty.QuerySelector("img"));
        Assert.Contains("0 photos", empty.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_on_the_screen_changes_an_album()
    {
        Album(1, "Summer", 1, 2);

        var list = Render<Albums>();
        list.WaitForAssertion(() => Assert.Single(list.FindAll(".ns-album")));
        Assert.Empty(list.FindAll("button"));
        Assert.Empty(list.FindAll("input"));

        var open = Render<Albums>(parameters => parameters.Add(p => p.AlbumId, 1));
        open.WaitForAssertion(() => Assert.Equal("Summer", open.Find("h1").TextContent));
        Assert.DoesNotContain("Rename", open.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Delete", open.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Take out", open.Markup, StringComparison.Ordinal);
        Assert.Empty(open.FindAll("input"));
    }

    [Fact]
    public void With_no_albums_it_says_where_they_are_made()
    {
        var page = Render<Albums>();

        page.WaitForAssertion(() => Assert.Contains(AlbumsText.NoneHeading, page.Markup, StringComparison.Ordinal));
        Assert.Contains("on the PC", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("button"));
    }

    [Fact]
    public void An_open_album_asks_for_its_own_photos_and_says_its_name_and_count()
    {
        Album(7, "Summer", 2, 4);

        var page = Render<Albums>(parameters => parameters.Add(p => p.AlbumId, 7));

        page.WaitForAssertion(() => Assert.Equal(7, Library.LastFilter?.Album));
        Assert.Equal("Summer", page.Find("h1").TextContent);
        Assert.Contains("2 photos", page.Find(".ns-album-head").TextContent, StringComparison.Ordinal);
        Assert.Equal("albums", page.Find(".ns-album-head a").GetAttribute("href"));
    }

    [Fact]
    public void An_album_with_no_photos_says_so_and_does_not_offer_to_add_a_folder_or_clear_filters()
    {
        Album(7, "Summer");

        var page = Render<Albums>(parameters => parameters.Add(p => p.AlbumId, 7));

        page.WaitForAssertion(() => Assert.Contains(AlbumsText.EmptyHeading, page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Add a folder", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Clear the filters", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void An_album_that_was_deleted_says_so_and_leads_back_to_the_albums()
    {
        Album(1, "Summer", 1);

        var page = Render<Albums>(parameters => parameters.Add(p => p.AlbumId, 99));

        page.WaitForAssertion(() => Assert.Contains(AlbumsText.Gone, page.Markup, StringComparison.Ordinal));
        Assert.Empty(page.FindComponents<PhotoGrid>());
    }

    [Fact]
    public void An_engine_that_does_not_answer_is_said_and_can_be_asked_again()
    {
        Library.AlbumsFailure = new HttpRequestException("connection refused");
        var page = Render<Albums>();
        page.WaitForAssertion(() => Assert.Contains("The engine is not answering", page.Markup, StringComparison.Ordinal));

        Library.AlbumsFailure = null;
        Album(1, "Summer", 1);
        page.Find("button").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".ns-album")));
    }
}
