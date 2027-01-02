using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>One thing NeonSift is built from, as a line of the About screen.</summary>
/// <param name="Key">What tells it apart from every other line.</param>
/// <param name="Name">Its name and version.</param>
/// <param name="By">Who made it, and what it comes inside when it is not a package of its own.</param>
/// <param name="License">The license's name.</param>
/// <param name="Text">Key of the license text in the inventory.</param>
/// <param name="Notices">Key of its own third-party notices, when it has any.</param>
public sealed record LicenseLine(string Key, string Name, string By, string License, string? Text, string? Notices = null);

/// <summary>
/// What the About screen says: what NeonSift is, its own license, the two things it uses
/// and does not contain, and everything it is built from. All of it but the two lines of
/// state comes from inside the app: no request is made to show a license.
/// </summary>
public static class AboutText
{
    public const string Title = "NeonSift: Local Photo Library";

    public const string Promise =
        "Your photos, the catalog and your searches stay on your own computer. NeonSift has no account and no telemetry, and it downloads only what you ask it to. " +
        "If the map is turned on, its pictures come from OpenStreetMap's server, or one you chose. That server sees your computer's internet address and roughly where on the map you look, close up which street, and never your photos.";

    public const string OwnLicense = "NeonSift is open source, under the MIT license.";

    public const string Artwork =
        "The artwork is licensed apart from the code. The mark, the icons and the pictures of NeonSift are under Creative Commons Attribution-NonCommercial 4.0: " +
        "free to copy and change with credit to NeonSift, and not for commercial use.";

    public const string Apart = "Two things NeonSift uses are not in it. Each is fetched only when the person at the computer asks, under Settings, Engine.";

    public const string Model = "SigLIP 2, made by Google, under the Apache License 2.0, in the copy Qualcomm AI Hub converted.";

    public const string Npu = "Qualcomm's, under Qualcomm's own license, which is not open source. Windows downloads it from Microsoft.";

    public const string Built = "Every package in the apps, the engine and the web host, with the license its publisher states. Choose one to read its license here.";

    /// <summary>Said where a build holds a line and not its text.</summary>
    public const string NoText = "This build does not hold the text.";

    public static readonly Uri Repository = new("https://github.com/mikelor/NeonSift");

    public static readonly Uri Guide = new("https://github.com/mikelor/NeonSift/blob/main/docs/USER_GUIDE.md");

    public static readonly Uri Issues = new("https://github.com/mikelor/NeonSift/issues/new");

    public static readonly Uri ArtworkLicense = new("https://creativecommons.org/licenses/by-nc/4.0/");

    /// <summary>The version line.</summary>
    public static string Version => $"Version {LicenseInventory.Version}";

    /// <summary>Whether the search model is on this computer.</summary>
    public static string ModelState(ModelSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        return setup.State switch
        {
            ModelSetupState.Installed or ModelSetupState.RestartNeeded => "It is on this computer.",
            ModelSetupState.Downloading => "It is being downloaded now.",
            _ => "It is not on this computer.",
        };
    }

    /// <summary>Whether the NPU's software was agreed to on this computer, and when.</summary>
    public static string NpuState(NpuSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        return setup switch
        {
            { State: NpuSetupState.Unavailable } => "This computer cannot use it.",
            { AcceptedAtUtc: { } when } => string.Create(CultureInfo.CurrentCulture, $"You agreed to use it under that license on {when.ToLocalTime():d}."),
            _ => "It has not been set up on this computer.",
        };
    }

    /// <summary>What is in the Windows app, its engine and the web host, with what comes inside those.</summary>
    /// <param name="find">Part of a name, as typed; all of them when empty.</param>
    public static IReadOnlyList<LicenseLine> InWindows(LicenseInventory inventory, string? find)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        return
        [
            .. inventory.Packages.Where(package => package.Windows && Matches(package.Id, find)).Select(Line),
            .. inventory.Carried.Where(carried => Matches(carried.Name, find)).Select(carried => new LicenseLine(
                $"carried:{carried.Name}",
                $"{carried.Name} {carried.Version}".TrimEnd(),
                $"{carried.Publisher} · inside {carried.CarriedBy}",
                carried.License,
                carried.Text)),
        ];
    }

    /// <summary>What is in the Android app and not in the Windows one.</summary>
    /// <inheritdoc cref="InWindows" path="/param"/>
    public static IReadOnlyList<LicenseLine> InAndroidOnly(LicenseInventory inventory, string? find)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        return [.. inventory.Packages.Where(package => package.Android && !package.Windows && Matches(package.Id, find)).Select(Line)];
    }

    /// <summary>What builds and tests NeonSift and is not installed: a name and a license each.</summary>
    /// <inheritdoc cref="InWindows" path="/param"/>
    public static IReadOnlyList<string> BuildOnly(LicenseInventory inventory, string? find)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        return [.. inventory.BuildOnly.Where(package => Matches(package.Id, find)).Select(package => $"{package.Id} {package.Version} · {package.License}")];
    }

    /// <summary>Whether a name has what was typed in it, whatever its case.</summary>
    public static bool Matches(string name, string? find)
    {
        ArgumentNullException.ThrowIfNull(name);
        return string.IsNullOrWhiteSpace(find) || name.Contains(find.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static LicenseLine Line(PackageLicense package) =>
        new($"package:{package.Id}", $"{package.Id} {package.Version}", package.Publisher ?? "", package.License, package.Text, package.Notices);
}
