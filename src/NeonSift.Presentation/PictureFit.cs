using System.Buffers.Binary;

namespace NeonSift.Presentation;

/// <summary>
/// How small a picture can be decoded for the room it is drawn in. A thumbnail comes larger
/// than a cell of the grid, and a picture decoded whole keeps all its pixels in memory however
/// small it is drawn.
/// </summary>
public static class PictureFit
{
    /// <summary>
    /// The width in pixels to decode a picture at so that it covers a square of
    /// <paramref name="side"/> pixels when it fills it and is cropped, or 0 to decode it whole:
    /// when its size cannot be told, or when it is no larger than what is needed.
    /// </summary>
    /// <param name="picture">The picture's bytes: a JPEG or a PNG.</param>
    /// <param name="side">The side of the square, in pixels of the screen.</param>
    public static int DecodeWidth(ReadOnlySpan<byte> picture, int side)
    {
        if (side <= 0 || SizeOf(picture) is not var (width, height))
        {
            return 0;
        }

        // The shorter side is the one that must reach across the square.
        var needed = height >= width ? side : (int)Math.Ceiling((double)side * width / height);
        return needed < width ? needed : 0;
    }

    /// <summary>A picture's width and height as its file says them, or null when it is neither a JPEG nor a PNG that can be read.</summary>
    public static (int Width, int Height)? SizeOf(ReadOnlySpan<byte> picture)
    {
        if (picture.Length >= 24 && picture[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return Positive(BinaryPrimitives.ReadInt32BigEndian(picture[16..]), BinaryPrimitives.ReadInt32BigEndian(picture[20..]));
        }

        if (picture.Length < 4 || picture[0] != 0xFF || picture[1] != 0xD8)
        {
            return null;
        }

        // A JPEG is a row of segments, each a marker and its length. The frame header says the size.
        var at = 2;
        while (at + 4 <= picture.Length)
        {
            if (picture[at] != 0xFF)
            {
                return null;
            }

            var marker = picture[at + 1];
            if (marker == 0xFF)
            {
                at++;       // padding before a marker
                continue;
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD8))
            {
                at += 2;    // a marker with nothing after it
                continue;
            }

            if (marker is 0xD9 or 0xDA)
            {
                return null;        // the picture itself begins, and no size was said
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(picture[(at + 2)..]);
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return at + 9 <= picture.Length
                    ? Positive(BinaryPrimitives.ReadUInt16BigEndian(picture[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(picture[(at + 5)..]))
                    : null;
            }

            if (length < 2)
            {
                return null;
            }

            at += 2 + length;
        }

        return null;
    }

    private static (int Width, int Height)? Positive(int width, int height) => width > 0 && height > 0 ? (width, height) : null;
}
