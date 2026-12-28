using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using NeonSift.Engine.Media;
using NeonSift.Engine.Media.Wic;

namespace NeonSift.Benchmarks;

/// <summary>
/// Makes a library of distinct synthetic photos for measuring NeonSift at size (design 5.2):
/// generated landscapes with a sky, a sun and ridges, each from its own numbers, with EXIF
/// dates spread over years in a folder tree like a real one. The same seed and count give
/// the same pictures. Nothing here is, or is made from, a real photograph.
/// <para>
/// Run with: <c>dotnet run -c Release --project tests/NeonSift.Benchmarks -- make-library
/// &lt;folder&gt; [--count 100000] [--seed 1] [--width 1280] [--replace]</c>
/// </para>
/// <para>
/// A file that is already there is left alone, so a run that was stopped can be carried on.
/// With <c>--replace</c> every file is made again and written only where it differs from what
/// is there (after a change to this generator).
/// </para>
/// </summary>
[SupportedOSPlatform("windows10.0")]
internal static class TestLibrary
{
    /// <summary>Written into the folder first, so a later run knows the folder is one of these and may be added to.</summary>
    public const string MarkerFileName = "neonsift-test-library.json";

    private static readonly Guid s_png = new("1b7cfaf4-713f-473c-bbcd-6137425faeaf");

    private static readonly string[] s_outings =
        ["Coast", "Hills", "Garden", "City", "Lake", "Forest", "Desert", "Harbour", "Snow", "Fields", "Island", "Valley"];

    private static readonly (string Make, string Model)[] s_cameras =
        [("Maker", "Model 7"), ("Maker", "Model 9 Pro"), ("Otherco", "X-20"), ("Otherco", "Compact 3"), ("Phoneworks", "P12")];

    public static int Run(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith('-'))
        {
            Console.Error.WriteLine("Usage: make-library <folder> [--count 100000] [--seed 1] [--width 1280] [--replace]");
            return 2;
        }

        var folder = Path.GetFullPath(args[0]);
        int count = 100_000, seed = 1, width = 1280;
        var replace = args.Contains("--replace");
        args = [.. args.Where(arg => arg != "--replace")];
        for (var i = 1; i + 1 < args.Length; i += 2)
        {
            var value = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
            switch (args[i])
            {
                case "--count": count = value; break;
                case "--seed": seed = value; break;
                case "--width": width = value; break;
                default:
                    Console.Error.WriteLine($"Unknown option {args[i]}.");
                    return 2;
            }
        }

        if (count < 1 || width is < 320 or > 8000)
        {
            Console.Error.WriteLine("The count must be at least 1 and the width between 320 and 8000.");
            return 2;
        }

        // Never into a folder that holds anything else: only an empty one, or a library made here before.
        Directory.CreateDirectory(folder);
        var marker = Path.Combine(folder, MarkerFileName);
        if (!File.Exists(marker) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Console.Error.WriteLine($"{folder} is not empty and is not a NeonSift test library. Choose an empty folder.");
            return 1;
        }

        // Said before anything is written. A picture of this kind takes about a tenth of a
        // byte per pixel as a JPEG; the estimate is generous.
        var height = width * 3 / 4;
        var estimate = (long)count * width * height / 6;
        var free = new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace;
        Console.WriteLine($"{count:N0} photos of {width} x {height} into {folder}: up to about {estimate / 1e9:F1} GB; {free / 1e9:F1} GB is free there.");
        if (estimate > free - 2_000_000_000L)
        {
            Console.Error.WriteLine("That does not leave 2 GB free. Choose a smaller width or count, or another drive.");
            return 1;
        }

        File.WriteAllText(marker, string.Create(CultureInfo.InvariantCulture, $$"""{ "count": {{count}}, "seed": {{seed}}, "width": {{width}} }"""));

        using var codec = new WicImageCodec();
        var watch = Stopwatch.StartNew();
        long written = 0, bytes = 0;
        var done = 0;
        Parallel.For(
            0,
            count,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) },
            () => new byte[width * height * 3],
            (index, _, pixels) =>
            {
                var size = Write(codec, folder, index, seed, width, height, pixels, replace);
                if (size >= 0)
                {
                    Interlocked.Increment(ref written);
                    Interlocked.Add(ref bytes, size);
                }

                var now = Interlocked.Increment(ref done);
                if (now % 5000 == 0)
                {
                    Console.WriteLine($"  {now:N0} of {count:N0} ({watch.Elapsed.TotalSeconds:F0} s)");
                }

                return pixels;
            },
            _ => { });

        Console.WriteLine($"Done in {watch.Elapsed.TotalSeconds:F0} s: {written:N0} files written, {count - written:N0} already there and left as they were, {bytes / 1e9:F2} GB written.");
        return 0;
    }

    /// <summary>Writes photo number <paramref name="index"/>, unless it is there already. Returns its size, or -1.</summary>
    private static long Write(WicImageCodec codec, string folder, int index, int seed, int width, int height, byte[] pixels, bool replace)
    {
        // Everything about a photo comes from its own number, so any part of a library can be made again.
        var random = new Random(Seed(seed, index));
        var taken = new DateTime(2012, 1, 1).AddMinutes(random.NextInt64(0, 15L * 365 * 24 * 60));
        var outing = s_outings[(int)((uint)Seed(seed, (taken.Year * 12) + taken.Month) % (uint)s_outings.Length)];
        var directory = Path.Combine(folder, taken.ToString("yyyy", CultureInfo.InvariantCulture), $"{taken:yyyy-MM} {outing}");
        var kind = index % 1000;

        // A few of every thousand are not ordinary JPEGs: PNGs, an exact copy of the photo
        // before (the same content twice), a file cut short and an empty one. The damaged
        // ones are there to be failed by name without stopping a run.
        var name = kind switch
        {
            < 20 => $"Screenshot_{index:D6}.png",
            997 => $"IMG_{index - 1:D6} (copy).jpg",
            998 => $"IMG_{index:D6}_cut_short.jpg",
            999 => $"IMG_{index:D6}_empty.jpg",
            _ => $"IMG_{index:D6}.jpg",
        };
        var path = Path.Combine(directory, name);
        var exists = File.Exists(path);
        if (exists && !replace)
        {
            return -1;
        }

        Directory.CreateDirectory(directory);
        if (kind == 999)
        {
            if (!exists)
            {
                File.WriteAllBytes(path, []);
            }

            return exists ? -1 : 0;
        }

        if (kind == 997)
        {
            // The photo before, drawn again from its own number: the same bytes in another folder.
            random = new Random(Seed(seed, index - 1));
            taken = new DateTime(2012, 1, 1).AddMinutes(random.NextInt64(0, 15L * 365 * 24 * 60));
        }

        // Some are held upright (portrait), as a phone's are.
        var portrait = random.Next(5) == 0;
        var (w, h) = portrait ? (height, width) : (width, height);
        Draw(random, pixels, w, h);
        var image = new PixelBuffer(w, h, pixels.Length == w * h * 3 ? pixels : pixels[..(w * h * 3)]);

        byte[] file;
        if (kind < 20)
        {
            file = codec.Encode(image, int.MaxValue, s_png);
        }
        else
        {
            var camera = s_cameras[random.Next(s_cameras.Length)];
            file = InsertExif(codec.EncodeJpeg(image, int.MaxValue), Exif(camera.Make, camera.Model, taken));
            if (kind == 998)
            {
                file = file[..(file.Length / 3)];
            }
        }

        if (exists && file.AsSpan().SequenceEqual(File.ReadAllBytes(path)))
        {
            return -1;
        }

        File.WriteAllBytes(path, file);
        return file.Length;
    }

    /// <summary>The same number for the same two numbers on every run and machine (<see cref="HashCode"/> is not).</summary>
    private static int Seed(int seed, int index) => unchecked((int)(((uint)seed * 2654435761u) ^ ((uint)index * 2246822519u) ^ ((uint)index >> 15)));

    /// <summary>A sky that fades from one colour to another, a sun, and three ridges in front of each other.</summary>
    private static void Draw(Random random, byte[] pixels, int width, int height)
    {
        var top = Hue(random.NextDouble(), 0.55 + (random.NextDouble() * 0.35), 0.55 + (random.NextDouble() * 0.4));
        var low = Hue(random.NextDouble(), 0.35 + (random.NextDouble() * 0.4), 0.75 + (random.NextDouble() * 0.25));
        var ground = Hue(random.NextDouble(), 0.3 + (random.NextDouble() * 0.4), 0.25 + (random.NextDouble() * 0.3));
        double sunX = random.NextDouble() * width, sunY = (0.08 + (random.NextDouble() * 0.3)) * height;
        var sunRadius = (0.04 + (random.NextDouble() * 0.06)) * Math.Min(width, height);
        var night = random.Next(6) == 0;
        if (night)
        {
            top = Scale(top, 0.25);
            low = Scale(low, 0.4);
        }

        // Each ridge is a sum of three waves of its own; where it stands at every column is worked out once.
        const int Ridges = 3;
        var crest = new int[Ridges][];
        for (var r = 0; r < Ridges; r++)
        {
            var baseline = (0.45 + (r * 0.14) + (random.NextDouble() * 0.06)) * height;
            var rough = (0.05 + (random.NextDouble() * 0.09)) * height;
            double f1 = 1 + (random.NextDouble() * 3), f2 = 4 + (random.NextDouble() * 6), f3 = 11 + (random.NextDouble() * 14);
            double p1 = random.NextDouble() * 7, p2 = random.NextDouble() * 7, p3 = random.NextDouble() * 7;
            crest[r] = new int[width];
            for (var x = 0; x < width; x++)
            {
                var t = x / (double)width * Math.Tau;
                crest[r][x] = (int)(baseline - (rough * (Math.Sin((t * f1) + p1) + (0.5 * Math.Sin((t * f2) + p2)) + (0.2 * Math.Sin((t * f3) + p3)))));
            }
        }

        for (var y = 0; y < height; y++)
        {
            var fade = y / (double)height;
            var sky = Mix(top, low, Math.Min(1, fade * 1.6));
            for (var x = 0; x < width; x++)
            {
                var colour = sky;
                double dx = x - sunX, dy = y - sunY;
                if ((dx * dx) + (dy * dy) < sunRadius * sunRadius)
                {
                    colour = night ? ((byte)235, (byte)235, (byte)225) : ((byte)215, (byte)240, (byte)255);
                }

                for (var r = 0; r < Ridges; r++)
                {
                    if (y >= crest[r][x])
                    {
                        colour = Scale(ground, 1.0 - (r * 0.3));
                    }
                }

                var i = ((y * width) + x) * 3;
                (pixels[i], pixels[i + 1], pixels[i + 2]) = colour;
            }
        }
    }

    private static (byte B, byte G, byte R) Mix((byte B, byte G, byte R) a, (byte B, byte G, byte R) b, double t) =>
        ((byte)(a.B + ((b.B - a.B) * t)), (byte)(a.G + ((b.G - a.G) * t)), (byte)(a.R + ((b.R - a.R) * t)));

    private static (byte B, byte G, byte R) Scale((byte B, byte G, byte R) c, double by) =>
        ((byte)(c.B * by), (byte)(c.G * by), (byte)(c.R * by));

    /// <summary>A colour from hue, saturation and brightness, each 0 to 1.</summary>
    private static (byte B, byte G, byte R) Hue(double hue, double saturation, double value)
    {
        var sector = hue * 6;
        var c = value * saturation;
        var x = c * (1 - Math.Abs((sector % 2) - 1));
        var (r, g, b) = (int)sector switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        var m = value - c;
        return ((byte)((b + m) * 255), (byte)((g + m) * 255), (byte)((r + m) * 255));
    }

    /// <summary>Puts an EXIF block (a TIFF structure) into a JPEG as its first APP1 segment.</summary>
    private static byte[] InsertExif(byte[] jpeg, byte[] tiff)
    {
        var segment = new byte[4 + 6 + tiff.Length];
        segment[0] = 0xFF;
        segment[1] = 0xE1;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)(2 + 6 + tiff.Length));
        "Exif\0\0"u8.CopyTo(segment.AsSpan(4));
        tiff.CopyTo(segment.AsSpan(10));
        return [.. jpeg.AsSpan(0, 2), .. segment, .. jpeg.AsSpan(2)];
    }

    /// <summary>
    /// A small little-endian EXIF block: maker and model in the first directory, and the
    /// time the photo was taken in the EXIF directory it points to.
    /// </summary>
    private static byte[] Exif(string make, string model, DateTime taken)
    {
        var makeBytes = Encoding.ASCII.GetBytes(make + "\0");
        var modelBytes = Encoding.ASCII.GetBytes(model + "\0");
        var takenBytes = Encoding.ASCII.GetBytes(taken.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture) + "\0");

        // Header (8), first directory (2 + 3 entries of 12 + 4), then the strings, then the
        // EXIF directory (2 + 1 entry + 4) and its string.
        const int FirstDirectory = 8;
        var makeAt = FirstDirectory + 2 + (3 * 12) + 4;
        var modelAt = makeAt + makeBytes.Length;
        var exifDirectory = modelAt + modelBytes.Length;
        var takenAt = exifDirectory + 2 + 12 + 4;
        var tiff = new byte[takenAt + takenBytes.Length];
        var span = tiff.AsSpan();

        "II"u8.CopyTo(span);
        BinaryPrimitives.WriteUInt16LittleEndian(span[2..], 42);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], FirstDirectory);

        BinaryPrimitives.WriteUInt16LittleEndian(span[FirstDirectory..], 3);
        Text(span, FirstDirectory + 2, 0x010F, makeBytes, makeAt);                         // Make
        Text(span, FirstDirectory + 14, 0x0110, modelBytes, modelAt);                      // Model
        Entry(span[(FirstDirectory + 26)..], 0x8769, 4, 1, exifDirectory);                 // where the EXIF directory is

        BinaryPrimitives.WriteUInt16LittleEndian(span[exifDirectory..], 1);
        Text(span, exifDirectory + 2, 0x9003, takenBytes, takenAt);                        // DateTimeOriginal
        return tiff;

        // Text of four bytes or fewer (a short model name) sits in the entry itself; longer
        // text sits at the place the entry names.
        static void Text(Span<byte> tiff, int entry, ushort tag, byte[] text, int at)
        {
            Entry(tiff[entry..], tag, 2, text.Length, text.Length <= 4 ? 0 : at);
            text.CopyTo(text.Length <= 4 ? tiff[(entry + 8)..] : tiff[at..]);
        }

        static void Entry(Span<byte> at, ushort tag, ushort type, int count, int value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(at, tag);
            BinaryPrimitives.WriteUInt16LittleEndian(at[2..], type);
            BinaryPrimitives.WriteUInt32LittleEndian(at[4..], (uint)count);
            BinaryPrimitives.WriteUInt32LittleEndian(at[8..], (uint)value);
        }
    }
}
