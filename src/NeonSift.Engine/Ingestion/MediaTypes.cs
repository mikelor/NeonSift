using System.Collections.Frozen;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// The one place that says which files NeonSift catalogs. The value is stored in
/// <c>Assets.MediaType</c> and later picks the decoder.
/// </summary>
internal static class MediaTypes
{
    private static readonly FrozenDictionary<string, string> s_byExtension = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "jpeg",
        [".jpeg"] = "jpeg",
        [".jpe"] = "jpeg",
        [".png"] = "png",
        [".tif"] = "tiff",
        [".tiff"] = "tiff",
        [".webp"] = "webp",
        [".heic"] = "heif",
        [".heif"] = "heif",
        [".hif"] = "heif",
        [".avif"] = "avif",
        [".dng"] = "raw:dng",
        [".cr2"] = "raw:cr2",
        [".cr3"] = "raw:cr3",
        [".nef"] = "raw:nef",
        [".arw"] = "raw:arw",
        [".rw2"] = "raw:rw2",
        [".orf"] = "raw:orf",
        [".raf"] = "raw:raf",
        [".pef"] = "raw:pef",
        [".srw"] = "raw:srw",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> s_bySpan =
        s_byExtension.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>The media type for a file name, or null when the file is not a supported photo.</summary>
    public static string? FromFileName(ReadOnlySpan<char> fileName) =>
        s_bySpan.TryGetValue(Path.GetExtension(fileName), out var mediaType) ? mediaType : null;
}
