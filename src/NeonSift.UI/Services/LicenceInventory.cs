using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NeonSift.UI.Services;

/// <summary>
/// Everything NeonSift is built from and under what licence, with the texts. It is a file
/// inside this assembly, written by <c>scripts/licence-inventory.ps1</c> from the packages
/// the build actually resolves, so showing it needs no network and no engine.
/// </summary>
/// <param name="Packages">What is in an app, the engine or the web host.</param>
/// <param name="Carried">What comes inside one of those and is not a package of its own.</param>
/// <param name="BuildOnly">What builds and tests NeonSift and is not installed.</param>
/// <param name="Texts">The licence and notice texts, by the keys the entries name.</param>
public sealed record LicenceInventory(
    IReadOnlyList<PackageLicence> Packages,
    IReadOnlyList<CarriedSoftware> Carried,
    IReadOnlyList<BuildOnlyPackage> BuildOnly,
    IReadOnlyDictionary<string, string> Texts)
{
    private const string InventoryResource = "NeonSift.UI.Licences.inventory.json";
    private const string OwnLicenceResource = "NeonSift.UI.Licences.LICENSE.txt";

    private static readonly Lazy<LicenceInventory> s_current = new(Read);
    private static readonly Lazy<string> s_ownLicence = new(() =>
    {
        using var reader = new StreamReader(Open(OwnLicenceResource));
        return reader.ReadToEnd().ReplaceLineEndings("\n").Trim();
    });

    /// <summary>The inventory this build carries. Read once.</summary>
    public static LicenceInventory Current => s_current.Value;

    /// <summary>NeonSift's own licence: the LICENSE file of the repository.</summary>
    public static string OwnLicence => s_ownLicence.Value;

    /// <summary>NeonSift's version, as the build names it.</summary>
    public static string Version { get; } =
        typeof(LicenceInventory).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "unknown";

    /// <summary>The text an entry names, or null when it names none.</summary>
    public string? TextOf(string? key) => key is not null && Texts.TryGetValue(key, out var text) ? text : null;

    private static LicenceInventory Read()
    {
        using var stream = Open(InventoryResource);
        return JsonSerializer.Deserialize(stream, LicenceJsonContext.Default.LicenceInventory)
            ?? throw new InvalidDataException("The licence inventory in this build is empty.");
    }

    private static Stream Open(string name) =>
        typeof(LicenceInventory).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidDataException($"{name} is missing from this build.");
}

/// <param name="Id">The package's name.</param>
/// <param name="Publisher">Who the package says made it.</param>
/// <param name="Licence">The licence's name: an SPDX expression where the package gives one.</param>
/// <param name="Windows">In the Windows app, its engine or the web host.</param>
/// <param name="Android">In the Android app.</param>
/// <param name="Text">Key of the licence text.</param>
/// <param name="Notices">Key of the package's own third-party notices, when it has any.</param>
public sealed record PackageLicence(
    string Id, string Version, string? Publisher, string Licence, string? ProjectUrl, bool Windows, bool Android, string? Text, string? Notices);

/// <param name="CarriedBy">What it comes inside.</param>
public sealed record CarriedSoftware(
    string Name, string? Version, string? Publisher, string Licence, string? CarriedBy, string? ProjectUrl, string? Text);

public sealed record BuildOnlyPackage(string Id, string Version, string Licence);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LicenceInventory))]
internal sealed partial class LicenceJsonContext : JsonSerializerContext;
