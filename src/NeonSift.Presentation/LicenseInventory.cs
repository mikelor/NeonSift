using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NeonSift.Presentation;

/// <summary>
/// Everything NeonSift is built from and under what license, with the texts. It is a file
/// inside this assembly, written by <c>scripts/license-inventory.ps1</c> from the packages
/// the build actually resolves, so showing it needs no network and no engine.
/// </summary>
/// <param name="Packages">What is in an app, the engine or the web host.</param>
/// <param name="Carried">What comes inside one of those and is not a package of its own.</param>
/// <param name="BuildOnly">What builds and tests NeonSift and is not installed.</param>
/// <param name="Texts">The license and notice texts, by the keys the entries name.</param>
public sealed record LicenseInventory(
    IReadOnlyList<PackageLicense> Packages,
    IReadOnlyList<CarriedSoftware> Carried,
    IReadOnlyList<BuildOnlyPackage> BuildOnly,
    IReadOnlyDictionary<string, string> Texts)
{
    private const string InventoryResource = "NeonSift.Presentation.Licenses.inventory.json";
    private const string OwnLicenseResource = "NeonSift.Presentation.Licenses.LICENSE.txt";

    private static readonly Lazy<LicenseInventory> s_current = new(Read);
    private static readonly Lazy<string> s_ownLicense = new(() =>
    {
        using var reader = new StreamReader(Open(OwnLicenseResource));
        return reader.ReadToEnd().ReplaceLineEndings("\n").Trim();
    });

    /// <summary>The inventory this build carries. Read once.</summary>
    public static LicenseInventory Current => s_current.Value;

    /// <summary>NeonSift's own license: the LICENSE file of the repository.</summary>
    public static string OwnLicense => s_ownLicense.Value;

    /// <summary>NeonSift's version, as the build names it.</summary>
    public static string Version { get; } =
        typeof(LicenseInventory).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "unknown";

    /// <summary>The text an entry names, or null when it names none.</summary>
    public string? TextOf(string? key) => key is not null && Texts.TryGetValue(key, out var text) ? text : null;

    private static LicenseInventory Read()
    {
        using var stream = Open(InventoryResource);
        return JsonSerializer.Deserialize(stream, LicenseJsonContext.Default.LicenseInventory)
            ?? throw new InvalidDataException("The license inventory in this build is empty.");
    }

    private static Stream Open(string name) =>
        typeof(LicenseInventory).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidDataException($"{name} is missing from this build.");
}

/// <param name="Id">The package's name.</param>
/// <param name="Publisher">Who the package says made it.</param>
/// <param name="License">The license's name: an SPDX expression where the package gives one.</param>
/// <param name="Windows">In the Windows app, its engine or the web host.</param>
/// <param name="Android">In the Android app.</param>
/// <param name="Text">Key of the license text.</param>
/// <param name="Notices">Key of the package's own third-party notices, when it has any.</param>
public sealed record PackageLicense(
    string Id, string Version, string? Publisher, string License, string? ProjectUrl, bool Windows, bool Android, string? Text, string? Notices);

/// <param name="CarriedBy">What it comes inside.</param>
public sealed record CarriedSoftware(
    string Name, string? Version, string? Publisher, string License, string? CarriedBy, string? ProjectUrl, string? Text);

public sealed record BuildOnlyPackage(string Id, string Version, string License);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LicenseInventory))]
internal sealed partial class LicenseJsonContext : JsonSerializerContext;
