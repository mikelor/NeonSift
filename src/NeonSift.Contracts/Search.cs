namespace NeonSift.Contracts;

/// <summary>
/// A search over the photos that are ready to search. Exactly one of <paramref name="Text"/>
/// and <paramref name="SimilarToAssetId"/> says what to look for; the rest narrow it down.
/// </summary>
/// <param name="Text">Words describing the picture, for example <c>dog on a beach</c>.</param>
/// <param name="SimilarToAssetId">A photo to find look-alikes of. The photo itself is not among the hits.</param>
/// <param name="TopK">The most hits to return. The engine caps it at 500.</param>
/// <param name="MinScore">
/// Hits scoring below this are left out. Null means the model's own threshold for a text
/// search and no threshold for a look-alike search, where every photo is some distance away.
/// </param>
/// <param name="VolumeId">As in <see cref="PhotoFilter"/>, for clients older than <paramref name="Filter"/>. Not read when that is given.</param>
/// <param name="CapturedFrom">The same, for the first day.</param>
/// <param name="CapturedTo">The same, for the last day.</param>
/// <param name="Filter">Which photos to search, with the same meaning as when browsing.</param>
/// <param name="UpToDate">
/// Wait until every photo that can be searched now is looked through. Otherwise a search of a large library answers
/// from what was last read of it, a moment ago: right while somebody types, and not when they ask for what is new.
/// </param>
public sealed record SearchRequest(
    string? Text = null,
    long? SimilarToAssetId = null,
    int TopK = 60,
    float? MinScore = null,
    Guid? VolumeId = null,
    DateOnly? CapturedFrom = null,
    DateOnly? CapturedTo = null,
    PhotoFilter? Filter = null,
    bool UpToDate = false);

/// <summary>One photo a search found.</summary>
/// <param name="Asset">The photo, as the grid lists it.</param>
/// <param name="Score">Cosine similarity to the query, higher is closer. Only comparable within one model and one kind of query. Zero for a photo only a name found.</param>
/// <param name="ByName">Whether a name found it: its file's, folder's, camera's or lens's, or that of a tag on it or an album it is in.</param>
public sealed record SearchHit(AssetInfo Asset, float Score, bool ByName = false);

/// <summary>What a search found, best first.</summary>
/// <param name="Hits">At most <see cref="SearchRequest.TopK"/> photos.</param>
/// <param name="Searched">How many photos were ready to search, before any filter.</param>
/// <param name="ElapsedMs">Time the engine spent, including turning text into a vector.</param>
/// <param name="Model">The model whose vectors were compared, with its version.</param>
/// <param name="Names">The tags and albums whose whole name is what was typed. Their photos come first, newest first.</param>
/// <param name="Named">How many of the hits a name found (<see cref="SearchHit.ByName"/>).</param>
/// <param name="NotDescribed">Why the pictures themselves were not searched, when only names could answer; null when they were.</param>
/// <param name="ByPlace">As <see cref="AssetPage.ByPlace"/>.</param>
/// <param name="IsBehind">
/// Whether the catalog was written to after the photos searched were read from it, so that <paramref name="Searched"/>
/// may be fewer than there are. Not set, photos it lacks are ones that cannot be searched at all.
/// </param>
public sealed record SearchResponse(
    IReadOnlyList<SearchHit> Hits, long Searched, double ElapsedMs, string Model,
    IReadOnlyList<SearchName>? Names = null, int Named = 0, string? NotDescribed = null, bool ByPlace = false,
    bool IsBehind = false);

/// <summary>A tag or an album that a search's words are the name of.</summary>
/// <param name="Kind"><see cref="Tag"/> or <see cref="Album"/>.</param>
/// <param name="Name">Its name, as it is kept.</param>
/// <param name="Id">Its <see cref="TagInfo.TagId"/> or <see cref="AlbumInfo.AlbumId"/>.</param>
public sealed record SearchName(string Kind, string Name, long Id)
{
    public const string Tag = "tag";
    public const string Album = "album";
}
