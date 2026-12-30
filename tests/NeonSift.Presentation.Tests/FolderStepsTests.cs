using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class FolderStepsTests
{
    private static readonly RootInfo s_photos = LibraryClient.Root(1, @"me\Photos");
    private static readonly RootInfo s_whole = new(2, Guid.Parse("22222222-2222-2222-2222-222222222222"), "Card", "", true);

    private static (string?, string)[] Steps(PhotoFilter filter, params string[] inside) =>
        [.. FolderSteps.From(filter, [s_photos, s_whole], inside).Select(step => (step.Folder, step.Label.Trim('\u2003')))];

    [Fact]
    public void It_starts_at_the_watched_folders_and_a_whole_volume_opens_at_its_top_level()
    {
        Assert.Equal([(@"me\Photos", @"me\Photos (Pictures)"), (null, "All of Card")], Steps(PhotoFilter.None));
        Assert.Equal([(@"me\Photos", @"me\Photos")], Steps(new PhotoFilter([s_photos.VolumeId])));
        Assert.Equal([(@"me\Photos", @"me\Photos (Pictures)"), (null, "All of Card")], Steps(new PhotoFilter([s_photos.VolumeId, s_whole.VolumeId])));
        Assert.Equal([("DCIM", "DCIM")], Steps(new PhotoFilter([s_whole.VolumeId]), "DCIM"));
        Assert.True(FolderSteps.NeedsInside(new PhotoFilter([s_whole.VolumeId]), [s_photos, s_whole]));
        Assert.False(FolderSteps.NeedsInside(new PhotoFilter([s_photos.VolumeId]), [s_photos, s_whole]));
    }

    [Fact]
    public void Further_down_it_has_the_way_back_up_and_what_is_inside()
    {
        Assert.Equal(
            [(@"me\Photos", "Photos"), (@"me\Photos\2024", "2024"), (@"me\Photos\2024\Trip", "Trip"), (@"me\Photos\2024\Trip\Day 1", "Day 1")],
            Steps(new PhotoFilter([s_photos.VolumeId], @"me\Photos\2024\Trip"), "Day 1"));
        Assert.Equal([("DCIM", "DCIM"), (@"DCIM\100", "100")], Steps(new PhotoFilter([s_whole.VolumeId], @"DCIM\100")));

        // Named by a bookmark, and watched no longer.
        Assert.Equal([(@"old\Place", "Place")], Steps(new PhotoFilter([s_photos.VolumeId], @"old\Place")));
    }
}
