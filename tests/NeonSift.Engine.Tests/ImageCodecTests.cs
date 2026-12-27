using System.Diagnostics;
using NeonSift.Engine.Media;
using NeonSift.Engine.Media.Wic;
using NeonSift.Engine.Tests.Support;
using Windows.Win32;

namespace NeonSift.Engine.Tests;

/// <summary>
/// Tests that measure the whole process, so they run while no other test does. The leak
/// test below reads the process's private memory, and the tests that load the real model
/// (hundreds of megabytes, on the CPU and on the NPU) would otherwise show up in it.
/// Tests that hold a step to the clock belong here as well (the NPU's second start, the
/// supervised engine's recovery): among a few hundred others they were seen to run long.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessWideMeasurements
{
    public const string Name = "Process-wide measurements";
}

[Collection(ProcessWideMeasurements.Name)]
public sealed class ImageCodecTests : IDisposable
{
    private static readonly WicImageCodec s_codec = TestImages.Codec;

    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Every_exif_orientation_comes_out_upright(int orientation)
    {
        var upright = TestImages.Quadrants(120, 80);
        var path = TestImages.WriteJpeg(
            _folder.Combine("photo.jpg"), TestImages.StoreWithOrientation(upright, orientation), TestImages.Exif(orientation: orientation));

        var decoded = s_codec.Decode(path, "jpeg", 1600);

        Assert.Equal(orientation, decoded.Metadata.Orientation);
        Assert.Equal((120, 80), (decoded.Width, decoded.Height));
        Assert.Equal((120, 80), (decoded.Pixels.Width, decoded.Pixels.Height));
        TestImages.AssertUprightQuadrants(decoded.Pixels);
    }

    [Fact]
    public void A_file_without_exif_is_taken_as_stored()
    {
        var path = TestImages.WriteJpeg(_folder.Combine("plain.jpg"), TestImages.Quadrants(64, 48));

        var decoded = s_codec.Decode(path, "jpeg", 1600);

        Assert.Equal(ImageMetadata.None, decoded.Metadata);
        TestImages.AssertUprightQuadrants(decoded.Pixels);
    }

    [Fact]
    public void A_large_image_is_reduced_to_the_long_edge_and_keeps_its_shape()
    {
        var path = TestImages.WriteJpeg(_folder.Combine("large.jpg"), TestImages.Quadrants(4000, 3000));

        var decoded = s_codec.Decode(path, "jpeg", ThumbnailSize.Preview.LongEdge());

        Assert.Equal((4000, 3000), (decoded.Width, decoded.Height));
        Assert.Equal((1600, 1200), (decoded.Pixels.Width, decoded.Pixels.Height));
        TestImages.AssertUprightQuadrants(decoded.Pixels);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(200, 1)]
    public void A_small_image_is_never_enlarged(int width, int height)
    {
        var path = TestImages.WriteJpeg(_folder.Combine("small.jpg"), TestImages.Quadrants(width, height));

        var decoded = s_codec.Decode(path, "jpeg", 1600);
        var thumbnail = s_codec.EncodeJpeg(decoded.Pixels, ThumbnailSize.Grid.LongEdge());
        File.WriteAllBytes(_folder.Combine("thumb.jpg"), thumbnail);

        Assert.Equal((width, height), (decoded.Pixels.Width, decoded.Pixels.Height));
        var again = s_codec.Decode(_folder.Combine("thumb.jpg"), "jpeg", 1600);
        Assert.Equal((width, height), (again.Pixels.Width, again.Pixels.Height));
    }

    [Fact]
    public void A_very_thin_image_keeps_at_least_one_pixel()
    {
        Assert.Equal((1600, 1), WicImageCodec.Fit(8000, 2, 1600));
        Assert.Equal((1, 384), WicImageCodec.Fit(1, 4000, 384));
        Assert.Equal((300, 200), WicImageCodec.Fit(300, 200, 384));
    }

    [Fact]
    public void Thumbnails_are_jpeg_at_the_defined_sizes()
    {
        var decoded = s_codec.Decode(
            TestImages.WriteJpeg(_folder.Combine("photo.jpg"), TestImages.Quadrants(3000, 2000)), "jpeg", ThumbnailSize.Preview.LongEdge());

        foreach (var size in ThumbnailSizes.All)
        {
            var jpeg = s_codec.EncodeJpeg(decoded.Pixels, size.LongEdge());
            var path = _folder.Combine(size.Token() + ".jpg");
            File.WriteAllBytes(path, jpeg);

            Assert.Equal([0xFF, 0xD8], jpeg[..2]);
            var thumbnail = s_codec.Decode(path, "jpeg", int.MaxValue);
            Assert.Equal(WicImageCodec.Fit(3000, 2000, size.LongEdge()), (thumbnail.Pixels.Width, thumbnail.Pixels.Height));
            Assert.Equal(size.LongEdge(), thumbnail.Pixels.Width);
            TestImages.AssertUprightQuadrants(thumbnail.Pixels);
        }
    }

    [Fact]
    public void Png_and_tiff_decode_like_jpeg()
    {
        var image = TestImages.Quadrants(90, 60);
        var png = _folder.Combine("image.png");
        var tiff = _folder.Combine("image.tif");
        File.WriteAllBytes(png, s_codec.Encode(image, int.MaxValue, PInvoke.GUID_ContainerFormatPng));
        File.WriteAllBytes(tiff, s_codec.Encode(image, int.MaxValue, PInvoke.GUID_ContainerFormatTiff));

        // Lossless formats: the pixels come back exactly.
        Assert.Equal(image.Bgr, s_codec.Decode(png, "png", 1600).Pixels.Bgr);
        Assert.Equal(image.Bgr, s_codec.Decode(tiff, "tiff", 1600).Pixels.Bgr);
    }

    [Fact]
    public void Cmyk_becomes_recognisable_rgb()
    {
        var decoded = s_codec.Decode(TestImages.Sample("cmyk.jpg"), "jpeg", 1600);

        // Converted without a colour profile, so the colours shift; each quadrant must still
        // be clearly the colour it was.
        Assert.Equal((64, 48), (decoded.Pixels.Width, decoded.Pixels.Height));
        var red = TestImages.At(decoded.Pixels, 0.25, 0.25);
        var green = TestImages.At(decoded.Pixels, 0.75, 0.25);
        var blue = TestImages.At(decoded.Pixels, 0.25, 0.75);
        var white = TestImages.At(decoded.Pixels, 0.75, 0.75);
        Assert.True(red.R > red.G + 40 && red.R > red.B + 40, $"red quadrant was {red}");
        Assert.True(green.G > green.R + 40 && green.G > green.B + 40, $"green quadrant was {green}");
        Assert.True(blue.B > blue.R + 40 && blue.B > blue.G + 40, $"blue quadrant was {blue}");
        Assert.True(white.R > 200 && white.G > 200 && white.B > 200, $"white quadrant was {white}");
    }

    [Theory]
    [InlineData("progressive.jpg", "jpeg")]
    [InlineData("palette.png", "png")]
    [InlineData("alpha.png", "png")]
    [InlineData("lzw.tif", "tiff")]
    public void Unusual_pixel_formats_become_plain_colour(string sample, string mediaType)
    {
        var decoded = s_codec.Decode(TestImages.Sample(sample), mediaType, 1600);

        Assert.Equal((64, 48), (decoded.Pixels.Width, decoded.Pixels.Height));
        TestImages.AssertUprightQuadrants(decoded.Pixels);
    }

    [Fact]
    public void Sixteen_bit_grey_becomes_eight_bit_colour()
    {
        var decoded = s_codec.Decode(TestImages.Sample("gray16.png"), "png", 1600);

        var (darkB, darkG, darkR) = TestImages.At(decoded.Pixels, 0.25, 0.5);
        var (lightB, lightG, lightR) = TestImages.At(decoded.Pixels, 0.75, 0.5);
        Assert.True(darkB == darkG && darkG == darkR && darkR < 40, $"dark side was {(darkB, darkG, darkR)}");
        Assert.True(lightB == lightG && lightG == lightR && lightR > 200, $"light side was {(lightB, lightG, lightR)}");
    }

    [Theory]
    [InlineData("not-an-image.jpg")]
    [InlineData("empty.jpg")]
    public void A_damaged_file_fails_with_a_reason_and_nothing_else(string sample)
    {
        var ex = Assert.Throws<ImageDecodeException>(() => s_codec.Decode(TestImages.Sample(sample), "jpeg", 1600));

        Assert.Equal(ImageDecodeFailure.CannotDecode, ex.Failure);

        // The codec is still usable afterwards.
        var good = TestImages.WriteJpeg(_folder.Combine("good.jpg"), TestImages.Quadrants(64, 48));
        TestImages.AssertUprightQuadrants(s_codec.Decode(good, "jpeg", 1600).Pixels);
    }

    [Fact]
    public void A_file_cut_short_still_gives_what_could_be_read()
    {
        // WIC's JPEG decoder fills the missing rows rather than failing. A partial thumbnail
        // is more use than none; what matters is that it neither throws nor hangs.
        var decoded = s_codec.Decode(TestImages.Sample("truncated.jpg"), "jpeg", 1600);

        Assert.Equal((160, 120), (decoded.Pixels.Width, decoded.Pixels.Height));
    }

    [Fact]
    public void A_format_this_machine_has_no_decoder_for_is_reported_as_a_missing_codec()
    {
        // No machine has a decoder for a made-up raw format, so this path can be tested anywhere.
        File.WriteAllText(_folder.Combine("photo.zzz"), "sensor data no codec here understands");

        var ex = Assert.Throws<ImageDecodeException>(() => s_codec.Decode(_folder.Combine("photo.zzz"), "raw:zzz", 1600));

        Assert.Equal(ImageDecodeFailure.CodecNotInstalled, ex.Failure);
        Assert.DoesNotContain("photo.zzz", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_file_is_an_io_error_not_a_decode_error()
    {
        Assert.Throws<FileNotFoundException>(() => s_codec.Decode(_folder.Combine("nope.jpg"), "jpeg", 1600));
    }

    [Fact]
    public void The_basic_formats_are_always_decodable()
    {
        Assert.Superset(new HashSet<string> { "jpeg", "png", "tiff" }, (ISet<string>)s_codec.DecodableMediaTypes.ToHashSet());
    }

    [Fact]
    public void Decoding_leaves_the_file_free_for_other_programs()
    {
        var path = TestImages.WriteJpeg(_folder.Combine("photo.jpg"), TestImages.Quadrants(64, 48));

        using (new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            TestImages.AssertUprightQuadrants(s_codec.Decode(path, "jpeg", 1600).Pixels);
        }

        // And nothing is left open afterwards.
        File.Delete(path);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Decoding_works_from_many_threads_at_once()
    {
        var path = TestImages.WriteJpeg(_folder.Combine("photo.jpg"), TestImages.Quadrants(800, 600));

        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 8 }, _ =>
        {
            var decoded = s_codec.Decode(path, "jpeg", 384);
            TestImages.AssertUprightQuadrants(decoded.Pixels);
            Assert.NotEmpty(s_codec.EncodeJpeg(decoded.Pixels, 384));
        });
    }

    [Fact]
    public void Thousands_of_decodes_including_failures_leak_neither_memory_nor_handles()
    {
        var good = TestImages.WriteJpeg(
            _folder.Combine("good.jpg"), TestImages.Quadrants(320, 240), TestImages.Exif(orientation: 6, make: "Maker", gps: (47.6, -122.3)));
        var bad = TestImages.Sample("not-an-image.jpg");

        void Cycle(int count)
        {
            for (var i = 0; i < count; i++)
            {
                var decoded = s_codec.Decode(good, "jpeg", 384);
                s_codec.EncodeJpeg(decoded.Pixels, 384);
                Assert.Throws<ImageDecodeException>(() => s_codec.Decode(bad, "jpeg", 384));
            }
        }

        using var process = Process.GetCurrentProcess();
        Cycle(200);                       // warm up: pools, lazily loaded codecs
        process.Refresh();
        var handlesBefore = process.HandleCount;
        var privateBefore = process.PrivateMemorySize64;

        Cycle(2000);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        process.Refresh();
        var handleGrowth = process.HandleCount - handlesBefore;
        var memoryGrowthMb = (process.PrivateMemorySize64 - privateBefore) / (1024.0 * 1024.0);

        // 2,000 good decodes, 2,000 encodes and 2,000 failed decodes. One leaked COM object
        // or file handle per cycle would show as thousands of handles; leaked pixel buffers
        // as hundreds of megabytes. Other tests share the process, hence the slack.
        Assert.True(handleGrowth < 200, $"Handles grew by {handleGrowth}.");
        Assert.True(memoryGrowthMb < 150, $"Private memory grew by {memoryGrowthMb:N0} MB.");
    }

    /// <summary>
    /// The nearest thing to a real phone HEIC available without one: Windows encodes a
    /// picture as HEIF and the codec reads it back. This proves the HEIF decode path works
    /// through the same code as JPEG; it says nothing about rotation or metadata in files a
    /// phone writes, which need real samples (issue #21).
    /// </summary>
    [Fact]
    public void A_heif_file_written_by_windows_decodes_when_the_extension_is_installed()
    {
        var heifContainer = new Guid("e1e62521-6787-405b-a339-500715b5763f");
        Assert.SkipUnless(TestImages.Codec.DecodableMediaTypes.Contains("heif"), "The HEIF Image Extensions are not installed.");

        byte[] heif;
        try
        {
            heif = TestImages.Codec.Encode(TestImages.Quadrants(640, 480), int.MaxValue, heifContainer);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException)
        {
            Assert.Skip($"This machine decodes HEIF but cannot encode it ({ex.GetType().Name} 0x{ex.HResult:X8}).");
            return;
        }

        using var folder = new TempFolder();
        var path = folder.Combine("synthetic.heic");
        File.WriteAllBytes(path, heif);

        var decoded = TestImages.Codec.Decode(path, "heif", 320);

        Assert.Equal((640, 480, 320, 240), (decoded.Width, decoded.Height, decoded.Pixels.Width, decoded.Pixels.Height));
        TestImages.AssertUprightQuadrants(decoded.Pixels);
    }
}

public sealed class MetadataTests : IDisposable
{
    private static readonly WicImageCodec s_codec = TestImages.Codec;

    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Camera_lens_time_and_place_are_read()
    {
        var path = Write(TestImages.Exif(
            orientation: 1,
            make: "Panasonic",
            model: "DC-G9M2",
            lens: "LEICA DG 12-60/F2.8-4.0",
            dateTimeOriginal: "2026:07:14 18:30:05",
            offsetTimeOriginal: "+02:00",
            gps: (48.137154, 11.576124)));

        var metadata = s_codec.Decode(path, "jpeg", 384).Metadata;

        Assert.Equal("Panasonic", metadata.CameraMake);
        Assert.Equal("DC-G9M2", metadata.CameraModel);
        Assert.Equal("LEICA DG 12-60/F2.8-4.0", metadata.LensModel);
        Assert.Equal(new DateTime(2026, 7, 14, 18, 30, 5), metadata.CapturedAt);
        Assert.Equal(DateTimeKind.Unspecified, metadata.CapturedAt!.Value.Kind);
        Assert.Equal(120, metadata.OffsetMinutes);
        Assert.Equal(48.137154, metadata.Latitude!.Value, 5);
        Assert.Equal(11.576124, metadata.Longitude!.Value, 5);
    }

    [Fact]
    public void Without_an_offset_the_time_stays_wall_clock_and_says_so()
    {
        var metadata = s_codec.Decode(Write(TestImages.Exif(dateTimeOriginal: "2019:12:31 23:59:59")), "jpeg", 384).Metadata;

        Assert.Equal(new DateTime(2019, 12, 31, 23, 59, 59), metadata.CapturedAt);
        Assert.Equal(DateTimeKind.Unspecified, metadata.CapturedAt!.Value.Kind);
        Assert.Null(metadata.OffsetMinutes);
    }

    [Fact]
    public void South_and_west_are_negative()
    {
        var metadata = s_codec.Decode(Write(TestImages.Exif(gps: (-33.8568, -70.6483))), "jpeg", 384).Metadata;

        Assert.Equal(-33.8568, metadata.Latitude!.Value, 4);
        Assert.Equal(-70.6483, metadata.Longitude!.Value, 4);
    }

    [Theory]
    [InlineData("0000:00:00 00:00:00", null)]
    [InlineData("    :  :     :  :  ", null)]
    [InlineData("2026-07-14T18:30:05", null)]
    [InlineData("2026:13:45 25:61:61", null)]
    [InlineData("", null)]
    public void A_time_that_is_not_a_time_is_absent(string dateTime, string? offset)
    {
        Assert.Equal((null, null), ExifText.ParseCaptureTime(dateTime, offset));
    }

    [Theory]
    [InlineData("+02:00", 120)]
    [InlineData("-07:30", -450)]
    [InlineData("+00:00", 0)]
    [InlineData("+14:00", 840)]
    [InlineData("+15:00", null)]
    [InlineData("02:00", null)]
    [InlineData("+2:00", null)]
    [InlineData("   :  ", null)]
    [InlineData(null, null)]
    public void Offsets_parse_strictly(string? text, int? expected)
    {
        Assert.Equal(expected, ExifText.ParseOffset(text));
    }

    [Fact]
    public void An_unparsable_offset_leaves_the_time_as_wall_clock()
    {
        var (time, offset) = ExifText.ParseCaptureTime("2026:07:14 18:30:05", "Z");

        Assert.Equal(new DateTime(2026, 7, 14, 18, 30, 5), time);
        Assert.Null(offset);
    }

    [Theory]
    [InlineData(91.0, 0.0, 0.0, "N")]
    [InlineData(10.0, 0.0, 0.0, "X")]
    [InlineData(10.0, 0.0, 0.0, null)]
    [InlineData(-10.0, 0.0, 0.0, "N")]
    [InlineData(double.NaN, 0.0, 0.0, "N")]
    public void Coordinates_out_of_range_are_absent(double degrees, double minutes, double seconds, string? hemisphere)
    {
        Assert.Null(ExifText.ParseCoordinate([degrees, minutes, seconds], hemisphere, 90));
    }

    [Fact]
    public void Text_is_trimmed_and_control_characters_are_refused()
    {
        Assert.Equal("Canon", ExifText.Clean("  Canon  \0garbage"));
        Assert.Null(ExifText.Clean("   \0"));
        Assert.Null(ExifText.Clean("Bad\u0007Bell"));
        Assert.Equal(200, ExifText.Clean(new string('x', 5000))!.Length);
    }

    [Fact]
    public void Text_outside_ascii_is_read_as_utf8_or_latin1_never_the_machines_code_page()
    {
        Assert.Equal("Caméra Ünïcode", ExifText.Decode("Caméra Ünïcode\0"u8));
        Assert.Equal("カメラ", ExifText.Decode("カメラ"u8));
        Assert.Equal("Caméra", ExifText.Decode([(byte)'C', (byte)'a', (byte)'m', 0xE9, (byte)'r', (byte)'a', 0]));
        Assert.Equal("Plain", ExifText.Decode("Plain\0left over"u8));
        Assert.Null(ExifText.Decode([]));
        Assert.Equal(200, ExifText.Decode(Enumerable.Repeat((byte)'x', 100_000).ToArray())!.Length);
    }

    [Fact]
    public void Long_utf8_text_cut_inside_a_character_is_still_read_as_utf8()
    {
        // 1,599 one-byte characters, then two-byte ones: the 1,600-byte cut lands inside "é".
        var text = new string('a', 1599) + new string('é', 50);
        var threeByte = new string('a', 1598) + new string('カ', 50);        // cut after two of three bytes

        Assert.Equal(new string('a', 200), ExifText.Decode(System.Text.Encoding.UTF8.GetBytes(text)));
        Assert.Equal(new string('a', 200), ExifText.Decode(System.Text.Encoding.UTF8.GetBytes(threeByte)));
        Assert.Equal(new string('é', 200), ExifText.Decode(System.Text.Encoding.UTF8.GetBytes(new string('é', 5000))));
        Assert.DoesNotContain('Ã', ExifText.Decode(System.Text.Encoding.UTF8.GetBytes("x" + new string('é', 5000)))!);
    }

    [Fact]
    public void A_camera_name_with_accents_survives_the_trip_through_the_decoder()
    {
        // The test writer stores text as Latin-1, as older cameras and editors do.
        var path = Write(TestImages.Exif(make: "Société Générale d'Optique", model: "Zoëtrope 3", lens: "Größe 50mm"));

        var metadata = s_codec.Decode(path, "jpeg", 384).Metadata;

        Assert.Equal("Société Générale d'Optique", metadata.CameraMake);
        Assert.Equal("Zoëtrope 3", metadata.CameraModel);
        Assert.Equal("Größe 50mm", metadata.LensModel);
    }

    public static TheoryData<string, byte[]> BrokenExif => new()
    {
        { "directory offset past the end", TestImages.RawExif(0xFFFF_FFF0) },
        { "directory offset zero", TestImages.RawExif(0) },
        { "entry count larger than the block", TestImages.RawExif(8, 0xFF, 0xFF) },
        { "ascii value with a huge count", TestImages.RawExif(8, [1, 0, .. TestImages.RawEntry(0x010F, 2, 0xFFFF_FFFF, 0x20), 0, 0, 0, 0]) },
        { "exif pointer back to the first directory", TestImages.RawExif(8, [1, 0, .. TestImages.RawEntry(0x8769, 4, 1, 8), 0, 0, 0, 0]) },
        { "next-directory pointer to itself", TestImages.RawExif(8, [1, 0, .. TestImages.RawEntry(0x0112, 3, 1, 1), 8, 0, 0, 0]) },
        { "unknown type and zero count", TestImages.RawExif(8, [1, 0, .. TestImages.RawEntry(0x0112, 99, 0, 0), 0, 0, 0, 0]) },
        { "not a tiff header", [.. "garbage!garbage!"u8] },
        { "empty", [] },
    };

    [Theory]
    [MemberData(nameof(BrokenExif))]
    public void Broken_or_hostile_exif_costs_bounded_work_and_never_the_thumbnail(string what, byte[] exif)
    {
        var path = Write(exif);

        var watch = Stopwatch.StartNew();
        var decoded = s_codec.Decode(path, "jpeg", 384);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"'{what}' took {watch.Elapsed}.");
        TestImages.AssertUprightQuadrants(decoded.Pixels);
        Assert.Null(decoded.Metadata.CameraMake);
        Assert.Null(decoded.Metadata.CapturedAt);
    }

    private string Write(byte[] exif) =>
        TestImages.WriteJpeg(_folder.Combine($"{Guid.NewGuid():N}.jpg"), TestImages.Quadrants(64, 48), exif);
}
