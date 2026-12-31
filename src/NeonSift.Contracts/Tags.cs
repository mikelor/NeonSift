namespace NeonSift.Contracts;

/// <summary>A tag: a word of a person's own, put on photos. It is in no file; removing it touches none.</summary>
/// <param name="TagId">Stable identifier.</param>
/// <param name="Name">The word, which no other tag is, whatever the case of its letters.</param>
/// <param name="Photos">
/// Photos it is on that are in the library now; or, where the tags of some photos were asked
/// for, how many of those it is on.
/// </param>
public sealed record TagInfo(long TagId, string Name, long Photos)
{
    /// <summary>The longest name the engine takes.</summary>
    public const int MaxNameLength = 50;
}

/// <summary>A new name for a tag.</summary>
public sealed record TagNameRequest(string Name);

/// <summary>Photos to put a tag on, to take one off, or to ask the tags of.</summary>
/// <param name="AssetIds">The photos (<see cref="AssetInfo.AssetId"/>), at most <see cref="MaxPhotos"/>.</param>
/// <param name="Name">For putting a tag on: the tag, which is made if there is none of that name.</param>
public sealed record TagPhotosRequest(IReadOnlyList<long> AssetIds, string? Name = null)
{
    /// <summary>The most photos one request names.</summary>
    public const int MaxPhotos = 50_000;
}

/// <summary>What putting a tag on photos, or taking it off, did.</summary>
/// <param name="Changed">Photos it was put on that did not have it, or taken off that did.</param>
/// <param name="Unchanged">Photos that had it already, or did not have it to take off.</param>
/// <param name="NotFound">Photos the library does not hold (any more).</param>
/// <param name="Tag">The tag as it is now; null when it is on no photo any more, and so is gone.</param>
public sealed record TagPhotosResult(int Changed, int Unchanged, int NotFound, TagInfo? Tag);
