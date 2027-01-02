namespace NeonSift.Presentation.Tests;

public sealed class MapFollowingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"neonsift-following-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void It_is_off_until_chosen_and_the_choice_is_kept()
    {
        Assert.False(new MapFollowing(_folder).IsOn);
        new MapFollowing(_folder).Set(false);           // no folder yet, and nothing to take away

        new MapFollowing(_folder).Set(true);
        Assert.True(new MapFollowing(_folder).IsOn);

        new MapFollowing(_folder).Set(false);
        Assert.False(new MapFollowing(_folder).IsOn);
    }
}
