using System.Globalization;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.UI.Services;

/// <summary>
/// What the Map screen shows, as its address: the search and its filters as on the Photos screen
/// (<see cref="SearchAddress"/>), and where the map is, <c>map?q=dog&amp;at=47.60621,-122.33207,12</c>: north, east and
/// zoom. With no place it is the whole world.
/// </summary>
public static class MapAddress
{
    public const string Page = "map";

    /// <summary>The address, relative to the site.</summary>
    /// <param name="at">As <see cref="At"/> gives it; null for the whole world.</param>
    public static string Of(SearchQuery query, string? at)
    {
        var search = SearchAddress.Of(query);
        return at is null ? Page + search : $"{Page}{search}{(search.Length == 0 ? '?' : '&')}at={at}";
    }

    /// <summary>The middle of a view and its zoom. Five decimals are a meter, which is less than a dot on the screen.</summary>
    public static string At(MapViewport view)
    {
        ArgumentNullException.ThrowIfNull(view);

        // A map dragged around the world is in the same place again.
        var east = view.Center.Longitude - (360 * Math.Floor((view.Center.Longitude + 180) / 360));
        return string.Create(CultureInfo.InvariantCulture, $"{Plain(view.Center.Latitude)},{Plain(east)},{Math.Round(view.Zoom):0}");
    }

    /// <summary>Whether an address, relative to the site, is of the Map screen.</summary>
    public static bool IsMap(string relative) => relative is Page or ['m', 'a', 'p', '?' or '#', ..];

    /// <summary>Reads the place back from an address; null when it has none, or one that is not on the map.</summary>
    public static (double North, double East, int Zoom)? Place(string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var start = uri.IndexOf('?', StringComparison.Ordinal);
        var parts = start < 0 ? null : uri[(start + 1)..].Split('#')[0].Split('&').LastOrDefault(part => part.StartsWith("at=", StringComparison.Ordinal));
        var numbers = parts is null ? [] : Uri.UnescapeDataString(parts[3..]).Split(',');
        return numbers.Length == 3
            && double.TryParse(numbers[0], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var north)
            && double.TryParse(numbers[1], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var east)
            && int.TryParse(numbers[2], NumberStyles.None, CultureInfo.InvariantCulture, out var zoom)
            && Math.Abs(north) <= 90 && Math.Abs(east) <= 180 && zoom <= MapView.MaxZoom
                ? (north, east, zoom)
                : null;
    }

    private static string Plain(double degrees)
    {
        var text = degrees.ToString("0.#####", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }
}
