using System.Globalization;
using NeonSift.UI.Services;

namespace NeonSift.UI.Tests;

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
}
