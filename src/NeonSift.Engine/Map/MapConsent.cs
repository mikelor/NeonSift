using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Map;

/// <summary>
/// Whether the person at this computer has agreed to the map's pictures being fetched, when,
/// what they were told, and from which server: a yes to one is no yes to another. One small file in the engine's data
/// folder; without it there is no map, so a new installation and an upgraded one both start
/// with it off.
/// </summary>
internal sealed class MapConsent(CatalogOptions catalog)
{
    public const string FileName = "map-turned-on.txt";

    /// <summary>Written only when the yes could not be deleted. While it is there, there is no yes.</summary>
    public const string TakenBackFileName = "map-turned-off.txt";

    /// <summary>
    /// What the person was told when they said yes: that the server sees the computer's internet
    /// address, NeonSift's name with a link to its project page, and which pictures are asked for,
    /// also those around the place a photo was taken at.
    /// Change this when what is sent changes, and everyone is asked again.
    /// </summary>
    public const string TermsShown = "internet-address-name-with-link-tiles-and-near-a-photo-2027-01";

    private readonly string _path = Path.Combine(catalog.DataDirectory, FileName);
    private readonly string _takenBack = Path.Combine(catalog.DataDirectory, TakenBackFileName);

    /// <summary>Whether there is a yes, to the terms shown now and for this server. A note that cannot be read is no yes.</summary>
    public bool IsGiven(MapServer server)
    {
        try
        {
            return !File.Exists(_takenBack) && File.ReadAllLines(_path) is [_, var terms, var address, ..] && terms.Trim() == TermsShown && address.Trim() == Mark(server);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <exception cref="IOException">It could not be written down, so it is not given. Or <see cref="UnauthorizedAccessException"/>.</exception>
    public void Give(MapServer server, DateTimeOffset when)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllLines(_path, [when.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), TermsShown, Mark(server)]);
        File.Delete(_takenBack);
    }

    // Which server the yes was for, without its address: that may hold a key, and one file with it is enough.
    private static string Mark(MapServer server) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(server.Address)));

    /// <summary>
    /// Takes the yes back for good. A file that is read-only or held open by another program
    /// cannot be deleted; a second file then says that it no longer counts.
    /// </summary>
    /// <exception cref="IOException">Neither could be done: the next start would find the yes. Or <see cref="UnauthorizedAccessException"/>.</exception>
    public void TakeBack()
    {
        try
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            File.WriteAllText(_takenBack, "");
        }
    }
}
