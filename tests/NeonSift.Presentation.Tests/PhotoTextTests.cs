using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class PhotoTextTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public PhotoTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    [Fact]
    public void Capture_time_says_whether_the_zone_is_known()
    {
        var taken = new DateTime(2024, 2, 12, 14, 15, 0);

        Assert.Equal("Not recorded", PhotoText.CapturedAt(LibraryClient.Photo(1)));
        Assert.Equal("12 February 2024, 14:15 (camera time, zone not recorded)", PhotoText.CapturedAt(LibraryClient.Photo(1, taken)));
        Assert.Equal("12 February 2024, 14:15 (UTC-08:00)", PhotoText.CapturedAt(LibraryClient.Photo(1, taken, offsetMinutes: -480)));
        Assert.Equal("12 February 2024, 14:15 (UTC+05:30)", PhotoText.CapturedAt(LibraryClient.Photo(1, taken, offsetMinutes: 330)));
        Assert.Equal("12 February 2024, 14:15 (UTC+00:00)", PhotoText.CapturedAt(LibraryClient.Photo(1, taken, offsetMinutes: 0)));
        Assert.Equal("February 2024", PhotoText.Month(LibraryClient.Photo(1, taken)));
        Assert.Null(PhotoText.Month(LibraryClient.Photo(1)));
    }

    [Fact]
    public void A_raw_and_its_jpeg_are_said_in_words_and_each_file_is_listed_with_its_kind_and_size()
    {
        var alone = LibraryClient.Photo(1, new DateTime(2024, 2, 12, 14, 15, 0));
        var pair = alone with { Paired = [new PairedFile(8, "photo-1.CR2", "raw:cr2", 25 * 1024 * 1024, false)] };
        var three = pair with { MediaType = "heif", Paired = [.. pair.Paired, new PairedFile(9, "photo-1.dng", "raw:dng", 512, true)] };

        Assert.Null(PhotoText.Pair(alone));
        Assert.Null(PhotoText.PairExplanation(alone));
        Assert.Empty(PhotoText.Files(alone, null));
        Assert.Null(PhotoText.Pair(alone with { Paired = [] }));

        Assert.Equal("RAW+JPEG", PhotoText.Pair(pair));
        Assert.Equal("RAW+HEIF", PhotoText.Pair(three));
        Assert.Equal($"One photo in 2 files: {alone.FileName} and photo-1.CR2", PhotoText.PairExplanation(pair));
        Assert.Equal($"One photo in 3 files: {alone.FileName}, photo-1.CR2 and photo-1.dng", PhotoText.PairExplanation(three));
        Assert.Equal($"{alone.FileName}, RAW and JPEG, taken 12 February 2024", PhotoText.Label(pair));

        // Before the details are here the shown file's size is not known; it is not made up.
        Assert.Equal(
            [new PhotoFile(1, alone.FileName, "JPEG", true), new PhotoFile(8, "photo-1.CR2", "RAW (CR2), 25.0 MB", true)],
            PhotoText.Files(pair, null));
        Assert.Equal(
            [new PhotoFile(1, alone.FileName, "HEIF, 2.0 MB", true), new PhotoFile(8, "photo-1.CR2", "RAW (CR2), 25.0 MB", true), new PhotoFile(9, "photo-1.dng", "RAW (DNG), 512 bytes, file missing", false)],
            PhotoText.Files(three, new AssetDetail(three, "Trips", "2024", 2 * 1024 * 1024)));

        // A drive that is away is away for every file of the pair; a missing JPEG is not shown where it is not.
        Assert.All(PhotoText.Files(pair with { IsVolumeOnline = false }, null), file => Assert.False(file.CanBeShown));
        Assert.Equal([false, true], PhotoText.Files(pair with { IsMissing = true }, null).Select(file => file.CanBeShown));

        // The facts say it is a pair, and leave each file's size to the list of files.
        var facts = PhotoText.Facts(pair, new AssetDetail(pair, "Trips", "2024", 2 * 1024 * 1024));
        Assert.Contains(("Format", "RAW+JPEG, 2 files"), facts);
        Assert.DoesNotContain(facts, fact => fact.Name == "File size");
        Assert.Contains(PhotoText.Facts(alone, new AssetDetail(alone, "Trips", "2024", 2 * 1024 * 1024)), fact => fact.Name == "File size");
    }

    [Fact]
    public void Find_similar_is_offered_only_for_a_photo_the_engine_has_made_searchable()
    {
        Assert.False(PhotoText.CanBeCompared(LibraryClient.Photo(1, searchable: false)));
        Assert.True(PhotoText.CanBeCompared(LibraryClient.Photo(1)));
    }

    [Fact]
    public void A_photo_carries_one_mark_and_missing_wins_over_offline()
    {
        Assert.Null(PhotoText.Mark(LibraryClient.Photo(1)));
        Assert.Equal("offline", PhotoText.Mark(LibraryClient.Photo(1, online: false))!.Kind);
        Assert.Equal("missing", PhotoText.Mark(LibraryClient.Photo(1, missing: true))!.Kind);
        Assert.Equal("missing", PhotoText.Mark(LibraryClient.Photo(1, online: false, missing: true))!.Kind);
        Assert.Equal("pending", PhotoText.Mark(LibraryClient.Photo(1, thumbnail: false))!.Kind);

        var failed = PhotoText.Mark(LibraryClient.Photo(1, thumbnail: false, failure: "thumbnail: codec not installed (0x88982F50)"))!;
        Assert.Equal("failed", failed.Kind);
        Assert.Contains("Microsoft Store", failed.Explanation, StringComparison.Ordinal);

        // An offline photo that also has no thumbnail is first of all offline: that is what the person can fix.
        Assert.Equal("offline", PhotoText.Mark(LibraryClient.Photo(1, thumbnail: false, online: false))!.Kind);
    }

    [Theory]
    [InlineData("thumbnail: cannot decode (0x88982F61)", "damaged")]
    [InlineData("thumbnail: unreadable", "could not be read")]
    [InlineData("thumbnail: could not be stored", "free space")]
    [InlineData("hash: something new", "hash: something new")]
    public void Failure_reasons_are_worded_for_a_person_and_unknown_ones_are_shown_as_they_are(string reason, string expected) =>
        Assert.Contains(expected, PhotoText.Failure(reason), StringComparison.Ordinal);

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1023, "1023 bytes")]
    [InlineData(1024, "1 KB")]
    [InlineData(7_654_321, "7.3 MB")]
    [InlineData(3L * 1024 * 1024 * 1024, "3.00 GB")]
    public void File_sizes_read_like_a_file_browser(long bytes, string expected) =>
        Assert.Equal(expected, PhotoText.FileSize(bytes));

    [Theory]
    [InlineData("jpeg", "JPEG")]
    [InlineData("heif", "HEIF")]
    [InlineData("raw:rw2", "RAW (RW2)")]
    public void Formats_are_named(string mediaType, string expected) =>
        Assert.Equal(expected, PhotoText.Format(mediaType));

    [Fact]
    public void The_spoken_label_names_the_file_the_day_and_what_is_wrong()
    {
        var label = PhotoText.Label(LibraryClient.Photo(7, new DateTime(2024, 2, 12, 14, 15, 0), online: false));

        Assert.Equal("IMG_0007.jpg, taken 12 February 2024, offline", label);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("Maker", null, "Maker")]
    [InlineData(null, "Model 7", "Model 7")]
    [InlineData("Maker", "Maker Model 7", "Maker Model 7")]
    [InlineData("MAKER", "Maker Model 7", "Maker Model 7")]
    [InlineData("Maker", "Model 7", "Maker Model 7")]
    public void The_camera_is_one_name_without_the_maker_twice(string? make, string? model, string? expected) =>
        Assert.Equal(expected, PhotoText.Camera(LibraryClient.Photo(1) with { CameraMake = make, CameraModel = model }));

    [Fact]
    public void The_facts_beside_a_photo_come_in_one_order_and_those_of_the_file_follow_its_detail()
    {
        var photo = LibraryClient.Photo(7, new DateTime(2024, 2, 12, 14, 15, 0), offsetMinutes: 60) with { LensModel = "35mm F2", Latitude = 41.9, Longitude = 12.5 };
        Assert.Equal(
            [
                ("Taken", "12 February 2024, 14:15 (UTC+01:00)"),
                ("Size", "4,000 × 3,000 (12.0 MP)"),
                ("Camera", "Maker Model 7"),
                ("Lens", "35mm F2"),
                ("Location", "41.90000, 12.50000"),
                ("Format", "JPEG"),
            ],
            PhotoText.Facts(photo, null));

        var bare = LibraryClient.Photo(8) with { Width = null, CameraMake = null, CameraModel = null };
        Assert.Equal(
            [("Taken", "Not recorded"), ("Format", "JPEG"), ("File size", "2.0 MB"), ("Volume", "Unnamed volume"), ("Folder", "Top level")],
            PhotoText.Facts(bare, new AssetDetail(bare, "", "", 2 * 1024 * 1024)));
    }

    [Fact]
    public void A_photo_whose_original_cannot_be_reached_says_why_above_its_facts()
    {
        var detail = new AssetDetail(LibraryClient.Photo(7), "Trips", "2024", 1);
        Assert.Null(PhotoText.Notice(LibraryClient.Photo(7), detail));
        Assert.StartsWith("The file is missing. The volume “Trips” is connected,", PhotoText.Notice(LibraryClient.Photo(7, missing: true), detail), StringComparison.Ordinal);
        Assert.Equal(
            "This photo is on its volume, which is not connected. Connect it to scan or open the original.",
            PhotoText.Notice(LibraryClient.Photo(7, online: false), null));
    }

    [Fact]
    public void A_screen_reader_hears_that_a_photo_is_selected_and_when_it_no_longer_is()
    {
        var photo = LibraryClient.Photo(7, new DateTime(2024, 2, 12, 14, 15, 0));

        Assert.Equal(PhotoText.Label(photo) + ", selected", PhotoText.Label(photo, byName: false, selected: true));
        Assert.Equal(PhotoText.Label(photo) + ", found by name, selected", PhotoText.Label(photo, byName: true, selected: true));
        Assert.Equal(PhotoText.Label(photo), PhotoText.Label(photo, byName: false, selected: false));
    }
}
