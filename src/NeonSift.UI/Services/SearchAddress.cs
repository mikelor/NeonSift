using System.Globalization;
using System.Text;
using NeonSift.Contracts;

namespace NeonSift.UI.Services;

/// <summary>
/// A search and its filters as the query part of the Photos screen's address, so Back and a
/// bookmark return to them: <c>?q=dog&amp;camera=Canon%20EOS%20R5&amp;from=2024-05-01</c>.
/// </summary>
public static class SearchAddress
{
    /// <summary>The longest search the engine takes. More than this in an address was not put there by the search box.</summary>
    private const int MaxText = 500;

    /// <summary>The address, relative to the site; empty for all photos.</summary>
    public static string Of(SearchQuery query)
    {
        var address = new StringBuilder();
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                address.Append(address.Length == 0 ? '?' : '&').Append(name).Append('=').Append(Uri.EscapeDataString(value));
            }
        }

        if (query.SimilarTo is { } photo)
        {
            Add("like", photo.AssetId.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            Add("q", query.Text.Trim());
        }

        var filter = query.Filter;
        Add("volume", filter.VolumeId?.ToString("D"));
        Add("folder", filter.Folder);
        Add("camera", filter.Camera);
        Add("type", filter.FileType);
        Add("from", Day(filter.CapturedFrom));
        Add("to", Day(filter.CapturedTo));
        return address.ToString();
    }

    /// <summary>Reads an address back. What it does not understand, someone's own edits included, is left out and not an error.</summary>
    /// <param name="uri">Absolute or relative; only the query part is read.</param>
    public static SearchQuery Read(string uri)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var end = uri.IndexOf('#', StringComparison.Ordinal);
        var start = uri.IndexOf('?', StringComparison.Ordinal);
        if (start < 0 || (end >= 0 && end < start))
        {
            return SearchQuery.None;
        }

        foreach (var pair in uri[(start + 1)..(end < 0 ? uri.Length : end)].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                values.TryAdd(pair[..equals], Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' ')));
            }
        }

        string? Value(string name) => values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

        var like = long.TryParse(Value("like"), NumberStyles.None, CultureInfo.InvariantCulture, out var assetId) ? new LikePhoto(assetId) : null;
        var text = like is null && Value("q") is { Length: <= MaxText } words ? words : string.Empty;
        var volume = Guid.TryParse(Value("volume"), out var volumeId) ? volumeId : (Guid?)null;
        return new SearchQuery(text, like, new PhotoFilter(
            volume,
            volume is null ? null : Value("folder"),            // a folder means nothing without its volume
            Value("camera"),
            Value("type"),
            Day(Value("from")),
            Day(Value("to"))));
    }

    /// <summary>A day as an address and a date field write it.</summary>
    public static string? Day(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Null for anything that is not a day.</summary>
    public static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
}
