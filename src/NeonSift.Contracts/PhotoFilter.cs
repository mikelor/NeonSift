namespace NeonSift.Contracts;

/// <summary>
/// What narrows the library, the same for browsing and for a search. Every part that is set
/// must hold; one with nothing set lets every photo through.
/// </summary>
/// <param name="VolumeId">Only photos on this volume.</param>
/// <param name="Folder">
/// Only photos in this folder or any folder below it, relative to the volume, for example
/// <c>2024\Trip</c>. It needs <paramref name="VolumeId"/>: the same path can exist on two volumes.
/// </param>
/// <param name="Camera">Only photos taken with this camera, named as <see cref="FilterChoices.Cameras"/> names it.</param>
/// <param name="FileType">
/// Only files of this type, as <see cref="AssetInfo.MediaType"/> gives it. <see cref="AnyRaw"/>
/// stands for every camera's RAW format.
/// </param>
/// <param name="CapturedFrom">Only photos taken on or after this day, by the camera's clock. Photos with no capture date are left out.</param>
/// <param name="CapturedTo">Only photos taken on or before this day. Photos with no capture date are left out.</param>
public sealed record PhotoFilter(
    Guid? VolumeId = null,
    string? Folder = null,
    string? Camera = null,
    string? FileType = null,
    DateOnly? CapturedFrom = null,
    DateOnly? CapturedTo = null)
{
    /// <summary>The <see cref="FileType"/> that means a RAW file of any kind.</summary>
    public const string AnyRaw = "raw";

    /// <summary>Lets every photo through.</summary>
    public static PhotoFilter None { get; } = new();
}

/// <summary>What the library holds that a filter can ask for.</summary>
/// <param name="Cameras">Cameras the photos were taken with, by name.</param>
/// <param name="FileTypes">File types in the library, as <see cref="AssetInfo.MediaType"/> gives them.</param>
public sealed record FilterChoices(IReadOnlyList<string> Cameras, IReadOnlyList<string> FileTypes);
