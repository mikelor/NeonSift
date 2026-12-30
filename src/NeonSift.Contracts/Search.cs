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
public sealed record SearchRequest(
    string? Text = null,
    long? SimilarToAssetId = null,
    int TopK = 60,
    float? MinScore = null,
    Guid? VolumeId = null,
    DateOnly? CapturedFrom = null,
    DateOnly? CapturedTo = null,
    PhotoFilter? Filter = null);

/// <summary>One photo a search found.</summary>
/// <param name="Asset">The photo, as the grid lists it.</param>
/// <param name="Score">Cosine similarity to the query, higher is closer. Only comparable within one model and one kind of query.</param>
public sealed record SearchHit(AssetInfo Asset, float Score);

/// <summary>What a search found, best first.</summary>
/// <param name="Hits">At most <see cref="SearchRequest.TopK"/> photos.</param>
/// <param name="Searched">How many photos were ready to search, before any filter.</param>
/// <param name="ElapsedMs">Time the engine spent, including turning text into a vector.</param>
/// <param name="Model">The model whose vectors were compared, with its version.</param>
public sealed record SearchResponse(IReadOnlyList<SearchHit> Hits, long Searched, double ElapsedMs, string Model);
