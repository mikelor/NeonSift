using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class FilterTextTests
{
    private static readonly Guid s_drive = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid s_other = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly VolumeInfo[] s_volumes =
    [
        new(s_drive, "Photos", "NTFS", false, true, @"D:\", DateTimeOffset.UnixEpoch),
        new(s_other, "", "exFAT", true, false, null, DateTimeOffset.UnixEpoch),
    ];

    private static FilterSlot Slot(PhotoFilter filter, FilterKind kind) => FilterText.Slots(filter, s_volumes).Single(slot => slot.Kind == kind);

    [Fact]
    public void Every_kind_of_filter_is_there_in_the_toolbars_order_and_none_is_in_use_to_begin_with()
    {
        var slots = FilterText.Slots(PhotoFilter.None, s_volumes);

        Assert.Equal([FilterKind.Taken, FilterKind.Drive, FilterKind.Folder, FilterKind.Camera, FilterKind.FileType, FilterKind.Tag], slots.Select(slot => slot.Kind));
        Assert.Equal(["Taken", "Drive", "Folder", "Camera", "File type", "Tag"], slots.Select(slot => slot.Label));
        Assert.All(slots, slot => Assert.False(slot.InUse));
        Assert.All(slots, slot => Assert.Null(slot.Detail));
    }

    [Fact]
    public void One_thing_chosen_is_named_and_several_are_counted_with_their_names_in_the_detail()
    {
        var one = Slot(new PhotoFilter(Cameras: ["Maker 7"]), FilterKind.Camera);
        Assert.Equal("Camera: Maker 7", one.Label);
        Assert.Null(one.Detail);
        Assert.True(one.InUse);
        Assert.Equal("Remove filter: Camera: Maker 7", one.Removal);

        var two = Slot(new PhotoFilter(Cameras: ["Maker 7", "Otherco 3"]), FilterKind.Camera);
        Assert.Equal("Camera: 2 chosen", two.Label);
        Assert.Equal("Camera: Maker 7, Otherco 3", two.Detail);
        Assert.Equal("Remove filter: Camera: Maker 7, Otherco 3", two.Removal);
    }

    [Fact]
    public void Tags_chosen_are_named_once_the_tags_are_known_and_one_that_was_removed_says_so()
    {
        TagInfo[] tags = [new(4, "beach", 12), new(9, "sea", 3)];
        var filter = new PhotoFilter(Cameras: ["Maker 7"], Tags: [4, 9]);

        Assert.Equal("Tag: beach", FilterText.Slots(new PhotoFilter(Tags: [4]), s_volumes, tags).Single(slot => slot.Kind == FilterKind.Tag).Label);
        var two = FilterText.Slots(filter, s_volumes, tags).Single(slot => slot.Kind == FilterKind.Tag);
        Assert.Equal(("Tag: 2 chosen", "Tag: beach, sea", true), (two.Label, two.Detail, two.InUse));
        Assert.Equal(filter with { Tags = [] }, two.Without, PhotoFilterComparer.Instance);

        // Before the engine has said which tags there are, and after one was removed everywhere.
        Assert.Equal("Tag: one chosen", Slot(new PhotoFilter(Tags: [4]), FilterKind.Tag).Label);
        Assert.Equal("Tag: one no longer there", FilterText.Slots(new PhotoFilter(Tags: [77]), s_volumes, tags).Single(slot => slot.Kind == FilterKind.Tag).Label);

        // A phone's chips: one for each, each taken off alone.
        var chips = FilterText.Chips(filter, s_volumes, tags);
        Assert.Equal(["Maker 7", "Tagged beach", "Tagged sea"], chips.Select(chip => chip.Text));
        Assert.Equal(filter with { Tags = [9] }, chips[1].Without, PhotoFilterComparer.Instance);

        // Chips that read alike are still told apart: two tags not yet named, two that are gone, two drives not known.
        var alike = FilterText.Chips(new PhotoFilter(Volumes: [Guid.NewGuid(), Guid.NewGuid()], Tags: [4, 9]), [], null);
        Assert.Equal("Tagged one chosen", alike[2].Text);
        Assert.Equal(alike[2].Text, alike[3].Text);
        Assert.Equal(alike[0].Text, alike[1].Text);
        Assert.Equal(4, alike.Select(chip => chip.Key).Distinct().Count());
        Assert.Equal(["tag 77", "tag 78"], FilterText.Chips(new PhotoFilter(Tags: [77, 78]), s_volumes, tags).Select(chip => chip.Key));
        Assert.Equal(chips.Count, chips.Select(chip => chip.Key).Distinct().Count());
    }

    [Fact]
    public void Taking_one_filter_off_leaves_the_others()
    {
        var filter = new PhotoFilter(Volumes: [s_drive], Cameras: ["Maker 7"], FileTypes: ["jpeg", PhotoFilter.AnyRaw], CapturedFrom: new DateOnly(2026, 5, 3));

        Assert.Equal(filter with { Cameras = [] }, Slot(filter, FilterKind.Camera).Without, PhotoFilterComparer.Instance);
        Assert.Equal(filter with { FileTypes = [] }, Slot(filter, FilterKind.FileType).Without, PhotoFilterComparer.Instance);
        Assert.Equal(filter with { CapturedFrom = null }, Slot(filter, FilterKind.Taken).Without, PhotoFilterComparer.Instance);
        Assert.Equal(filter with { Volumes = [] }, Slot(filter, FilterKind.Drive).Without, PhotoFilterComparer.Instance);
    }

    [Fact]
    public void File_types_and_days_are_worded_as_people_say_them()
    {
        Assert.Equal("File type: RAW, any kind", Slot(new PhotoFilter(FileTypes: [PhotoFilter.AnyRaw]), FilterKind.FileType).Label);

        var day = new DateOnly(2026, 5, 3);
        Assert.StartsWith("Taken: From ", Slot(new PhotoFilter(CapturedFrom: day), FilterKind.Taken).Label, StringComparison.Ordinal);
        Assert.StartsWith("Taken: Until ", Slot(new PhotoFilter(CapturedTo: day), FilterKind.Taken).Label, StringComparison.Ordinal);
        Assert.True(Slot(new PhotoFilter(CapturedFrom: day, CapturedTo: day.AddDays(2)), FilterKind.Taken).InUse);
    }

    [Fact]
    public void A_drive_is_named_by_its_label_and_one_without_a_label_or_no_longer_known_still_has_words()
    {
        Assert.Equal("Drive: Photos", Slot(new PhotoFilter(Volumes: [s_drive]), FilterKind.Drive).Label);
        Assert.Equal("Drive: Unnamed volume", Slot(new PhotoFilter(Volumes: [s_other]), FilterKind.Drive).Label);
        Assert.Equal("Drive: a volume no longer known", Slot(new PhotoFilter(Volumes: [Guid.NewGuid()]), FilterKind.Drive).Label);
        Assert.Equal("Drive: Photos, Unnamed volume", Slot(new PhotoFilter(Volumes: [s_drive, s_other]), FilterKind.Drive).Detail);
    }

    [Fact]
    public void A_folder_is_the_filter_in_use_and_its_drive_goes_with_it()
    {
        var filter = new PhotoFilter(Volumes: [s_drive], Folder: @"Trips\Norway", Cameras: ["Maker 7"]);

        var folder = Slot(filter, FilterKind.Folder);
        Assert.Equal("Folder: Norway", folder.Label);
        Assert.Equal(@"Folder: Trips\Norway on Photos", folder.Detail);
        Assert.True(folder.InUse);
        Assert.Equal(new PhotoFilter(Cameras: ["Maker 7"]), folder.Without, PhotoFilterComparer.Instance);

        // The drive is named, and has no button of its own to take it off: the folder's does both.
        var drive = Slot(filter, FilterKind.Drive);
        Assert.Equal("Drive: Photos", drive.Label);
        Assert.False(drive.InUse);
        Assert.Equal("Drive: Photos. Taken off with the folder.", drive.Detail);
    }

    [Fact]
    public void A_folder_with_two_drives_names_both_and_still_comes_off_whole()
    {
        // The screens do not make this: a second drive takes the folder away. A search kept from before could hold it.
        var filter = new PhotoFilter(Volumes: [s_drive, s_other], Folder: "Trips");

        var folder = Slot(filter, FilterKind.Folder);
        Assert.Equal("Folder: Trips on Photos, Unnamed volume", folder.Detail);
        Assert.Equal(PhotoFilter.None, folder.Without, PhotoFilterComparer.Instance);
        Assert.Equal("Drive: 2 chosen", Slot(filter, FilterKind.Drive).Label);
        Assert.False(Slot(filter, FilterKind.Drive).InUse);
    }

    [Fact]
    public void Taking_off_a_folder_that_is_not_set_changes_nothing_else()
    {
        var filter = new PhotoFilter(Cameras: ["Maker 7"]);

        var folder = Slot(filter, FilterKind.Folder);
        Assert.False(folder.InUse);
        Assert.Equal(filter, folder.Without, PhotoFilterComparer.Instance);
    }

    [Fact]
    public void A_folder_whose_path_has_no_last_part_goes_by_the_whole_of_it()
    {
        Assert.Equal(@"Folder: D:\", Slot(new PhotoFilter(Volumes: [s_drive], Folder: @"D:\"), FilterKind.Folder).Label);
    }

    [Fact]
    public void In_a_narrow_toolbar_the_last_filters_give_way_first_and_one_in_use_outstays_all_that_are_not()
    {
        var idle = FilterText.Slots(PhotoFilter.None, s_volumes);
        Assert.Equal(idle.OrderByDescending(slot => slot.GivesWay), idle);      // the first stays longest
        Assert.All(idle, slot => Assert.True(slot.GivesWay > 0));               // nought would leave the order to the bar

        var slots = FilterText.Slots(new PhotoFilter(Tags: [4]), s_volumes);
        var type = slots.Single(slot => slot.Kind == FilterKind.Tag);
        Assert.All(slots.Where(slot => slot != type), slot => Assert.True(type.GivesWay > slot.GivesWay));
    }

    [Fact]
    public void What_is_not_a_filter_leaves_a_narrow_toolbar_before_any_filter_does()
    {
        Assert.True(FilterSlot.NotAFilter > 0);     // nought would leave the order to the bar
        Assert.All(FilterText.Slots(PhotoFilter.None, s_volumes), slot => Assert.True(slot.GivesWay > FilterSlot.NotAFilter));
        Assert.All(
            FilterText.Slots(new PhotoFilter(Volumes: [s_drive], Folder: @"D:\Photos", Cameras: ["X"], FileTypes: ["jpeg"]), s_volumes),
            slot => Assert.True(slot.GivesWay > FilterSlot.NotAFilter));
    }

    /// <summary>
    /// Filters hold lists, which a record compares by reference. The hash leaves the lists
    /// out: equal filters still hash alike, which is all that Assert.Equal needs of it.
    /// </summary>
    private sealed class PhotoFilterComparer : IEqualityComparer<PhotoFilter>
    {
        public static PhotoFilterComparer Instance { get; } = new();

        public bool Equals(PhotoFilter? one, PhotoFilter? other) =>
            one is not null && other is not null
            && one.Volumes.SequenceEqual(other.Volumes) && one.Folder == other.Folder
            && one.Cameras.SequenceEqual(other.Cameras) && one.FileTypes.SequenceEqual(other.FileTypes)
            && one.CapturedFrom == other.CapturedFrom && one.CapturedTo == other.CapturedTo;

        public int GetHashCode(PhotoFilter filter) => HashCode.Combine(filter.Folder, filter.CapturedFrom, filter.CapturedTo);
    }
}
