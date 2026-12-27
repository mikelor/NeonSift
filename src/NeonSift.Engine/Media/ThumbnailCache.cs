using NeonSift.Engine.Data;

namespace NeonSift.Engine.Media;

/// <summary>
/// Thumbnails on disk, addressed by content hash and size:
/// <c>{data}/thumbs/{first two hex digits}/{hash}_{size}.jpg</c>. Because the name comes from
/// the content, duplicates and moved files share one file, the content behind a name never
/// changes, and no path has to be stored in the catalog.
/// </summary>
internal sealed class ThumbnailCache(CatalogOptions options)
{
    private const int HashLength = 16;
    private const int HexLength = HashLength * 2;

    public string Root { get; } = Path.Combine(options.DataDirectory, "thumbs");

    /// <summary>The public name of a thumbnail, as used in <c>/api/v1/thumbs/{key}</c>.</summary>
    public static string Key(ReadOnlySpan<byte> contentHash, ThumbnailSize size) =>
        $"{Convert.ToHexStringLower(contentHash)}_{size.Token()}";

    /// <summary>
    /// Accepts exactly what <see cref="Key"/> produces and nothing else: 32 lower-case hex
    /// digits, an underscore, a known size. A key that passes cannot name anything outside
    /// the cache, because no part of it is used as text in a path except the validated hex.
    /// </summary>
    public static bool TryParseKey(ReadOnlySpan<char> key, out byte[] contentHash, out ThumbnailSize size)
    {
        contentHash = [];
        size = default;

        if (key.Length <= HexLength + 1 || key[HexLength] != '_' || !ThumbnailSizes.TryParse(key[(HexLength + 1)..], out size))
        {
            return false;
        }

        var hex = key[..HexLength];
        foreach (var c in hex)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        contentHash = Convert.FromHexString(hex);
        return true;
    }

    public string PathFor(ReadOnlySpan<byte> contentHash, ThumbnailSize size)
    {
        if (contentHash.Length != HashLength)
        {
            throw new ArgumentException("A content hash is 16 bytes.", nameof(contentHash));
        }

        var hex = Convert.ToHexStringLower(contentHash);
        return Path.Combine(Root, hex[..2], $"{hex}_{size.Token()}.jpg");
    }

    /// <summary>True when every size is cached for this content.</summary>
    public bool Contains(ReadOnlySpan<byte> contentHash)
    {
        foreach (var size in ThumbnailSizes.All)
        {
            if (!File.Exists(PathFor(contentHash, size)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Writes a thumbnail so that readers only ever see a whole file: to a temporary name
    /// first, then renamed into place. A file that is already there is left alone: the name
    /// comes from the content, so it holds the same picture, and never replacing it means a
    /// reader can never catch the moment between the old file and the new.
    /// </summary>
    public void Store(ReadOnlySpan<byte> contentHash, ThumbnailSize size, ReadOnlySpan<byte> jpeg)
    {
        var path = PathFor(contentHash, size);
        if (File.Exists(path))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporary, jpeg);
            File.Move(temporary, path, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            File.Delete(temporary);

            // Another worker stored the same content first (two copies of one photo decoded
            // at the same moment). Its file is as good as ours.
            if (!File.Exists(path))
            {
                throw;
            }
        }
    }
}
