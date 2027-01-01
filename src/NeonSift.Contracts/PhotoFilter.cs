namespace NeonSift.Contracts;

/// <summary>
/// What narrows the library, the same for browsing and for a search. Every part that is set
/// must hold; where a part names several, one of them is enough. One with nothing set lets
/// every photo through.
/// </summary>
/// <param name="Volumes">Only photos on one of these volumes; empty for all.</param>
/// <param name="Folder">
/// Only photos in this folder or any folder below it, relative to the volume, for example
/// <c>2024\Trip</c>. It needs <paramref name="Volumes"/> to name exactly one: the same path can exist on two.
/// </param>
/// <param name="Cameras">Only photos taken with one of these cameras, named as <see cref="FilterChoices.Cameras"/> names them; empty for all.</param>
/// <param name="FileTypes">
/// Only files of one of these types, as <see cref="AssetInfo.MediaType"/> gives them; empty for
/// all. <see cref="AnyRaw"/> stands for every camera's RAW format.
/// </param>
/// <param name="CapturedFrom">Only photos taken on or after this day, by the camera's clock. Photos with no capture date are left out.</param>
/// <param name="CapturedTo">Only photos taken on or before this day. Photos with no capture date are left out.</param>
/// <param name="Album">Only photos in this album (<see cref="AlbumInfo.AlbumId"/>). An album there is not holds none.</param>
/// <param name="Tags">Only photos with one of these tags (<see cref="TagInfo.TagId"/>); empty for all. A tag there is not is on none.</param>
/// <param name="Area">
/// Only photos taken in this stretch of the world. Photos with no position are left out. An engine older than
/// areas answers with every photo; one that knows them says so (<see cref="AssetPage.ByPlace"/>).
/// </param>
/// <param name="Group">Only the photos of this group on the map (<see cref="MapGroup.Id"/>). The same is true of an older engine.</param>
public sealed record PhotoFilter(
    IReadOnlyList<Guid>? Volumes = null,
    string? Folder = null,
    IReadOnlyList<string>? Cameras = null,
    IReadOnlyList<string>? FileTypes = null,
    DateOnly? CapturedFrom = null,
    DateOnly? CapturedTo = null,
    long? Album = null,
    IReadOnlyList<long>? Tags = null,
    MapArea? Area = null,
    string? Group = null)
{
    /// <summary>The one of <see cref="FileTypes"/> that means a RAW file of any kind.</summary>
    public const string AnyRaw = "raw";

    /// <summary>The longest <see cref="Folder"/> the engine takes.</summary>
    public const int MaxFolderLength = 2000;

    /// <summary>The longest name of a camera or a file type the engine takes.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The most volumes, cameras or file types the engine takes in one filter.</summary>
    public const int MaxChoices = 100;

    /// <summary>The longest <see cref="Group"/> the engine takes.</summary>
    public const int MaxGroupLength = 200;

    /// <summary>Lets every photo through.</summary>
    public static PhotoFilter None { get; } = new();

    public IReadOnlyList<Guid> Volumes { get; init; } = Volumes ?? [];

    public IReadOnlyList<string> Cameras { get; init; } = Cameras ?? [];

    public IReadOnlyList<string> FileTypes { get; init; } = FileTypes ?? [];

    public IReadOnlyList<long> Tags { get; init; } = Tags ?? [];

    /// <summary>Whether where a photo was taken matters. A group of no more than spaces is none, as it is to the engine.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsByPlace => Area is not null || !string.IsNullOrWhiteSpace(Group);

    /// <summary>Equal when the same things are chosen in the same order. Records compare lists by reference, which is not what a filter is.</summary>
    public bool Equals(PhotoFilter? other) =>
        other is not null
        && Volumes.SequenceEqual(other.Volumes)
        && string.Equals(Folder, other.Folder, StringComparison.Ordinal)
        && Cameras.SequenceEqual(other.Cameras, StringComparer.Ordinal)
        && FileTypes.SequenceEqual(other.FileTypes, StringComparer.Ordinal)
        && CapturedFrom == other.CapturedFrom
        && CapturedTo == other.CapturedTo
        && Album == other.Album
        && Tags.SequenceEqual(other.Tags)
        && Area == other.Area
        && string.Equals(Group, other.Group, StringComparison.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var volume in Volumes)
        {
            hash.Add(volume);
        }

        hash.Add(Folder, StringComparer.Ordinal);
        foreach (var name in Cameras.Concat(FileTypes))
        {
            hash.Add(name, StringComparer.Ordinal);
        }

        hash.Add(CapturedFrom);
        hash.Add(CapturedTo);
        hash.Add(Album);
        foreach (var tag in Tags)
        {
            hash.Add(tag);
        }

        hash.Add(Area);
        hash.Add(Group, StringComparer.Ordinal);

        return hash.ToHashCode();
    }
}

/// <summary>What the library holds that a filter can ask for.</summary>
/// <param name="Cameras">Cameras the photos were taken with, by name.</param>
/// <param name="FileTypes">File types in the library, as <see cref="AssetInfo.MediaType"/> gives them.</param>
public sealed record FilterChoices(IReadOnlyList<string> Cameras, IReadOnlyList<string> FileTypes);
