using NeonSift.EngineHost;

namespace NeonSift.Engine.Tests;

public sealed class OldWebViewProfileTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("neonsift-webview-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public void The_profile_the_web_view_left_is_removed_and_nothing_else_is()
    {
        var profile = Path.Combine(_data, OldWebViewProfile.FolderName);
        Directory.CreateDirectory(Path.Combine(profile, OldWebViewProfile.Marker, "Default", "Cache"));
        File.WriteAllText(Path.Combine(profile, OldWebViewProfile.Marker, "Default", "Cache", "data_0"), "cached");
        File.WriteAllText(Path.Combine(_data, "catalog.db"), "the catalog");
        Directory.CreateDirectory(Path.Combine(_data, "thumbs"));

        Assert.True(OldWebViewProfile.Remove(_data));

        Assert.False(Directory.Exists(profile));
        Assert.True(File.Exists(Path.Combine(_data, "catalog.db")));
        Assert.True(Directory.Exists(Path.Combine(_data, "thumbs")));
        Assert.False(OldWebViewProfile.Remove(_data));      // nothing left to remove the next time
    }

    [Fact]
    public void A_folder_of_that_name_that_is_not_a_web_view_profile_is_left_alone()
    {
        var folder = Path.Combine(_data, OldWebViewProfile.FolderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "mine.txt"), "something of the person's");

        Assert.False(OldWebViewProfile.Remove(_data));

        Assert.True(File.Exists(Path.Combine(folder, "mine.txt")));
    }

    [Fact]
    public void No_folder_is_nothing_to_remove() => Assert.False(OldWebViewProfile.Remove(_data));
}
