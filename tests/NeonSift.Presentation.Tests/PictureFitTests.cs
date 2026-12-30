using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class PictureFitTests
{
    /// <summary>The beginning of a JPEG: a JFIF header, a table, then the frame header with the size.</summary>
    private static byte[] Jpeg(int width, int height, byte frame = 0xC0) =>
    [
        0xFF, 0xD8,
        0xFF, 0xE0, 0x00, 0x10, .. new byte[14],
        0xFF, 0xDB, 0x00, 0x04, 0x00, 0x00,
        0xFF, frame, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x03, .. new byte[9],
        0xFF, 0xDA,
    ];

    private static byte[] Png(int width, int height) =>
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
        0x00, 0x00, (byte)(width >> 8), (byte)width, 0x00, 0x00, (byte)(height >> 8), (byte)height, 0x08, 0x02,
    ];

    [Fact]
    public void A_pictures_size_is_read_from_its_first_bytes()
    {
        Assert.Equal((384, 256), PictureFit.SizeOf(Jpeg(384, 256)));
        Assert.Equal((256, 384), PictureFit.SizeOf(Jpeg(256, 384, frame: 0xC2)));       // a progressive one
        Assert.Equal((384, 288), PictureFit.SizeOf(Png(384, 288)));
    }

    [Fact]
    public void What_is_no_picture_or_is_cut_off_has_no_size()
    {
        Assert.Null(PictureFit.SizeOf([]));
        Assert.Null(PictureFit.SizeOf("not a picture at all, whatever its name says"u8));
        Assert.Null(PictureFit.SizeOf(Jpeg(384, 256).AsSpan(0, 30)));
        Assert.Null(PictureFit.SizeOf(Jpeg(0, 256)));
    }

    [Fact]
    public void A_thumbnail_is_decoded_so_that_its_shorter_side_covers_the_cell()
    {
        // Wider than tall: the height must reach 176, so the width is one and a half times that.
        Assert.Equal(264, PictureFit.DecodeWidth(Jpeg(384, 256), 176));

        // Taller than wide: the width is the shorter side.
        Assert.Equal(176, PictureFit.DecodeWidth(Jpeg(256, 384), 176));
        Assert.Equal(176, PictureFit.DecodeWidth(Jpeg(384, 384), 176));
    }

    [Fact]
    public void A_picture_no_larger_than_its_room_is_decoded_whole()
    {
        Assert.Equal(0, PictureFit.DecodeWidth(Jpeg(384, 256), 256));       // a cell on a dense screen: every pixel is needed
        Assert.Equal(0, PictureFit.DecodeWidth(Jpeg(120, 80), 176));        // a small original is never enlarged
        Assert.Equal(0, PictureFit.DecodeWidth(Jpeg(384, 256), 0));         // the viewer asks for all of it
        Assert.Equal(0, PictureFit.DecodeWidth("not a picture"u8, 176));    // unknown: left to the decoder
    }
}
