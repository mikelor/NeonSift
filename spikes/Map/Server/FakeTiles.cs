using System.Buffers.Binary;
using System.IO.Compression;

namespace MapSpike.Server;

/// <summary>Plain colored squares with a border, for measuring: a flight over the world must not be paid for by OpenStreetMap.</summary>
internal static class FakeTiles
{
    private static readonly uint[] s_crc = [.. Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }

        return c;
    })];

    public static byte[] Make(TileKey key)
    {
        const int size = 256;
        var shade = (key.X + key.Y) % 2 * 14;
        var noise = new Random(HashCode.Combine(7, key.Zoom, key.X, key.Y));
        var rows = new byte[(size * 3 + 1) * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var at = y * (size * 3 + 1) + 1 + x * 3;
                var edge = x == 0 || y == 0 || (x * 7 + y * 3 + key.X * 31) % 61 == 0;     // streets, as far as a decoder knows
                var grain = noise.Next(4);
                rows[at] = (byte)(edge ? 150 : 212 + shade + grain);
                rows[at + 1] = (byte)(edge ? 150 : 222 + shade + grain);
                rows[at + 2] = (byte)(edge ? 160 : 205 + shade + grain);
            }
        }

        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zip.Write(rows);
        }

        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(file, "IHDR"u8, [0, 0, 1, 0, 0, 0, 1, 0, 8, 2, 0, 0, 0]);
        Chunk(file, "IDAT"u8, packed.ToArray());
        Chunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static void Chunk(Stream file, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        Span<byte> four = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(four, data.Length);
        file.Write(four);
        file.Write(name);
        file.Write(data);
        var crc = 0xFFFFFFFF;
        foreach (var b in name)
        {
            crc = s_crc[(crc ^ b) & 255] ^ (crc >> 8);
        }

        foreach (var b in data)
        {
            crc = s_crc[(crc ^ b) & 255] ^ (crc >> 8);
        }

        BinaryPrimitives.WriteUInt32BigEndian(four, ~crc);
        file.Write(four);
    }
}
