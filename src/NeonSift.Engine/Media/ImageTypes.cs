namespace NeonSift.Engine.Media;

/// <summary>The thumbnail sizes NeonSift keeps. This is the one place that defines them.</summary>
internal enum ThumbnailSize
{
    /// <summary>For the browse grid.</summary>
    Grid,

    /// <summary>For looking at one photo; also what the embedding model is fed from.</summary>
    Preview,
}

internal static class ThumbnailSizes
{
    public static IReadOnlyList<ThumbnailSize> All { get; } = [ThumbnailSize.Grid, ThumbnailSize.Preview];

    /// <summary>The longest edge in pixels. Smaller originals are never enlarged.</summary>
    public static int LongEdge(this ThumbnailSize size) => size switch
    {
        ThumbnailSize.Grid => 384,
        ThumbnailSize.Preview => 1600,
        _ => throw new ArgumentOutOfRangeException(nameof(size)),
    };

    /// <summary>The name used in cache file names and thumbnail keys.</summary>
    public static string Token(this ThumbnailSize size) => size switch
    {
        ThumbnailSize.Grid => "grid",
        ThumbnailSize.Preview => "preview",
        _ => throw new ArgumentOutOfRangeException(nameof(size)),
    };

    public static bool TryParse(ReadOnlySpan<char> token, out ThumbnailSize size)
    {
        foreach (var candidate in All)
        {
            if (token.SequenceEqual(candidate.Token()))
            {
                size = candidate;
                return true;
            }
        }

        size = default;
        return false;
    }
}

/// <summary>Upright pixels, three bytes per pixel in blue-green-red order, rows packed with no padding.</summary>
internal sealed record PixelBuffer(int Width, int Height, byte[] Bgr)
{
    public int Stride => Width * 3;
}

/// <summary>What a file says about how it was taken. Every field may be absent; that is normal.</summary>
/// <param name="CapturedAt">What the camera's clock showed. Subtract <paramref name="OffsetMinutes"/>, when there is one, for UTC.</param>
/// <param name="OffsetMinutes">The camera's offset from UTC when the file records one.</param>
/// <param name="Orientation">The EXIF orientation value, 1 to 8, as stored in the file.</param>
internal sealed record ImageMetadata(
    DateTime? CapturedAt,
    int? OffsetMinutes,
    string? CameraMake,
    string? CameraModel,
    string? LensModel,
    int? Orientation,
    double? Latitude,
    double? Longitude)
{
    public static ImageMetadata None { get; } = new(null, null, null, null, null, null, null, null);
}

/// <summary>One decode of an original: pixels for thumbnails and, later, the embedding model.</summary>
/// <param name="Pixels">Upright and already reduced to the requested long edge.</param>
/// <param name="Width">Width of the original as displayed (after orientation).</param>
/// <param name="Height">Height of the original as displayed.</param>
internal sealed record DecodedImage(PixelBuffer Pixels, int Width, int Height, ImageMetadata Metadata);

internal enum ImageDecodeFailure
{
    /// <summary>Windows has no decoder for this format. Installing the codec extension fixes it.</summary>
    CodecNotInstalled,

    /// <summary>The file is damaged, truncated, or not an image at all.</summary>
    CannotDecode,
}

/// <summary>A file could not be turned into pixels. About that one file, never about the run.</summary>
internal sealed class ImageDecodeException(ImageDecodeFailure failure, string mediaType, Exception inner)
    : Exception($"{failure} ({mediaType}, 0x{inner.HResult:X8})", inner)
{
    public ImageDecodeFailure Failure { get; } = failure;

    public string MediaType { get; } = mediaType;
}

/// <summary>Decodes originals and encodes thumbnails. Calls are synchronous CPU work and safe from any thread.</summary>
internal interface IImageCodec
{
    /// <summary>The media types (as in <c>Assets.MediaType</c>) this machine can decode.</summary>
    IReadOnlySet<string> DecodableMediaTypes { get; }

    /// <summary>Reads metadata and decodes the image, upright, no larger than <paramref name="maxLongEdge"/>.</summary>
    /// <exception cref="ImageDecodeException">The file cannot be decoded.</exception>
    DecodedImage Decode(string path, string mediaType, int maxLongEdge);

    /// <summary>Encodes a JPEG no larger than <paramref name="maxLongEdge"/>. Never enlarges.</summary>
    byte[] EncodeJpeg(PixelBuffer image, int maxLongEdge);
}
