using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class KeepTextTests
{
    private static readonly Guid s_pictures = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid s_card = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid s_away = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");

    private static readonly VolumeInfo[] s_volumes =
    [
        new(s_pictures, "Pictures", "NTFS", false, true, @"D:\", DateTimeOffset.UnixEpoch),
        new(s_card, "CARD", "exFAT", true, true, @"F:\", DateTimeOffset.UnixEpoch),
        new(s_away, "Never seen", "NTFS", false, false, null, DateTimeOffset.UnixEpoch),
    ];

    private static readonly RootInfo[] s_roots =
    [
        new(1, s_pictures, "Pictures", @"Photos\Family", true),
        new(2, s_card, "CARD", "", true),
        new(3, s_away, "Never seen", "Photos", false),
    ];

    [Fact]
    public void The_file_is_offered_a_name_with_the_day_in_it()
    {
        Assert.Equal("NeonSift albums and tags 2026-03-07", KeepText.SuggestedName(new DateOnly(2026, 3, 7)));
    }

    [Theory]
    [InlineData(@"D:\Photos\Family\backup.json", @"D:\Photos\Family")]
    [InlineData(@"D:\Photos\Family\2024\deep\backup.json", @"D:\Photos\Family")]
    [InlineData(@"d:\photos\FAMILY\backup.json", @"D:\Photos\Family")]             // Windows does not tell the cases apart
    [InlineData(@"D:/Photos/Family/backup.json", @"D:\Photos\Family")]
    [InlineData(@"F:\backup.json", @"F:\")]                                          // a whole drive is watched
    [InlineData(@"F:\DCIM\backup.json", @"F:\")]
    [InlineData(@"D:\Photos\backup.json", null)]                                     // above the folder
    [InlineData(@"D:\Photos\Family album\backup.json", null)]                        // a folder whose name only begins the same
    [InlineData(@"D:\Photos\Family.json", null)]
    [InlineData(@"C:\Users\someone\Documents\backup.json", null)]
    [InlineData(@"\\server\share\Photos\backup.json", null)]
    public void A_place_inside_a_watched_folder_is_told_from_one_beside_it(string path, string? watched)
    {
        Assert.Equal(watched, KeepText.WatchedFolder(path, s_roots, s_volumes));
    }

    [Fact]
    public void With_no_folders_nothing_is_watched_and_the_question_names_the_folder()
    {
        Assert.Null(KeepText.WatchedFolder(@"D:\Photos\Family\backup.json", [], s_volumes));
        Assert.Null(KeepText.WatchedFolder(@"D:\Photos\Family\backup.json", s_roots, []));
        Assert.StartsWith(@"D:\Photos\Family is a folder NeonSift watches", KeepText.WatchedQuestion(@"D:\Photos\Family"), StringComparison.Ordinal);
    }

    [Fact]
    public void Saving_says_where_and_how_much()
    {
        static string File(int albums, int tags) => System.Text.Json.JsonSerializer.Serialize(
            new KeepFile(
                KeepFile.FormatName, 1, DateTimeOffset.UnixEpoch, [], [],
                [.. Enumerable.Range(0, albums).Select(i => new KeptAlbum($"a{i}", DateTimeOffset.UnixEpoch, []))],
                [.. Enumerable.Range(0, tags).Select(i => new KeptTag($"t{i}", []))]),
            NeonSiftJsonContext.Default.KeepFile);

        Assert.Equal(@"Saved 2 albums and 1 tag to C:\keep.json.", KeepText.Exported(File(2, 1), @"C:\keep.json"));
        Assert.Equal(@"Saved 1 album and 0 tags to C:\keep.json.", KeepText.Exported(File(1, 0), @"C:\keep.json"));
        Assert.Equal(@"Saved to C:\keep.json. There are no albums or tags yet, and the file says so.", KeepText.Exported(File(0, 0), @"C:\keep.json"));

        // Text it cannot count is still said to be saved: it was.
        Assert.Equal(@"Saved to C:\keep.json.", KeepText.Exported("not json", @"C:\keep.json"));
        Assert.Equal(@"Saved to C:\keep.json.", KeepText.Exported("{}", @"C:\keep.json"));
    }

    private static KeepImportResult Came(
        int albumsMade = 0, int albumsThere = 0, int tagsMade = 0, int tagsThere = 0, int found = 0, int added = 0, string[]? waiting = null, int? waitingOf = null,
        string[]? notFound = null, int? notFoundOf = null) =>
        new(albumsMade, albumsThere, tagsMade, tagsThere, found + (waitingOf ?? waiting?.Length ?? 0) + (notFoundOf ?? notFound?.Length ?? 0), found,
            waitingOf ?? waiting?.Length ?? 0, notFoundOf ?? notFound?.Length ?? 0, added, waiting ?? [], notFound ?? []);

    [Fact]
    public void Reading_a_file_in_says_what_changed_and_names_every_photo_it_could_not_place()
    {
        // The same file a second time.
        Assert.Equal(["Nothing changed: the library already has everything in this file."], KeepText.Result(Came(albumsThere: 2, tagsThere: 3, found: 40)));
        Assert.Equal("Read in. Nothing changed.", KeepText.Said(Came(albumsThere: 2, tagsThere: 3, found: 40)));

        // Into a new catalog.
        Assert.Equal(["Made 2 albums and 1 tag. Photos were put back in albums and under tags 57 times."], KeepText.Result(Came(albumsMade: 2, tagsMade: 1, found: 40, added: 57)));
        Assert.Equal(["Made 1 album. 1 photo was put back in an album or under a tag."], KeepText.Result(Came(albumsMade: 1, found: 1, added: 1)));
        Assert.Equal(
            ["Made 1 tag. Photos were put back in albums and under tags 3 times. Albums and tags you already had kept everything they have."],
            KeepText.Result(Came(albumsThere: 1, tagsMade: 1, found: 3, added: 3)));
        Assert.Equal("Albums and tags read in.", KeepText.Said(Came(albumsMade: 2, found: 40, added: 57)));

        // Photos that wait and photos left out are counted and named, and what to do is said.
        var some = KeepText.Result(Came(albumsMade: 1, found: 5, added: 5, waiting: [@"Pictures: Trip\a.jpg"], notFound: [@"Old card: b.jpg", @"Old card: c.jpg"]));
        Assert.Equal(5, some.Count);
        Assert.StartsWith("1 photo is not in the library now. NeonSift keeps its place: it comes back when its folder is added in Settings, Folders", some[1], StringComparison.Ordinal);
        Assert.Equal(@"Pictures: Trip\a.jpg", some[2]);
        Assert.StartsWith("2 photos were left out: they were on a drive this library has no folder on", some[3], StringComparison.Ordinal);
        Assert.EndsWith("then read the file in again.", some[3], StringComparison.Ordinal);
        Assert.Equal("Old card: b.jpg\nOld card: c.jpg", some[4]);
        Assert.Equal("Albums and tags read in. 3 photos could not be found now.", KeepText.Said(Came(albumsMade: 1, found: 5, added: 5, waiting: ["a"], notFound: ["b", "c"])));

        // More than are named: the rest are counted.
        var many = KeepText.Result(Came(albumsThere: 1, notFound: ["x.jpg", "y.jpg"], notFoundOf: 1202));
        Assert.Equal("Nothing was added: the library already has what could be read from this file.", many[0]);
        Assert.StartsWith("1,202 photos were left out", many[1], StringComparison.Ordinal);
        Assert.Equal("x.jpg\ny.jpg\nand 1,200 more", many[2]);
        Assert.StartsWith("1 photo was left out: it was on a drive", KeepText.Result(Came(notFound: ["x.jpg"]))[1], StringComparison.Ordinal);
        Assert.StartsWith("2 photos are not in the library now. NeonSift keeps their places: they come back when their folder", KeepText.Result(Came(waiting: ["x", "y"]))[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_the_engine_refuses_is_said_in_the_engines_words_and_anything_else_in_ours()
    {
        Assert.Equal(
            "This file was written by a newer NeonSift than this one. Update NeonSift to read it. Nothing was changed.",
            KeepText.Refusal(new NeonSiftApiException(new ApiError("invalid_file", "This file was written by a newer NeonSift than this one. Update NeonSift to read it."))));
        Assert.Equal("The file could not be read in. Nothing was changed.", KeepText.Refusal(new NeonSiftApiException(new ApiError("something_else", "Internal words."))));
    }

    [Fact]
    public void More_than_one_file_holds_is_said_in_the_engines_words_and_any_other_failure_in_the_apps()
    {
        Assert.Equal("There are more albums than fit. Nothing was saved.", KeepText.ExportRefusal(new NeonSiftApiException(new ApiError("too_much", "There are more albums than fit. Nothing was saved."))));
        Assert.Equal("The albums and tags could not be exported. Try again.", KeepText.ExportRefusal(new NeonSiftApiException(new ApiError("something_else", "Internal words."))));
    }

    [Fact]
    public void Only_an_empty_file_made_after_the_picker_was_shown_is_the_pickers_to_take_away()
    {
        var asked = new DateTime(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc);
        Assert.True(KeepText.MadeByThePicker(asked.AddSeconds(4), asked));
        Assert.False(KeepText.MadeByThePicker(asked.AddSeconds(-1), asked));       // an empty file the person had there a moment before
        Assert.False(KeepText.MadeByThePicker(asked.AddDays(-30), asked));
    }
}
