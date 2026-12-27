using System.Buffers.Binary;
using System.Text;
using NeonSift.Engine.Media;
using NeonSift.Engine.Media.Wic;

namespace NeonSift.Engine.Tests.Support;

/// <summary>Synthetic test images. Nothing here is a real photograph.</summary>
internal static class TestImages
{
    public static readonly (byte B, byte G, byte R) Red = (0, 0, 255);
    public static readonly (byte B, byte G, byte R) Green = (0, 255, 0);
    public static readonly (byte B, byte G, byte R) Blue = (255, 0, 0);
    public static readonly (byte B, byte G, byte R) White = (255, 255, 255);

    /// <summary>One codec for the whole test run; it is thread-safe.</summary>
    public static WicImageCodec Codec { get; } = OperatingSystem.IsWindowsVersionAtLeast(8)
        ? new WicImageCodec()
        : throw new PlatformNotSupportedException();

    public static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "Samples", name);

    /// <summary>Red top left, green top right, blue bottom left, white bottom right: any flip or turn shows.</summary>
    public static PixelBuffer Quadrants(int width, int height)
    {
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (b, g, r) = (x < width / 2, y < height / 2) switch
                {
                    (true, true) => Red,
                    (false, true) => Green,
                    (true, false) => Blue,
                    (false, false) => White,
                };
                var i = ((y * width) + x) * 3;
                (pixels[i], pixels[i + 1], pixels[i + 2]) = (b, g, r);
            }
        }

        return new PixelBuffer(width, height, pixels);
    }

    /// <summary>The colour at a point given as fractions of the width and height.</summary>
    public static (byte B, byte G, byte R) At(PixelBuffer image, double fx, double fy)
    {
        var i = (((int)(fy * image.Height) * image.Width) + (int)(fx * image.Width)) * 3;
        return (image.Bgr[i], image.Bgr[i + 1], image.Bgr[i + 2]);
    }

    /// <summary>Asserts the four quadrant colours, allowing for JPEG loss.</summary>
    public static void AssertUprightQuadrants(PixelBuffer image)
    {
        AssertClose(Red, At(image, 0.25, 0.25));
        AssertClose(Green, At(image, 0.75, 0.25));
        AssertClose(Blue, At(image, 0.25, 0.75));
        AssertClose(White, At(image, 0.75, 0.75));
    }

    public static void AssertClose((byte B, byte G, byte R) expected, (byte B, byte G, byte R) actual, int tolerance = 40)
    {
        Assert.True(
            Math.Abs(expected.B - actual.B) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.R - actual.R) <= tolerance,
            $"Expected about BGR {expected}, got {actual}.");
    }

    /// <summary>
    /// Rearranges an upright image the way a camera would have stored it for the given EXIF
    /// orientation. Written from the EXIF definition (which visual edge stored row 0 and
    /// column 0 are), independently of the engine's code.
    /// </summary>
    public static PixelBuffer StoreWithOrientation(PixelBuffer upright, int orientation)
    {
        int vw = upright.Width, vh = upright.Height;
        var swap = orientation >= 5;
        int sw = swap ? vh : vw, sh = swap ? vw : vh;
        var stored = new byte[sw * sh * 3];

        for (var row = 0; row < sh; row++)
        {
            for (var column = 0; column < sw; column++)
            {
                // Visual position of stored (row, column).
                var (vx, vy) = orientation switch
                {
                    1 => (column, row),                         // row 0 top, column 0 left
                    2 => (vw - 1 - column, row),                // top, right
                    3 => (vw - 1 - column, vh - 1 - row),       // bottom, right
                    4 => (column, vh - 1 - row),                // bottom, left
                    5 => (row, column),                         // left, top
                    6 => (vw - 1 - row, column),                // right, top
                    7 => (vw - 1 - row, vh - 1 - column),       // right, bottom
                    8 => (row, vh - 1 - column),                // left, bottom
                    _ => throw new ArgumentOutOfRangeException(nameof(orientation)),
                };

                Array.Copy(upright.Bgr, ((vy * vw) + vx) * 3, stored, ((row * sw) + column) * 3, 3);
            }
        }

        return new PixelBuffer(sw, sh, stored);
    }

    /// <summary>Writes a JPEG of the image, optionally with an EXIF block.</summary>
    public static string WriteJpeg(string path, PixelBuffer image, byte[]? exif = null)
    {
        var jpeg = Codec.EncodeJpeg(image, int.MaxValue);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, exif is null ? jpeg : InsertExif(jpeg, exif));
        return path;
    }

    /// <summary>Puts an EXIF block (a TIFF structure) into a JPEG as its first APP1 segment.</summary>
    public static byte[] InsertExif(byte[] jpeg, byte[] tiff)
    {
        var segment = new byte[4 + 6 + tiff.Length];
        segment[0] = 0xFF;
        segment[1] = 0xE1;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)(2 + 6 + tiff.Length));
        "Exif\0\0"u8.CopyTo(segment.AsSpan(4));
        tiff.CopyTo(segment.AsSpan(10));
        return [.. jpeg.AsSpan(0, 2), .. segment, .. jpeg.AsSpan(2)];
    }

    /// <summary>Builds a well-formed little-endian EXIF block from the values given.</summary>
    public static byte[] Exif(
        int? orientation = null,
        string? make = null,
        string? model = null,
        string? lens = null,
        string? dateTimeOriginal = null,
        string? offsetTimeOriginal = null,
        (double Latitude, double Longitude)? gps = null)
    {
        var exif = new List<Entry>();
        Add(exif, 0x9003, dateTimeOriginal);
        Add(exif, 0x9011, offsetTimeOriginal);
        Add(exif, 0xA434, lens);

        var gpsEntries = new List<Entry>();
        if (gps is var (latitude, longitude))
        {
            gpsEntries.Add(Ascii(1, latitude >= 0 ? "N" : "S"));
            gpsEntries.Add(Rationals(2, Math.Abs(latitude)));
            gpsEntries.Add(Ascii(3, longitude >= 0 ? "E" : "W"));
            gpsEntries.Add(Rationals(4, Math.Abs(longitude)));
        }

        var root = new List<Entry>();
        Add(root, 0x010F, make);
        Add(root, 0x0110, model);
        if (orientation is { } value)
        {
            root.Add(new Entry(0x0112, 3, 1, [(byte)value, 0]));
        }

        // Pointer entries have fixed size, so sizes are known before the offsets are.
        var rootSize = Size(root.Count + (exif.Count > 0 ? 1 : 0) + (gpsEntries.Count > 0 ? 1 : 0), root);
        var exifOffset = 8 + rootSize;
        var gpsOffset = exifOffset + (exif.Count > 0 ? Size(exif.Count, exif) : 0);

        if (exif.Count > 0)
        {
            root.Add(Long(0x8769, (uint)exifOffset));
        }

        if (gpsEntries.Count > 0)
        {
            root.Add(Long(0x8825, (uint)gpsOffset));
        }

        var tiff = new List<byte> { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0 };
        tiff.AddRange(Directory_(root, 8));
        if (exif.Count > 0)
        {
            tiff.AddRange(Directory_(exif, exifOffset));
        }

        if (gpsEntries.Count > 0)
        {
            tiff.AddRange(Directory_(gpsEntries, gpsOffset));
        }

        return [.. tiff];
    }

    /// <summary>An EXIF header followed by whatever the test wants the first directory to be.</summary>
    public static byte[] RawExif(uint firstDirectoryOffset, params byte[] rest)
    {
        var tiff = new byte[8 + rest.Length];
        "II*\0"u8.CopyTo(tiff);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), firstDirectoryOffset);
        rest.CopyTo(tiff.AsSpan(8));
        return tiff;
    }

    /// <summary>One raw 12-byte directory entry, for hand-built broken blocks.</summary>
    public static byte[] RawEntry(ushort tag, ushort type, uint count, uint value)
    {
        var entry = new byte[12];
        BinaryPrimitives.WriteUInt16LittleEndian(entry, tag);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(2), type);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4), count);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(8), value);
        return entry;
    }

    private static void Add(List<Entry> entries, ushort tag, string? text)
    {
        if (text is not null)
        {
            entries.Add(Ascii(tag, text));
        }
    }

    private static Entry Ascii(ushort tag, string text)
    {
        var bytes = Encoding.Latin1.GetBytes(text + "\0");
        return new Entry(tag, 2, (uint)bytes.Length, bytes);
    }

    private static Entry Long(ushort tag, uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return new Entry(tag, 4, 1, bytes);
    }

    private static Entry Rationals(ushort tag, double degrees)
    {
        var whole = Math.Floor(degrees);
        var minutes = Math.Floor((degrees - whole) * 60);
        var seconds = (degrees - whole - (minutes / 60)) * 3600;

        var bytes = new byte[24];
        Write(0, (uint)whole, 1);
        Write(8, (uint)minutes, 1);
        Write(16, (uint)Math.Round(seconds * 10000), 10000);
        return new Entry(tag, 5, 3, bytes);

        void Write(int at, uint numerator, uint denominator)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), numerator);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at + 4), denominator);
        }
    }

    private static int Size(int entryCount, List<Entry> entries) =>
        2 + (12 * entryCount) + 4 + entries.Where(e => e.Value.Length > 4).Sum(e => Padded(e.Value.Length));

    private static int Padded(int length) => length + (length & 1);

    private static byte[] Directory_(List<Entry> entries, int offset)
    {
        var sorted = entries.OrderBy(e => e.Tag).ToList();
        var header = 2 + (12 * sorted.Count) + 4;
        var bytes = new byte[Size(sorted.Count, sorted)];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)sorted.Count);

        var data = header;
        for (var i = 0; i < sorted.Count; i++)
        {
            var entry = bytes.AsSpan(2 + (12 * i), 12);
            BinaryPrimitives.WriteUInt16LittleEndian(entry, sorted[i].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], sorted[i].Type);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], sorted[i].Count);

            if (sorted[i].Value.Length <= 4)
            {
                sorted[i].Value.CopyTo(entry[8..]);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)(offset + data));
                sorted[i].Value.CopyTo(bytes.AsSpan(data));
                data += Padded(sorted[i].Value.Length);
            }
        }

        return bytes;
    }

    private sealed record Entry(ushort Tag, ushort Type, uint Count, byte[] Value);
}
