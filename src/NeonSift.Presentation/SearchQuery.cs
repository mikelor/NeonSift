using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>The photo others are compared with.</summary>
/// <param name="AssetId">Which one. This is all a search needs, and all its address holds.</param>
/// <param name="FileName">To say which one it is; null until the engine has been asked.</param>
/// <param name="ThumbnailKey">To show it.</param>
public sealed record LikePhoto(long AssetId, string? FileName = null, string? ThumbnailKey = null)
{
    public static LikePhoto Of(AssetInfo photo) => new(photo.AssetId, photo.FileName, photo.ThumbnailKey);
}

/// <summary>
/// What the person is looking at, as the search bar holds it: everything, words, or a photo to
/// find look-alikes of (never both), and the filters that narrow any of the three.
/// </summary>
/// <param name="Text">The words as typed.</param>
/// <param name="SimilarTo">The photo being compared against.</param>
/// <param name="Filter">What narrows it, as chosen; <see cref="Narrowed"/> is what the engine is asked.</param>
public sealed record SearchQuery(string Text = "", LikePhoto? SimilarTo = null, PhotoFilter? Filter = null)
{
    /// <summary>How many photos a search asks for: about six screens of the grid, which is as far as a ranked list stays useful.</summary>
    public const int TopK = 120;

    public static SearchQuery None { get; } = new();

    public PhotoFilter Filter { get; init; } = Filter ?? PhotoFilter.None;

    /// <summary>True when there is something to search for. Filters alone are not a search.</summary>
    public bool IsActive => SimilarTo is not null || !string.IsNullOrWhiteSpace(Text);

    public bool HasFilters => Filter != PhotoFilter.None;

    /// <summary>The filters, with a date range typed backwards read the way it was meant.</summary>
    public PhotoFilter Narrowed =>
        Filter.CapturedFrom > Filter.CapturedTo ? Filter with { CapturedFrom = Filter.CapturedTo, CapturedTo = Filter.CapturedFrom } : Filter;

    public SearchRequest ToRequest()
    {
        var filter = HasFilters ? Narrowed : null;
        return SimilarTo is { } photo
            ? new SearchRequest(SimilarToAssetId: photo.AssetId, TopK: TopK, Filter: filter)
            : new SearchRequest(Text.Trim(), TopK: TopK, Filter: filter);
    }

    /// <summary>
    /// Whether another query shows the same photos: the same words or photo, within the same
    /// filters. The name of a photo being compared with does not count; it arrives later.
    /// </summary>
    public bool IsSameAs(SearchQuery other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return SimilarTo?.AssetId == other.SimilarTo?.AssetId
            && (SimilarTo is not null || string.Equals(Text.Trim(), other.Text.Trim(), StringComparison.Ordinal))
            && Narrowed == other.Narrowed;
    }

    /// <summary>What is being searched for, in words, for headings and messages.</summary>
    public string Describe() => SimilarTo is { } photo
        ? photo.FileName is { } name ? $"photos like {name}" : "photos like this one"
        : $"“{Text.Trim()}”";
}

/// <summary>A search or its filters changed.</summary>
/// <param name="Query">What it is now.</param>
/// <param name="Typing">
/// Sent because typing paused, so more may follow. The searches of one stretch of typing are
/// one step for Back; false ends the stretch, even when the query is the same.
/// </param>
/// <param name="Again">
/// The person pressed Enter. When the query is the one on screen, a search is run anew: what
/// a search found does not change with the library, so this is how it is brought up to date.
/// </param>
public sealed record SearchChange(SearchQuery Query, bool Typing = false, bool Again = false)
{
    /// <summary>
    /// Whether to ask the engine again although the query is the one on screen. Only for a
    /// search: photos listed without one follow the library by themselves.
    /// </summary>
    public bool Reruns => Again && Query.IsActive;
}
