namespace NeonSift.Contracts;

/// <summary>The shape of the keys the engine hands out for thumbnails.</summary>
public static class ThumbnailKeys
{
    private const int HexLength = 32;

    /// <summary>
    /// True for exactly <c>{32 lower-case hex digits}_{grid|preview}</c>. Anything that
    /// forwards a key to the engine checks it with this first, so nothing else from a request
    /// ever becomes part of an address.
    /// </summary>
    public static bool IsWellFormed(ReadOnlySpan<char> key)
    {
        if (key.Length <= HexLength + 1 || key[HexLength] != '_' || key[(HexLength + 1)..] is not ("grid" or "preview"))
        {
            return false;
        }

        foreach (var c in key[..HexLength])
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }
}
