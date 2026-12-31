namespace NeonSift.Contracts;

/// <summary>
/// The albums and tags of a library as a file a person keeps (F2.14): what they made, which
/// cannot be made again from the photos. It names each photo by where it was and what it
/// held, never by a number of the catalog, so it can be read into a catalog that was made
/// anew. It is JSON, written to be read by a person too; <c>docs/USER_GUIDE.md</c> says what
/// each part is.
/// </summary>
/// <param name="Format">Always <see cref="FormatName"/>: what tells this file from any other JSON.</param>
/// <param name="Version">The version of the format, <see cref="CurrentVersion"/> now. A newer one is refused, not guessed at.</param>
/// <param name="ExportedUtc">When it was written.</param>
/// <param name="Volumes">The drives the photos were on.</param>
/// <param name="Photos">Every photo that is in an album or has a tag.</param>
/// <param name="Albums">Every album, also one with no photos.</param>
/// <param name="Tags">Every tag.</param>
public sealed record KeepFile(
    string Format,
    int Version,
    DateTimeOffset ExportedUtc,
    IReadOnlyList<KeptVolume> Volumes,
    IReadOnlyList<KeptPhoto> Photos,
    IReadOnlyList<KeptAlbum> Albums,
    IReadOnlyList<KeptTag> Tags)
{
    public const string FormatName = "neonsift-albums-and-tags";

    public const int CurrentVersion = 1;

    /// <summary>The most photos one file names.</summary>
    public const int MaxPhotos = 200_000;

    /// <summary>The most albums, and the most tags, one file names.</summary>
    public const int MaxNames = 10_000;
}

/// <summary>A drive photos were on, with what tells it from another when the catalog is new and its own id for the drive is gone.</summary>
/// <param name="Volume">The number <see cref="KeptPhoto.Volume"/> refers to, within this file only.</param>
/// <param name="Label">The drive's name, as Windows shows it.</param>
/// <param name="Serial">The file system's serial number.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="GuidPath">Its volume path on the machine that wrote the file (<c>\\?\Volume{...}\</c>).</param>
/// <param name="Id">The catalog's id for it when the file was written.</param>
public sealed record KeptVolume(int Volume, string Label, long? Serial = null, long? SizeBytes = null, string? GuidPath = null, Guid? Id = null);

/// <summary>A photo in an album or with a tag: where it was, and what it held.</summary>
/// <param name="Photo">The number albums and tags refer to it by, within this file only.</param>
/// <param name="Volume">The drive it was on (<see cref="KeptVolume.Volume"/>).</param>
/// <param name="Path">Its path on that drive, from the drive's root.</param>
/// <param name="Hash">The hash of its content, 32 hexadecimal digits; null when it was never read.</param>
public sealed record KeptPhoto(long Photo, int Volume, string Path, string? Hash = null);

/// <summary>An album and the photos in it (<see cref="KeptPhoto.Photo"/>).</summary>
public sealed record KeptAlbum(string Name, DateTimeOffset CreatedUtc, IReadOnlyList<long> Photos);

/// <summary>A tag and the photos it is on (<see cref="KeptPhoto.Photo"/>).</summary>
public sealed record KeptTag(string Name, IReadOnlyList<long> Photos);

/// <summary>What reading a file of albums and tags did. Reading the same file again adds nothing: <see cref="Added"/> is then 0.</summary>
/// <param name="AlbumsMade">Albums there were none of that name for.</param>
/// <param name="AlbumsThere">Albums of the file whose name the library had already; their photos were added to those.</param>
/// <param name="TagsMade">Tags there were none of that name for.</param>
/// <param name="TagsThere">Tags of the file the library had already.</param>
/// <param name="Photos">The photos the file's albums and tags name.</param>
/// <param name="Found">Those that are in the library now.</param>
/// <param name="Waiting">
/// Those that are not, on a drive the library knows: kept, and put in their albums and under
/// their tags when a scan finds them (their folder is added, or their file is read).
/// </param>
/// <param name="NotFound">Those on a drive the library does not know and with no photo of the same content anywhere: left out.</param>
/// <param name="Added">How many times a photo was put in an album or given a tag that it was not in or did not have.</param>
/// <param name="WaitingNames">The first <see cref="MaxNamed"/> of <see cref="Waiting"/>, each as its drive and path.</param>
/// <param name="NotFoundNames">The first <see cref="MaxNamed"/> of <see cref="NotFound"/>, each as its drive and path.</param>
public sealed record KeepImportResult(
    int AlbumsMade, int AlbumsThere, int TagsMade, int TagsThere,
    int Photos, int Found, int Waiting, int NotFound, int Added,
    IReadOnlyList<string> WaitingNames, IReadOnlyList<string> NotFoundNames)
{
    /// <summary>The most photos named in each list.</summary>
    public const int MaxNamed = 200;
}
