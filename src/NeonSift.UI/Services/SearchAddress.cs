using System.Globalization;
using System.Text;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.UI.Services;

/// <summary>
/// A search and its filters as the query part of the Photos screen's address, so Back and a
/// bookmark return to them: <c>?q=dog&amp;camera=Canon%20EOS%20R5&amp;from=2024-05-01</c>. Of
/// what can be chosen several times, each has a part of its own: <c>type=jpeg&amp;type=raw</c>.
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
        foreach (var volume in filter.Volumes)
        {
            Add("volume", volume.ToString("D"));
        }

        Add("folder", filter.Folder);
        foreach (var camera in filter.Cameras)
        {
            Add("camera", camera);
        }

        foreach (var type in filter.FileTypes)
        {
            Add("type", type);
        }

        foreach (var tag in filter.Tags)
        {
            Add("tag", tag.ToString(CultureInfo.InvariantCulture));
        }

        Add("from", Day(filter.CapturedFrom));
        Add("to", Day(filter.CapturedTo));
        return address.ToString();
    }

    /// <summary>Reads an address back. What it does not understand, or the engine would refuse, is left out and not an error.</summary>
    /// <param name="uri">Absolute or relative; only the query part is read.</param>
    public static SearchQuery Read(string uri)
    {
        var values = new List<(string Name, string Value)>();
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
                values.Add((pair[..equals], Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' '))));
            }
        }

        IEnumerable<string> All(string name, int longest) => values
            .Where(part => part.Name == name && !string.IsNullOrWhiteSpace(part.Value) && part.Value.Length <= longest)
            .Select(part => part.Value).Distinct(StringComparer.Ordinal).Take(PhotoFilter.MaxChoices);
        string? Value(string name, int longest = PhotoFilter.MaxNameLength) => All(name, longest).FirstOrDefault();

        var like = long.TryParse(Value("like"), NumberStyles.None, CultureInfo.InvariantCulture, out var assetId) ? new LikePhoto(assetId) : null;
        var text = like is null && Value("q", MaxText) is { } words ? words : string.Empty;
        Guid[] volumes = [.. All("volume", PhotoFilter.MaxNameLength).Where(id => Guid.TryParse(id, out _)).Select(Guid.Parse).Distinct()];
        return new SearchQuery(text, like, new PhotoFilter(
            volumes,
            volumes.Length == 1 ? Value("folder", PhotoFilter.MaxFolderLength) : null,       // a folder means nothing without its volume
            [.. All("camera", PhotoFilter.MaxNameLength)],
            [.. All("type", PhotoFilter.MaxNameLength)],
            Day(Value("from")),
            Day(Value("to")),
            Tags: [.. All("tag", 19).Select(id => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var tag) ? tag : 0).Where(tag => tag > 0).Distinct()]));
    }

    /// <summary>A day as an address and a date field write it.</summary>
    public static string? Day(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Null for anything that is not a day.</summary>
    public static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
}
