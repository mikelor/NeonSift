using NeonSift.Contracts;

namespace NeonSift.UI.Services;

/// <summary>
/// What the person is searching for, as the search bar holds it: words, or a photo to find
/// look-alikes of (never both), and what narrows either down.
/// </summary>
/// <param name="Text">The words as typed.</param>
/// <param name="SimilarTo">The photo being compared against.</param>
/// <param name="VolumeId">Only photos on this volume.</param>
/// <param name="From">Only photos taken on or after this day.</param>
/// <param name="To">Only photos taken on or before this day.</param>
public sealed record SearchQuery(
    string Text = "", AssetInfo? SimilarTo = null, Guid? VolumeId = null, DateOnly? From = null, DateOnly? To = null)
{
    /// <summary>How many photos a search asks for: about six screens of the grid, which is as far as a ranked list stays useful.</summary>
    public const int TopK = 120;

    public static SearchQuery None { get; } = new();

    /// <summary>True when there is something to search for. Filters alone are not a search.</summary>
    public bool IsActive => SimilarTo is not null || !string.IsNullOrWhiteSpace(Text);

    public bool HasFilters => VolumeId is not null || From is not null || To is not null;

    /// <summary>A date range typed backwards is read the way it was meant.</summary>
    public SearchRequest ToRequest()
    {
        var (from, to) = From > To ? (To, From) : (From, To);
        return SimilarTo is { } photo
            ? new SearchRequest(SimilarToAssetId: photo.AssetId, TopK: TopK, VolumeId: VolumeId, CapturedFrom: from, CapturedTo: to)
            : new SearchRequest(Text.Trim(), TopK: TopK, VolumeId: VolumeId, CapturedFrom: from, CapturedTo: to);
    }

    /// <summary>What is being searched for, in words, for headings and messages.</summary>
    public string Describe() => SimilarTo is { } photo ? $"photos like {photo.FileName}" : $"“{Text.Trim()}”";
}
