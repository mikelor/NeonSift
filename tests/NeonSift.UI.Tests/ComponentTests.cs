using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI.Components;
using NeonSift.UI.Pages;
using NeonSift.UI.Services;

namespace NeonSift.UI.Tests;

/// <summary>A test context with the UI's services over an in-memory library.</summary>
public abstract class UiTestContext : BunitContext
{
    private protected LibraryClient Library { get; } = new();

    protected UiTestContext()
    {
        Services.AddSingleton<INeonSiftClient>(Library);
        Services.AddNeonSiftUi();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }
}

public sealed class IngestionStatusBarTests : UiTestContext
{
    [Fact]
    public void It_follows_the_engine_from_connecting_through_a_scan_to_idle()
    {
        var bar = Render<IngestionStatusBar>();
        bar.WaitForAssertion(() => Assert.Contains("Connecting to the engine", bar.Markup, StringComparison.Ordinal));
        Assert.Empty(bar.FindAll("button"));

        Library.Statuses.Writer.TryWrite(new Scanning("Pictures", 1234));
        bar.WaitForAssertion(() =>
        {
            Assert.Contains("Scanning Pictures", bar.Markup, StringComparison.Ordinal);
            Assert.Contains("1,234 files found", bar.Markup, StringComparison.Ordinal);
        });

        Library.Statuses.Writer.TryWrite(new Processing(2000, 1500, 0, 500, 76.4, "none"));
        bar.WaitForAssertion(() =>
        {
            Assert.Contains("1,500 previews made, 76.4 photos a second", bar.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("searchable", bar.Markup, StringComparison.Ordinal);   // nothing is embedding without a model
        });

        Library.Statuses.Writer.TryWrite(new Processing(2000, 1500, 1200, 300, 9.5, "cpu"));
        bar.WaitForAssertion(() => Assert.Contains("1,200 made searchable on cpu, 9.5 photos a second", bar.Markup, StringComparison.Ordinal));
        bar.Find("button").Click();
        Assert.Equal(1, Library.ScansCancelled);

        Library.Statuses.Writer.TryWrite(new Idle(2000, 1990, 0));
        bar.WaitForAssertion(() =>
        {
            Assert.Contains("2,000 photos", bar.Markup, StringComparison.Ordinal);
            Assert.Contains("1,990 with previews, none ready to search", bar.Markup, StringComparison.Ordinal);
            Assert.Empty(bar.FindAll("button"));
        });
    }

    [Fact]
    public void A_dropped_connection_is_said_plainly_and_the_bar_recovers()
    {
        var bar = Render<IngestionStatusBar>();
        Library.Statuses.Writer.TryWrite(new Processing(10, 5, 5, 0, 1, "none"));
        bar.WaitForAssertion(() => Assert.Single(bar.FindAll("button")));

        Library.Statuses.Writer.TryWrite(null);
        bar.WaitForAssertion(() =>
        {
            Assert.Contains("Engine not reachable", bar.Markup, StringComparison.Ordinal);
            Assert.Contains("ns-lamp-warn", bar.Markup, StringComparison.Ordinal);
            Assert.Empty(bar.FindAll("button"));      // nothing to stop while it cannot be reached
        });

        Library.Statuses.Writer.TryWrite(new Idle(10, 10, 4));
        bar.WaitForAssertion(() => Assert.Contains("all with previews, 4 ready to search", bar.Markup, StringComparison.Ordinal));

        Library.Statuses.Writer.TryWrite(new Idle(10, 10, 10));
        bar.WaitForAssertion(() => Assert.Contains("all ready to search", bar.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void A_stopped_scan_and_an_empty_catalog_each_say_what_to_do()
    {
        var bar = Render<IngestionStatusBar>();

        Library.Statuses.Writer.TryWrite(new Idle(0, 0, 0));
        bar.WaitForAssertion(() => Assert.Contains("No photos yet", bar.Markup, StringComparison.Ordinal));

        Library.Statuses.Writer.TryWrite(new Faulted("hash", "IOException"));
        bar.WaitForAssertion(() =>
        {
            Assert.Contains("Scan stopped in hash: IOException", bar.Markup, StringComparison.Ordinal);
            Assert.Contains("Scan again from Folders", bar.Markup, StringComparison.Ordinal);
        });
    }
}

public sealed class PhotoRowTests : UiTestContext
{
    [Fact]
    public void Each_photo_is_a_button_with_its_thumbnail_position_and_any_mark()
    {
        var row = new GridRow(4,
        [
            new GridCell(20, LibraryClient.Photo(1), "December 2026"),
            new GridCell(21, LibraryClient.Photo(2, online: false), null),
            new GridCell(22, LibraryClient.Photo(3, missing: true), null),
            new GridCell(23, LibraryClient.Photo(4, thumbnail: false, failure: "thumbnail: cannot decode"), null),
        ]);
        int? opened = null;

        var rendered = Render<PhotoRow>(parameters => parameters
            .Add(p => p.Row, row)
            .Add(p => p.OnOpen, index => opened = index));

        var cells = rendered.FindAll("button.ns-cell");
        Assert.Equal(["20", "21", "22", "23"], cells.Select(cell => cell.GetAttribute("data-index")));
        Assert.Equal($"thumbs/{1:x32}_grid", cells[0].QuerySelector("img")!.GetAttribute("src"));
        Assert.Equal("lazy", cells[0].QuerySelector("img")!.GetAttribute("loading"));
        Assert.Equal("December 2026", cells[0].QuerySelector(".ns-month")!.TextContent);
        Assert.Null(cells[0].QuerySelector(".ns-mark"));

        // Offline and missing photos keep their picture; only the mark differs.
        Assert.Equal("Offline", cells[1].QuerySelector(".ns-mark-offline")!.TextContent);
        Assert.NotNull(cells[1].QuerySelector("img"));
        Assert.Equal("File missing", cells[2].QuerySelector(".ns-mark-missing")!.TextContent);
        Assert.NotNull(cells[2].QuerySelector("img"));

        Assert.Null(cells[3].QuerySelector("img"));
        Assert.Equal("IMG_0004.jpg", cells[3].QuerySelector(".ns-blank")!.TextContent);
        Assert.Contains("damaged", cells[3].GetAttribute("title"), StringComparison.Ordinal);

        cells[2].Click();
        Assert.Equal(22, opened);
    }

    [Fact]
    public void A_key_pressed_on_a_photo_is_reported_with_its_position()
    {
        (int Index, string Key)? pressed = null;
        var rendered = Render<PhotoRow>(parameters => parameters
            .Add(p => p.Row, new GridRow(0, [new GridCell(5, LibraryClient.Photo(1), null)]))
            .Add(p => p.OnKey, key => pressed = key));

        rendered.Find("button").KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });

        Assert.Equal((5, "ArrowDown"), pressed);
    }
}

public sealed class EnginePageTests : UiTestContext
{
    [Fact]
    public void Where_nothing_is_paired_the_engine_page_has_nothing_to_forget()
    {
        // A browser, and the app on the engine's own machine: no connection of a paired device.
        var page = Render<NeonSift.UI.Pages.Engine>();

        Assert.Contains("The engine does the scanning", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("This phone", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Forget this computer", page.Markup, StringComparison.Ordinal);
    }
}

public sealed class PhotoViewerTests : UiTestContext
{
    public PhotoViewerTests()
    {
        for (var i = 1; i <= 3; i++)
        {
            Library.Assets.Add(LibraryClient.Photo(i, new DateTime(2026, 6, i, 10, 0, 0)));
        }

        Library.Details[2] = new AssetDetail(Library.Assets[1], "Pictures", @"2026\Summer", 7_654_321);
    }

    [Fact]
    public void It_shows_the_preview_and_what_is_known_about_the_photo()
    {
        var viewer = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 1).Add(p => p.Total, 3));

        viewer.WaitForAssertion(() => Assert.Contains(@"2026\Summer", viewer.Markup, StringComparison.Ordinal));
        Assert.Equal($"thumbs/{2:x32}_preview", viewer.Find(".ns-stage img").GetAttribute("src"));
        Assert.Equal("IMG_0002.jpg", viewer.Find("h2").TextContent);
        Assert.Contains("2 of 3", viewer.Markup, StringComparison.Ordinal);
        Assert.Contains("4,000 × 3,000 (12.0 MP)", viewer.Markup, StringComparison.Ordinal);
        Assert.Contains("7.3 MB", viewer.Markup, StringComparison.Ordinal);

        // "Maker" is not said twice.
        var facts = viewer.FindAll(".ns-facts dd").Select(dd => dd.TextContent).ToList();
        Assert.Contains("Maker Model 7", facts);
        Assert.Contains("Pictures", facts);
        Assert.Empty(viewer.FindAll(".ns-notice"));
    }

    [Fact]
    public async Task Going_back_closes_the_photo_and_closing_it_gives_the_history_entry_back()
    {
        var script = JSInterop.SetupModule("./_content/NeonSift.UI/neonsift.js");
        script.Mode = JSRuntimeMode.Loose;
        var back = script.SetupModule(invocation => invocation.Identifier == "closeOnBack");
        back.Mode = JSRuntimeMode.Loose;
        var closed = 0;

        var viewer = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 1).Add(p => p.Total, 3).Add(p => p.OnClose, () => closed++));
        viewer.WaitForAssertion(() => script.VerifyInvoke("closeOnBack"));

        // What the page calls when the person goes back (the phone's Back) with a photo open.
        await viewer.InvokeAsync(() => viewer.Instance.OnBack());
        Assert.Equal(1, closed);

        // Closed any other way, the viewer takes back the history entry it added.
        await viewer.Instance.DisposeAsync();
        back.VerifyInvoke("dispose");
    }

    [Fact]
    public void In_a_browser_there_is_no_way_to_show_the_file_in_explorer()
    {
        var viewer = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 1).Add(p => p.Total, 3));

        viewer.WaitForAssertion(() => Assert.Contains(@"2026\Summer", viewer.Markup, StringComparison.Ordinal));
        Assert.Empty(viewer.FindAll(".ns-reveal"));
    }

    [Fact]
    public void In_the_app_the_file_is_shown_in_explorer_at_the_path_put_together_on_this_machine()
    {
        var shell = new FakeShell();
        Library.Volumes.Add(LibraryClient.Volume(online: true, DateTimeOffset.UtcNow));
        RenderTree.Add<CascadingValue<HostContext>>(parameters => parameters.Add(p => p.Value, new HostContext(IsOnEngineMachine: true, shell)));
        var viewer = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 1).Add(p => p.Total, 3));
        viewer.WaitForAssertion(() => Assert.Single(viewer.FindAll(".ns-reveal")));

        viewer.Find(".ns-reveal").Click();

        var mount = Library.Volumes[0].MountPath!;
        viewer.WaitForAssertion(() => Assert.Equal([System.IO.Path.Combine(mount, @"2026\Summer", "IMG_0002.jpg")], shell.Revealed));
        Assert.Empty(viewer.FindAll(".ns-error"));

        // What the shell says went wrong is shown as it is.
        shell.RevealProblem = "The file is not there any more.";
        viewer.Find(".ns-reveal").Click();
        viewer.WaitForAssertion(() => Assert.Equal("The file is not there any more.", viewer.Find(".ns-error").TextContent));
    }

    [Fact]
    public void A_photo_on_a_drive_that_is_not_connected_says_so_instead_of_offering_explorer()
    {
        Library.Assets[1] = LibraryClient.Photo(2, new DateTime(2026, 6, 2, 10, 0, 0), online: false);
        Library.Details[2] = new AssetDetail(Library.Assets[1], "Pictures", @"2026\Summer", 7_654_321);
        RenderTree.Add<CascadingValue<HostContext>>(parameters => parameters.Add(p => p.Value, new HostContext(IsOnEngineMachine: true, new FakeShell())));

        var viewer = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 1).Add(p => p.Total, 3));

        viewer.WaitForAssertion(() => Assert.Contains("to show this file in Explorer", viewer.Markup, StringComparison.Ordinal));
        Assert.Empty(viewer.FindAll(".ns-reveal"));
    }

    [Fact]
    public void Arrow_keys_and_buttons_step_within_the_catalog_and_escape_closes()
    {
        var index = 0;
        var closed = 0;
        var viewer = Render<PhotoViewer>(parameters => parameters
            .Add(p => p.Index, index)
            .Add(p => p.Total, 3)
            .Add(p => p.IndexChanged, i => index = i)
            .Add(p => p.OnClose, () => closed++));
        viewer.WaitForAssertion(() => Assert.Equal("IMG_0001.jpg", viewer.Find("h2").TextContent));
        var dialog = viewer.Find("[role=dialog]");

        Assert.True(viewer.Find(".ns-step-prev").HasAttribute("disabled"));
        dialog.KeyDown(new KeyboardEventArgs { Key = "ArrowLeft" });
        Assert.Equal(0, index);

        dialog.KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        Assert.Equal(1, index);

        viewer.Render(parameters => parameters.Add(p => p.Index, 2));
        viewer.WaitForAssertion(() => Assert.Equal("IMG_0003.jpg", viewer.Find("h2").TextContent));
        Assert.True(viewer.Find(".ns-step-next").HasAttribute("disabled"));
        viewer.Find(".ns-step-prev").Click();
        Assert.Equal(1, index);

        dialog.KeyDown(new KeyboardEventArgs { Key = "Escape" });
        viewer.Find(".ns-close").Click();
        Assert.Equal(2, closed);
    }

    [Fact]
    public void An_offline_photo_keeps_its_preview_and_says_which_volume_to_connect()
    {
        Library.Assets[1] = LibraryClient.Photo(2, online: false);
        Library.Details[2] = new AssetDetail(Library.Assets[1], "Pictures", "", 1);

        var viewer = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 1).Add(p => p.Total, 3));

        viewer.WaitForAssertion(() =>
            Assert.Contains("the volume “Pictures”, which is not connected", viewer.Find(".ns-notice").TextContent, StringComparison.Ordinal));
        Assert.NotNull(viewer.Find(".ns-stage img"));
        Assert.Contains("Top level", viewer.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_file_and_a_photo_without_a_preview_are_explained()
    {
        Library.Assets[0] = LibraryClient.Photo(1, missing: true);
        Library.Assets[1] = LibraryClient.Photo(2, thumbnail: false, failure: "thumbnail: codec not installed");

        var missing = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 0).Add(p => p.Total, 3));
        missing.WaitForAssertion(() =>
            Assert.Contains("The file is missing", missing.Find(".ns-notice-missing").TextContent, StringComparison.Ordinal));

        var failed = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 1).Add(p => p.Total, 3));
        failed.WaitForAssertion(() =>
        {
            Assert.Contains("No preview for this photo", failed.Find(".ns-stage-note").TextContent, StringComparison.Ordinal);
            Assert.Contains("Microsoft Store", failed.Find(".ns-stage-note").TextContent, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_engine_that_does_not_answer_is_said_on_screen_with_a_way_to_try_again(bool timeout)
    {
        Library.AssetsFailure = timeout ? new TaskCanceledException("The request timed out.") : new HttpRequestException("connection refused");

        var viewer = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 1).Add(p => p.Total, 3));

        viewer.WaitForAssertion(() =>
            Assert.Contains("The engine is not answering", viewer.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("Opening", viewer.Markup, StringComparison.Ordinal);

        Library.AssetsFailure = null;
        viewer.Find(".ns-retry").Click();

        viewer.WaitForAssertion(() => Assert.Equal("IMG_0002.jpg", viewer.Find("h2").TextContent));
        Assert.Empty(viewer.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_photo_that_is_open_stays_the_same_photo_when_others_arrive_ahead_of_it()
    {
        var viewer = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 1).Add(p => p.Total, 3));
        viewer.WaitForAssertion(() => Assert.Equal("IMG_0002.jpg", viewer.Find("h2").TextContent));

        // A scan adds a newer photo, so position 1 now holds a different one.
        Library.Assets.Insert(0, LibraryClient.Photo(99));
        viewer.Render(parameters => parameters.Add(p => p.Index, 1).Add(p => p.Total, 4));

        Assert.Equal("IMG_0002.jpg", viewer.Find("h2").TextContent);
    }

    [Fact]
    public void A_position_past_the_end_says_the_photo_is_gone()
    {
        var viewer = Render<PhotoViewer>(parameters => parameters.Add(p => p.Index, 9).Add(p => p.Total, 10));

        viewer.WaitForAssertion(() => Assert.Contains("no longer in the catalog", viewer.Markup, StringComparison.Ordinal));
    }
}

public sealed class FoldersTests : UiTestContext
{
    private IRenderedComponent<Folders> RenderFolders(bool onEngineMachine)
    {
        RenderTree.Add<CascadingValue<HostContext>>(parameters => parameters.Add(p => p.Value, new HostContext(onEngineMachine)));
        return Render<Folders>();
    }

    [Fact]
    public void Folders_are_listed_with_their_photos_and_whether_they_are_connected()
    {
        Library.Roots.Add(LibraryClient.Root(1, @"2025\Trip", online: true, photos: 1947));
        Library.Roots.Add(LibraryClient.Root(2, "", online: false, photos: 1));
        Library.Volumes.Add(LibraryClient.Volume(online: false, new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)));

        var page = RenderFolders(onEngineMachine: true);

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".ns-folders li").Count));
        var items = page.FindAll(".ns-folders li");
        Assert.Contains(@"Pictures › 2025\Trip", items[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("1,947 photos", items[0].TextContent, StringComparison.Ordinal);
        Assert.NotNull(items[0].QuerySelector(".ns-state-online"));
        Assert.Contains("Pictures (whole volume)", items[1].TextContent, StringComparison.Ordinal);
        Assert.Contains("1 photo,", items[1].TextContent, StringComparison.Ordinal);
        Assert.NotNull(items[1].QuerySelector(".ns-state-offline"));

        // When the volume was last seen arrives with the first look at the volumes.
        Library.Statuses.Writer.TryWrite(new Idle(1948, 1948, 0));
        page.WaitForAssertion(() => Assert.Contains("last seen", page.Find(".ns-state-offline").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void A_folder_is_added_from_the_engines_machine_and_the_list_shows_it()
    {
        var page = RenderFolders(onEngineMachine: true);
        page.WaitForAssertion(() => Assert.Contains("No folders yet", page.Markup, StringComparison.Ordinal));
        Assert.True(page.Find("button[type=submit]").HasAttribute("disabled"));

        page.Find("#ns-path").Input(@"  D:\Photos  ");
        page.Find("form").Submit();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".ns-folders li")));
        Assert.Equal([@"D:\Photos"], Library.Added);
        Assert.Equal(string.Empty, page.Find("#ns-path").GetAttribute("value") ?? string.Empty);
    }

    [Fact]
    public void A_refused_folder_says_why_and_keeps_what_was_typed()
    {
        Library.AddError = new ApiError("invalid_path", "The folder does not exist.");
        var page = RenderFolders(onEngineMachine: true);

        page.Find("#ns-path").Input(@"D:\Nope");
        page.Find("form").Submit();

        page.WaitForAssertion(() =>
            Assert.Equal("That folder cannot be used. The folder does not exist.", page.Find("#ns-add-error").TextContent));
        Assert.Equal(@"D:\Nope", page.Find("#ns-path").GetAttribute("value"));
    }

    [Fact]
    public void In_the_app_a_folder_is_chosen_not_typed_and_goes_through_the_same_call()
    {
        var shell = new FakeShell { Folder = @"E:\Camera roll" };
        RenderTree.Add<CascadingValue<HostContext>>(parameters => parameters.Add(p => p.Value, new HostContext(IsOnEngineMachine: true, shell)));
        var page = Render<Folders>();
        page.WaitForAssertion(() => Assert.Contains("No folders yet", page.Markup, StringComparison.Ordinal));

        Assert.Empty(page.FindAll("input"));
        page.Find(".ns-button-primary").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".ns-folders li")));
        Assert.Equal([@"E:\Camera roll"], Library.Added);
    }

    [Fact]
    public void Closing_the_folder_dialog_without_choosing_adds_nothing_and_a_refusal_is_explained()
    {
        var shell = new FakeShell { Folder = null };
        RenderTree.Add<CascadingValue<HostContext>>(parameters => parameters.Add(p => p.Value, new HostContext(IsOnEngineMachine: true, shell)));
        var page = Render<Folders>();

        page.Find(".ns-button-primary").Click();
        Assert.Equal(1, shell.Picks);
        Assert.Empty(Library.Added);
        Assert.Equal(string.Empty, page.Find("#ns-add-error").TextContent);

        shell.Folder = @"C:\Windows";
        Library.AddError = new ApiError("invalid_path", "That folder belongs to Windows.");
        page.Find(".ns-button-primary").Click();

        page.WaitForAssertion(() =>
            Assert.Equal("That folder cannot be used. That folder belongs to Windows.", page.Find("#ns-add-error").TextContent));
    }

    [Fact]
    public void A_shell_does_not_open_the_form_to_another_device()
    {
        // Belt and braces: a host that wrongly handed a shell to a remote screen still gets no way to name a path.
        RenderTree.Add<CascadingValue<HostContext>>(parameters => parameters.Add(p => p.Value, new HostContext(IsOnEngineMachine: false, new FakeShell())));
        var page = Render<Folders>();

        Assert.Empty(page.FindAll("form"));
        Assert.Empty(page.FindAll(".ns-button-primary"));
        Assert.Contains("Open NeonSift there to add one", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void From_another_device_there_is_no_form_only_the_reason()
    {
        Library.Roots.Add(LibraryClient.Root(1, "Photos", photos: 3));

        var page = RenderFolders(onEngineMachine: false);

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".ns-folders li")));
        Assert.Empty(page.FindAll("form"));
        Assert.Empty(page.FindAll("input"));
        Assert.Contains("Open NeonSift there to add one", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_host_that_says_otherwise_the_form_is_not_offered()
    {
        var page = Render<Folders>();

        Assert.Empty(page.FindAll("form"));
    }

    [Fact]
    public void Removing_a_folder_takes_two_steps_and_can_be_backed_out_of()
    {
        Library.Roots.Add(LibraryClient.Root(1, "Photos", photos: 42));
        var page = RenderFolders(onEngineMachine: true);
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".ns-folders li")));

        page.Find(".ns-folder-actions button").Click();
        Assert.Contains("Its 42 photos leave the catalog. The files themselves are not touched.", page.Markup, StringComparison.Ordinal);
        Assert.Empty(Library.Removed);

        page.FindAll(".ns-folder-actions button").Single(button => button.TextContent == "Keep").Click();
        Assert.Empty(Library.Removed);
        Assert.Single(page.FindAll(".ns-folder-actions button"));

        page.Find(".ns-folder-actions button").Click();
        page.Find(".ns-button-danger").Click();

        page.WaitForAssertion(() => Assert.Contains("No folders yet", page.Markup, StringComparison.Ordinal));
        Assert.Equal([1L], Library.Removed);
    }

    [Fact]
    public void A_scan_can_be_asked_for_and_not_twice_while_one_runs()
    {
        Library.Roots.Add(LibraryClient.Root(1, "Photos"));
        var page = RenderFolders(onEngineMachine: true);
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".ns-folders li")));
        var scan = () => page.FindAll("button").Single(button => button.TextContent.StartsWith("Scan", StringComparison.Ordinal));

        scan().Click();
        Assert.Equal(1, Library.ScansStarted);

        Library.Statuses.Writer.TryWrite(new Scanning("Pictures", 1));
        page.WaitForAssertion(() => Assert.True(scan().HasAttribute("disabled")));
    }

    [Fact]
    public void A_scan_or_a_removal_the_engine_does_not_answer_is_reported_and_the_page_lives_on()
    {
        Library.Roots.Add(LibraryClient.Root(1, "Photos"));
        var page = RenderFolders(onEngineMachine: true);
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".ns-folders li")));

        Library.ScanFailure = new HttpRequestException("connection refused");
        page.FindAll("button").Single(button => button.TextContent.StartsWith("Scan", StringComparison.Ordinal)).Click();

        page.WaitForAssertion(() => Assert.Contains("The engine is not answering: connection refused", page.Find("[role=alert]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void An_engine_that_does_not_answer_is_reported_not_shown_as_an_empty_list()
    {
        Library.Unreachable = true;

        var page = RenderFolders(onEngineMachine: true);

        page.WaitForAssertion(() => Assert.Contains("The engine is not answering: connection refused", page.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("No folders yet", page.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("invalid_path", "nope", "That folder cannot be used. nope")]
    [InlineData("volume_unreadable", "x", "The drive that holds that folder cannot be read. Check that it is connected and try again.")]
    [InlineData("something_new", "As the engine put it.", "As the engine put it.")]
    public void Engine_refusals_are_worded_for_the_person_who_typed_the_path(string code, string message, string expected) =>
        Assert.Equal(expected, Folders.Explain(new ApiError(code, message)));
}

public sealed class PhotoGridTests : UiTestContext
{
    [Fact]
    public void An_empty_catalog_points_at_adding_a_folder()
    {
        var grid = Render<PhotoGrid>();

        grid.WaitForAssertion(() => Assert.Contains("No photos yet", grid.Markup, StringComparison.Ordinal));
        Assert.Equal("folders", grid.Find("a.ns-button").GetAttribute("href"));
    }

    [Fact]
    public async Task Columns_follow_the_width_and_never_drop_below_two()
    {
        Library.Assets.Add(LibraryClient.Photo(1));
        var grid = Render<PhotoGrid>();

        await grid.InvokeAsync(() => grid.Instance.OnWidthChanged(1056));
        Assert.Contains("--ns-cell: 176px", grid.Markup, StringComparison.Ordinal);

        await grid.InvokeAsync(() => grid.Instance.OnWidthChanged(200));
        Assert.Contains("--ns-cell: 100px", grid.Markup, StringComparison.Ordinal);
    }
}

public sealed class LibraryWatcherTests
{
    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    [Fact]
    public async Task A_volume_coming_or_going_tells_the_grid_and_a_failed_look_does_not_end_the_watch()
    {
        var client = new LibraryClient();
        await using var watcher = new LibraryWatcher(client, TimeProvider.System, TimeSpan.FromMilliseconds(20));
        var content = 0;
        watcher.ContentChanged += () => Interlocked.Increment(ref content);
        watcher.Start();

        // The first look, at an empty catalog, is not news.
        await UntilAsync(() => client.VolumeLooks >= 2);
        Assert.Equal(0, content);

        // The first volume appearing is.
        lock (client.Volumes)
        {
            client.Volumes.Add(LibraryClient.Volume(online: true, DateTimeOffset.UtcNow));
        }

        await UntilAsync(() => Volatile.Read(ref content) == 1);
        Assert.True(Assert.Single(watcher.Volumes).IsOnline);

        // A look that times out, then one that cannot connect: the watch carries on with the last answer.
        var looks = client.VolumeLooks;
        client.NextVolumesFailure = new TaskCanceledException("The request timed out.");
        await UntilAsync(() => client.VolumeLooks >= looks + 2);
        client.NextVolumesFailure = new HttpRequestException("connection refused");
        await UntilAsync(() => client.VolumeLooks >= looks + 4);
        Assert.Equal(1, Volatile.Read(ref content));
        Assert.Single(watcher.Volumes);

        // Unplugged: the grid is told, so its offline marks appear.
        lock (client.Volumes)
        {
            client.Volumes[0] = LibraryClient.Volume(online: false, DateTimeOffset.UtcNow);
        }

        await UntilAsync(() => Volatile.Read(ref content) == 2);
        Assert.False(Assert.Single(watcher.Volumes).IsOnline);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task The_grid_is_told_of_new_content_at_a_steady_pace_and_always_when_a_scan_ends()
    {
        var client = new LibraryClient();
        var clock = new Clock();
        await using var watcher = new LibraryWatcher(client, clock);
        var content = 0;
        var seen = new SemaphoreSlim(0);
        watcher.ContentChanged += () => Interlocked.Increment(ref content);
        watcher.StatusChanged += () => seen.Release();
        watcher.Start();
        watcher.Start();        // a second component asking changes nothing

        async Task SendAsync(IngestionStatus? status)
        {
            client.Statuses.Writer.TryWrite(status);
            Assert.True(await seen.WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken));
        }

        await SendAsync(new Idle(0, 0, 0));
        Assert.Equal(0, content);                               // nothing to show yet

        await SendAsync(new Processing(100, 10, 10, 0, 5, "none"));
        Assert.Equal(1, content);

        await SendAsync(new Processing(100, 20, 20, 0, 5, "none"));
        await SendAsync(new Processing(100, 30, 30, 0, 5, "none"));
        Assert.Equal(1, content);                               // too soon after the last one

        clock.Now += TimeSpan.FromSeconds(3);
        await SendAsync(new Processing(100, 40, 40, 0, 5, "none"));
        Assert.Equal(2, content);

        await SendAsync(new Idle(100, 100, 0));
        Assert.Equal(3, content);                               // the end of a scan is never held back

        await SendAsync(new Idle(100, 100, 0));
        Assert.Equal(3, content);                               // nothing changed

        await SendAsync(null);
        Assert.False(watcher.IsConnected);
        Assert.Equal(new Idle(100, 100, 0), watcher.Status);    // the last answer stays on screen

        await SendAsync(new Idle(100, 100, 0));
        Assert.True(watcher.IsConnected);
    }
}

/// <summary>A desktop shell that does what the test says.</summary>
internal sealed class FakeShell : IHostShell
{
    public string? Folder { get; set; } = @"D:\Photos";

    public string? RevealProblem { get; set; }

    public int Picks { get; private set; }

    public List<string> Revealed { get; } = [];

    public Task<string?> PickFolderAsync(CancellationToken cancellationToken = default)
    {
        Picks++;
        return Task.FromResult(Folder);
    }

    public Task<string?> RevealAsync(string path, CancellationToken cancellationToken = default)
    {
        Revealed.Add(path);
        return Task.FromResult(RevealProblem);
    }

    /// <summary>Set to play an app that started the engine itself.</summary>
    public bool CanRestartEngine { get; set; }

    public string? RestartProblem { get; set; }

    public int Restarts { get; private set; }

    /// <summary>What starting the engine again does to it, for a test to say.</summary>
    public Action? OnRestart { get; set; }

    public Task<string?> RestartEngineAsync(CancellationToken cancellationToken = default)
    {
        Restarts++;
        if (RestartProblem is null)
        {
            OnRestart?.Invoke();
        }

        return Task.FromResult(RestartProblem);
    }
}
