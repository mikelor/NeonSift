namespace NeonSift.Presentation.Tests;

/// <summary>The license inventory that is inside the build (sprint 15).</summary>
public sealed class LicenseInventoryTests
{
    private static readonly LicenseInventory s_inventory = LicenseInventory.Current;

    [Fact]
    public void The_inventory_in_the_build_names_a_license_and_holds_its_text_for_every_package()
    {
        Assert.NotEmpty(s_inventory.Packages);
        Assert.NotEmpty(s_inventory.BuildOnly);
        Assert.All(s_inventory.Packages, package =>
        {
            Assert.False(string.IsNullOrWhiteSpace(package.License), package.Id);
            Assert.False(string.IsNullOrWhiteSpace(s_inventory.TextOf(package.Text)), package.Id);
            Assert.True(package.Windows || package.Android, package.Id);
        });
        Assert.All(s_inventory.Carried, carried => Assert.False(string.IsNullOrWhiteSpace(s_inventory.TextOf(carried.Text)), carried.Name));
    }

    [Fact]
    public void Nothing_of_qualcomms_is_in_the_inventory_of_what_is_shipped()
    {
        Assert.DoesNotContain(s_inventory.Packages, p => p.Id.Contains("QNN", StringComparison.OrdinalIgnoreCase) || p.Id.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase));
    }
}
