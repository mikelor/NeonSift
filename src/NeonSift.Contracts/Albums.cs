namespace NeonSift.Contracts;

/// <summary>An album: photos a person put together under a name. It holds no file; deleting it touches none.</summary>
/// <param name="AlbumId">Stable identifier.</param>
/// <param name="Name">Its name, which no other album has, whatever the case of its letters.</param>
/// <param name="Photos">
/// Photos of it that are in the library now. One whose file is nowhere to be found is
/// remembered and not counted; it is in the album again when its file is.
/// </param>
/// <param name="Cover">The newest of those photos, for a picture of the album; null for an empty one.</param>
/// <param name="CreatedUtc">When it was made.</param>
public sealed record AlbumInfo(long AlbumId, string Name, long Photos, AssetInfo? Cover, DateTimeOffset CreatedUtc)
{
    /// <summary>The longest name the engine takes.</summary>
    public const int MaxNameLength = 100;
}

/// <summary>The name for a new album, or a new name for one there is.</summary>
public sealed record AlbumNameRequest(string Name);

/// <summary>Photos to put in an album or take out of it.</summary>
/// <param name="AssetIds">The photos (<see cref="AssetInfo.AssetId"/>), at most <see cref="MaxPhotos"/>.</param>
public sealed record AlbumPhotosRequest(IReadOnlyList<long> AssetIds)
{
    /// <summary>The most photos one request names.</summary>
    public const int MaxPhotos = 50_000;
}

/// <summary>What putting photos in an album, or taking them out, did.</summary>
/// <param name="Changed">Photos put in that were not in it, or taken out that were.</param>
/// <param name="Unchanged">Photos that were in it already, or were not in it to take out. A photo named twice counts once here.</param>
/// <param name="NotFound">Photos the library does not hold (any more).</param>
/// <param name="Album">The album as it is now.</param>
public sealed record AlbumPhotosResult(int Changed, int Unchanged, int NotFound, AlbumInfo Album);
