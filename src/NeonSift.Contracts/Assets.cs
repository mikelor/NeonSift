namespace NeonSift.Contracts;

/// <summary>A photo in the catalog.</summary>
/// <param name="AssetId">Identifier; stable when the file is moved or renamed.</param>
/// <param name="VolumeId">The volume that holds the file.</param>
/// <param name="FileName">The file's name without its folder.</param>
/// <param name="MediaType">For example <c>jpeg</c>, <c>heif</c> or <c>raw:cr3</c>.</param>
/// <param name="ThumbnailKey">Grid-size thumbnail: <c>GET /api/v1/thumbs/{key}</c>. Null until the photo is browsable.</param>
/// <param name="PreviewKey">Screen-size preview, fetched the same way. Null until the photo is browsable.</param>
/// <param name="IsVolumeOnline">Whether the volume is mounted right now. An offline photo keeps its thumbnail and metadata.</param>
/// <param name="IsMissing">The volume is there but the file is not. Never set because a volume is offline.</param>
/// <param name="CapturedAt">When the photo was taken, as the camera's clock showed it (local time where the camera was set).</param>
/// <param name="CapturedAtOffsetMinutes">
/// The camera's offset from UTC when the file records one; subtract it from
/// <paramref name="CapturedAt"/> for UTC. Null means the time zone is unknown.
/// </param>
/// <param name="Width">Pixels across, as displayed (after rotation).</param>
/// <param name="Height">Pixels down, as displayed.</param>
/// <param name="FailureReason">Why the photo could not be processed, for example <c>thumbnail: codec not installed</c>.</param>
/// <param name="IsSearchable">
/// The photo has been embedded, so it can be found by a search and other photos can be
/// compared with it. False from an engine older than this field, which hides "find similar"
/// there and nothing else.
/// </param>
/// <param name="Paired">
/// The other files of this photo: the RAW a camera wrote beside this JPEG or HEIF, in the same
/// folder under the same name. They are not listed as photos of their own. Null when there are
/// none, and from an engine older than pairs.
/// </param>
public sealed record AssetInfo(
    long AssetId,
    Guid VolumeId,
    string FileName,
    string MediaType,
    string? ThumbnailKey,
    string? PreviewKey,
    bool IsVolumeOnline,
    bool IsMissing,
    DateTime? CapturedAt,
    int? CapturedAtOffsetMinutes,
    int? Width,
    int? Height,
    string? CameraMake,
    string? CameraModel,
    string? LensModel,
    double? Latitude,
    double? Longitude,
    string? FailureReason,
    bool IsSearchable = false,
    IReadOnlyList<PairedFile>? Paired = null);

/// <summary>A file that belongs to a photo and is not the one shown for it.</summary>
/// <param name="AssetId">The file's own identifier, as for a photo: its details are <c>GET /assets/{id}</c>.</param>
/// <param name="FileName">The file's name without its folder; the folder is the photo's.</param>
/// <param name="MediaType">For example <c>raw:cr3</c>.</param>
/// <param name="FileSizeBytes">Size of the file.</param>
/// <param name="IsMissing">The volume is there but the file is not.</param>
public sealed record PairedFile(long AssetId, string FileName, string MediaType, long FileSizeBytes, bool IsMissing);

/// <summary>One photo with what the inspector shows beside it.</summary>
/// <param name="Asset">The photo as the grid lists it.</param>
/// <param name="VolumeLabel">The label of the volume that holds the file.</param>
/// <param name="Folder">The file's folder relative to the volume, for example <c>2024\Trip</c>; empty for the volume's top level.</param>
/// <param name="FileSizeBytes">Size of the original file.</param>
/// <param name="Tags">The tags on the photo, by name. Null from an engine older than tags.</param>
public sealed record AssetDetail(AssetInfo Asset, string VolumeLabel, string Folder, long FileSizeBytes, IReadOnlyList<TagInfo>? Tags = null);

/// <summary>One page of the catalog, newest first.</summary>
/// <param name="Items">The photos on this page.</param>
/// <param name="Total">Photos in the whole catalog, or those the filter lets through when there is one.</param>
/// <param name="Skip">How many photos precede this page.</param>
/// <param name="ByPlace">Whether the filter had an area or a group and the engine went by it. False from an engine older than those, which then answers with photos from everywhere.</param>
public sealed record AssetPage(IReadOnlyList<AssetInfo> Items, long Total, int Skip, bool ByPlace = false);

/// <summary>
/// The identifiers of a stretch of the same list <see cref="AssetPage"/> is a page of, and
/// nothing else about the photos: what a selection made from one place to another holds.
/// </summary>
/// <param name="Ids">The photos' identifiers, in the list's order.</param>
/// <param name="Total">Photos in the whole list.</param>
/// <param name="Skip">How many photos precede the stretch.</param>
/// <param name="Revision">
/// Stands for the list as it was when this was read: which photos are in it and in what order.
/// A stretch too long for one answer is asked for in several, each reading the list anew; when
/// two of them carry different revisions the list changed in between, and what they hold does
/// not fit together.
/// </param>
/// <param name="NotListed">
/// When the stretch was asked for from one photo to another: those of the two the list does
/// not hold (any more). The answer then has no identifiers.
/// </param>
/// <param name="ByPlace">As <see cref="AssetPage.ByPlace"/>.</param>
public sealed record AssetIdPage(IReadOnlyList<long> Ids, long Total, int Skip, string Revision = "", IReadOnlyList<long>? NotListed = null, bool ByPlace = false)
{
    /// <summary>The most identifiers one answer holds. The engine gives no more, whatever is asked for.</summary>
    public const int MaxIds = 50_000;
}

/// <summary>Photos asked for by their identifiers, in the order asked. One the library does not hold is left out.</summary>
public sealed record AssetBatch(IReadOnlyList<AssetInfo> Assets)
{
    /// <summary>The most photos one answer holds. The engine gives no more, whatever is asked for.</summary>
    public const int MaxIds = 200;
}
