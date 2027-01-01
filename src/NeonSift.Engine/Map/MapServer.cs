using System.Globalization;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Map;

/// <summary>Where the map's pictures are asked for, and the credit that goes with them.</summary>
internal sealed record MapServer
{
    public const int MostAddressLength = 1000;
    public const int MostCreditLength = 200;

    private static readonly string[] s_places = ["{z}", "{x}", "{y}"];

    public static readonly MapServer OpenStreetMap = new(
        "https://tile.openstreetmap.org/{z}/{x}/{y}.png", "tile.openstreetmap.org", "© OpenStreetMap contributors", "https://www.openstreetmap.org/copyright");

    private MapServer(string address, string name, string credit, string? creditUrl) =>
        (Address, Name, Credit, CreditUrl) = (address, name, credit, creditUrl);

    /// <summary>With <c>{z}</c>, <c>{x}</c> and <c>{y}</c>. It may hold a key, so it is in no log and told to no device.</summary>
    public string Address { get; }

    /// <summary>The host, with its port where that is not the usual one.</summary>
    public string Name { get; }

    public string Credit { get; }

    public string? CreditUrl { get; }

    public bool IsOwn => Address != OpenStreetMap.Address;

    public Uri For(TileKey key) => new(Fill(Address, key.Zoom, key.X, key.Y));

    /// <summary>The server a person names, or why it cannot be one, in words for them.</summary>
    public static (MapServer? Server, string? Problem) Read(string? address, string? credit)
    {
        address = address?.Trim() ?? "";
        credit = credit?.Trim() ?? "";
        if (address.Length is 0 or > MostAddressLength)
        {
            return (null, $"The address has to be there, and at most {MostAddressLength} characters long.");
        }

        if (credit.Length > MostCreditLength || credit.Any(char.IsControl))
        {
            return (null, $"The credit has to be one line of at most {MostCreditLength} characters.");
        }

        var rest = address;
        foreach (var place in s_places)
        {
            var at = rest.IndexOf(place, StringComparison.Ordinal);
            if (at < 0 || rest.IndexOf(place, at + 1, StringComparison.Ordinal) >= 0)
            {
                return (null, "The address has to hold {z}, {x} and {y} once each: https://tiles.example.com/{z}/{x}/{y}.png");
            }

            rest = rest.Replace(place, "", StringComparison.Ordinal);
        }

        if (rest.AsSpan().ContainsAny('{', '}') || address.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
        {
            return (null, "Besides {z}, {x} and {y} the address may hold no braces, and no spaces.");
        }

        // Every tile has to come from the one server that was agreed to, so nothing that changes from
        // tile to tile may be in its name. Looked for in the text: what .NET makes of a name can
        // leave parts of it out, such as what follows a % in an IPv6 address.
        var name = address.AsSpan(address.IndexOf("://", StringComparison.Ordinal) is var scheme and >= 0 ? scheme + 3 : 0);
        name = name.IndexOfAny("/?#\\") is var end and >= 0 ? name[..end] : name;
        if (name.ContainsAny('{', '%') || !Uri.TryCreate(Fill(address, 1, 2, 3), UriKind.Absolute, out var one))
        {
            return (null, "That is not a web address NeonSift can use: {z}, {x} and {y} go after the server's name.");
        }

        if (one.Scheme != Uri.UriSchemeHttps && !(one.Scheme == Uri.UriSchemeHttp && one.IsLoopback))
        {
            return (null, "The address has to begin with https://, so that nobody on the way sees where you look. http:// is only for a server on this computer.");
        }

        if (one.UserInfo.Length > 0 || one.Fragment.Length > 0)
        {
            return (null, "The address may hold no sign-in name and no part after #.");
        }

        // However it is written: capitals, the usual port, a question mark with nothing after it.
        return one.GetLeftPart(UriPartial.Path) == Fill(OpenStreetMap.Address, 1, 2, 3) && one.Query.Length <= 1
            ? (OpenStreetMap, null)
            : (new MapServer(address, one.Authority, credit.Length > 0 ? credit : OpenStreetMap.Credit, credit.Length > 0 ? null : OpenStreetMap.CreditUrl), null);
    }

    private static string Fill(string address, int zoom, int x, int y) => address
        .Replace("{z}", zoom.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{x}", x.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{y}", y.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}

/// <summary>
/// The server the person chose, in a small file in the engine's data folder: its address, then
/// the credit they gave. No file is OpenStreetMap's. Changing the file by hand is no way around
/// the question: <see cref="MapConsent"/> notes which address the yes was for.
/// </summary>
internal sealed class MapServerChoiceFile(CatalogOptions catalog)
{
    public const string FileName = "map-server.txt";

    private readonly string _path = Path.Combine(catalog.DataDirectory, FileName);

    /// <summary>OpenStreetMap's for a file that cannot be read or names no usable server. A yes given for the one that was chosen does not count for it.</summary>
    public MapServer Read()
    {
        try
        {
            return File.Exists(_path) && File.ReadAllLines(_path) is [var address, .. var more]
                && MapServer.Read(address, more.FirstOrDefault()).Server is { } server
                ? server
                : MapServer.OpenStreetMap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return MapServer.OpenStreetMap;
        }
    }

    /// <exception cref="IOException">It could not be written down. Or <see cref="UnauthorizedAccessException"/>.</exception>
    public void Write(MapServer server)
    {
        if (server.IsOwn)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllLines(_path, server.CreditUrl is null ? [server.Address, server.Credit] : [server.Address]);
        }
        else if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }
}
