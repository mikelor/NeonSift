using System.Globalization;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class FoldersTextTests : IDisposable
{
    private static readonly Guid s_drive = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public FoldersTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    private static RootInfo Root(string label = "Photos", string path = "2024", bool online = true, long photos = 1200) =>
        new(1, s_drive, label, path, online, photos);

    [Fact]
    public void A_folder_is_named_by_its_drive_and_its_path_on_it()
    {
        Assert.Equal("Photos › 2024", FoldersText.Describe(Root()));
        Assert.Equal("Photos (whole volume)", FoldersText.Describe(Root(path: "")));
        Assert.Equal("Unnamed volume › 2024", FoldersText.Describe(Root(label: "")));
    }

    [Fact]
    public void Its_state_says_in_words_whether_its_drive_is_here_and_when_it_last_was()
    {
        Assert.Equal("1,200 photos, connected", FoldersText.State(Root(), []));
        Assert.Equal("1 photo, not connected", FoldersText.State(Root(online: false, photos: 1), []));

        var seen = new DateTimeOffset(2026, 3, 9, 12, 0, 0, TimeSpan.Zero);
        var away = new VolumeInfo(s_drive, "Photos", "NTFS", IsRemovable: true, IsOnline: false, MountPath: null, LastSeenUtc: seen);
        Assert.Equal($"1,200 photos, not connected, last seen {seen.ToLocalTime():d MMM yyyy}", FoldersText.State(Root(online: false), [away]));
    }

    [Fact]
    public void Before_a_folder_is_removed_it_is_said_that_the_files_stay()
    {
        Assert.Equal("Its 1,200 photos leave the catalog. The files themselves are not touched.", FoldersText.BeforeRemoving(Root()));
        Assert.Equal("Its 1 photo leaves the catalog. The file itself is not touched.", FoldersText.BeforeRemoving(Root(photos: 1)));
    }

    [Fact]
    public void A_scan_is_going_on_while_the_engine_scans_or_works_through_what_it_found()
    {
        Assert.True(FoldersText.IsScanning(new Scanning("Photos", 10), connected: true));
        Assert.False(FoldersText.IsScanning(new Idle(1, 1, 1), connected: true));
        Assert.False(FoldersText.IsScanning(null, connected: true));
        Assert.False(FoldersText.IsScanning(new Scanning("Photos", 10), connected: false));    // as last heard, which may be long ago
    }

    [Theory]
    [InlineData("invalid_path", "No such folder.", "That folder cannot be used. No such folder.")]
    [InlineData("volume_unreadable", "x", "The drive that holds that folder cannot be read. Check that it is connected and try again.")]
    [InlineData("local_only", "x", "Folders can only be added from the computer NeonSift runs on.")]
    [InlineData("something_new", "The engine's own words.", "The engine's own words.")]
    public void The_engines_reasons_are_worded_for_the_person_who_chose_the_folder(string code, string message, string expected) =>
        Assert.Equal(expected, FoldersText.Explain(new ApiError(code, message)));

    [Fact]
    public void The_watch_on_folders_says_what_it_costs_while_on_and_what_is_still_done_while_off()
    {
        Assert.Contains("will not rename or move", FoldersText.WatchNote(new FolderWatching(IsOn: true)), StringComparison.Ordinal);
        Assert.Equal("", FoldersText.WatchNote(null));
    }

    [Theory]
    [InlineData(15.0, "when a drive returns, every 15 minutes and when you")]
    [InlineData(1.0, "when a drive returns, every minute and when you")]
    [InlineData(0.0, "when a drive returns and when you")]      // Engine:ScanEveryMinutes=0: there are none
    [InlineData(null, "when a drive returns and when you")]     // an engine that does not say
    public void With_the_watch_off_only_scans_that_will_come_are_promised(double? minutes, string expected) =>
        Assert.Contains(expected, FoldersText.WatchNote(new FolderWatching(IsOn: false, ScanEveryMinutes: minutes)), StringComparison.Ordinal);

    [Fact]
    public void Where_the_engines_setting_turned_the_watch_off_the_switch_says_so_and_cannot_be_used()
    {
        var bySetting = new FolderWatching(IsOn: false, IsOffBySetting: true);

        Assert.False(FoldersText.CanSwitchWatch(bySetting));
        Assert.Contains("Engine:LiveFolders", FoldersText.WatchNote(bySetting), StringComparison.Ordinal);
        Assert.DoesNotContain("every 15 minutes", FoldersText.WatchNote(bySetting), StringComparison.Ordinal);     // those are off with it
        Assert.True(FoldersText.CanSwitchWatch(new FolderWatching(IsOn: false)));
        Assert.False(FoldersText.CanSwitchWatch(null));
    }
}
