using System.Globalization;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class AboutTextTests : IDisposable
{
    private static readonly LicenseInventory s_inventory = new(
        [
            new("Alpha.Core", "1.0.0", "Alpha", "MIT", null, Windows: true, Android: true, "mit", "alpha-notices"),
            new("Beta.Droid", "2.0.0", "Beta", "Apache-2.0", null, Windows: false, Android: true, "apache", null),
            new("Gamma.Win", "3.0.0", null, "MIT", null, Windows: true, Android: false, "mit", null),
        ],
        [new("Delta Runtime", "4.1", "Delta", "BSD-3-Clause", "Gamma.Win", null, "bsd")],
        [new("Test.Tool", "5.0.0", "MIT")],
        new Dictionary<string, string> { ["mit"] = "MIT text", ["apache"] = "Apache text", ["bsd"] = "BSD text" });

    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public AboutTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    [Fact]
    public void The_Windows_list_has_its_packages_and_what_comes_inside_them()
    {
        var lines = AboutText.InWindows(s_inventory, "");

        Assert.Equal(["Alpha.Core 1.0.0", "Gamma.Win 3.0.0", "Delta Runtime 4.1"], lines.Select(line => line.Name));
        Assert.Equal(new LicenseLine("package:Alpha.Core", "Alpha.Core 1.0.0", "Alpha", "MIT", "mit", "alpha-notices"), lines[0]);
        Assert.Equal("", lines[1].By);
        Assert.Equal("Delta · inside Gamma.Win", lines[2].By);
        Assert.Equal("BSD text", s_inventory.TextOf(lines[2].Text));
        Assert.Equal(lines.Count, lines.Select(line => line.Key).Distinct().Count());
    }

    [Fact]
    public void The_Android_list_has_only_what_the_Windows_app_does_not()
    {
        Assert.Equal("Beta.Droid 2.0.0", Assert.Single(AboutText.InAndroidOnly(s_inventory, null)).Name);
    }

    [Fact]
    public void What_only_builds_NeonSift_is_a_name_and_a_license()
    {
        Assert.Equal("Test.Tool 5.0.0 · MIT", Assert.Single(AboutText.BuildOnly(s_inventory, "")));
    }

    [Fact]
    public void Finding_is_by_part_of_a_name_whatever_its_case_in_every_list()
    {
        Assert.Equal("Gamma.Win 3.0.0", Assert.Single(AboutText.InWindows(s_inventory, " gamma ")).Name);
        Assert.Equal("Delta Runtime 4.1", Assert.Single(AboutText.InWindows(s_inventory, "RUNTIME")).Name);
        Assert.Empty(AboutText.InAndroidOnly(s_inventory, "gamma"));
        Assert.Empty(AboutText.BuildOnly(s_inventory, "nothing like it"));
        Assert.True(AboutText.Matches("Anything", "   "));
    }

    [Fact]
    public void Every_line_of_the_inventory_this_build_carries_is_listed_once_and_names_a_license()
    {
        var inventory = LicenseInventory.Current;
        var lines = AboutText.InWindows(inventory, null).Concat(AboutText.InAndroidOnly(inventory, null)).ToList();

        Assert.Equal(inventory.Packages.Count + inventory.Carried.Count, lines.Count);
        Assert.Equal(lines.Count, lines.Select(line => line.Key).Distinct().Count());
        Assert.All(lines, line => Assert.False(string.IsNullOrWhiteSpace(line.License), line.Name));
        Assert.Equal(inventory.BuildOnly.Count, AboutText.BuildOnly(inventory, null).Count);
    }

    [Theory]
    [InlineData(ModelSetupState.Installed, "It is on this computer.")]
    [InlineData(ModelSetupState.RestartNeeded, "It is on this computer.")]
    [InlineData(ModelSetupState.Downloading, "It is being downloaded now.")]
    [InlineData(ModelSetupState.Offered, "It is not on this computer.")]
    [InlineData(ModelSetupState.Failed, "It is not on this computer.")]
    public void The_model_is_said_to_be_here_or_not(string state, string expected) =>
        Assert.Equal(expected, AboutText.ModelState(new ModelSetup(state)));

    [Fact]
    public void The_NPU_says_when_its_license_was_agreed_to_or_that_it_was_not()
    {
        var when = new DateTimeOffset(2026, 3, 9, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("This computer cannot use it.", AboutText.NpuState(new NpuSetup(NpuSetupState.Unavailable)));
        Assert.Equal($"You agreed to use it under that license on {when.ToLocalTime():d}.", AboutText.NpuState(new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: when)));
        Assert.Equal("It has not been set up on this computer.", AboutText.NpuState(new NpuSetup(NpuSetupState.Offered)));
    }
}
