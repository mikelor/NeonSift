using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class DuplicatesTextTests
{
    private static DuplicateCopy Copy(string folder = @"Trips\Norway", string drive = "Photos", bool online = true, DateTimeOffset? changed = null) =>
        new(LibraryClient.Photo(1, online: online) with { FileName = "fjord.jpg" }, drive, folder, changed);

    [Fact]
    public void The_summary_counts_the_groups_and_the_space_the_extra_copies_take_and_is_not_there_for_none()
    {
        Assert.Null(DuplicatesText.Summary(new DuplicatePage([], 0, 0, 0, 0)));
        Assert.Equal("1 group of identical files. The 1 extra copy takes 2.0 MB.", DuplicatesText.Summary(new DuplicatePage([], 1, 0, 1, 2 * 1024 * 1024)));
        Assert.Equal("12 groups of identical files. The 15 extra copies take 3.00 GB.", DuplicatesText.Summary(new DuplicatePage([], 12, 0, 15, 3L * 1024 * 1024 * 1024)));
    }

    [Fact]
    public void A_group_says_how_many_files_it_is_and_the_size_of_each()
    {
        Assert.Equal("3 identical files, 4.0 MB each", DuplicatesText.Heading(new DuplicateGroup(4 * 1024 * 1024, [Copy(), Copy(), Copy()])));
    }

    [Fact]
    public void A_file_says_its_folder_and_its_drive_and_one_at_the_top_of_a_drive_or_on_a_drive_with_no_name_still_has_words()
    {
        Assert.Equal(@"Trips\Norway on Photos", DuplicatesText.Place(Copy()));
        Assert.Equal("At the top of Photos", DuplicatesText.Place(Copy(folder: "")));
        Assert.Equal(@"Trips\Norway on an unnamed drive", DuplicatesText.Place(Copy(drive: "")));
        Assert.Equal(@"Show fjord.jpg in Explorer, Trips\Norway on Photos", DuplicatesText.RevealName(Copy()));
    }

    [Fact]
    public void A_file_says_when_it_was_last_changed_in_local_time_and_nothing_when_that_is_not_known()
    {
        var changed = new DateTimeOffset(2026, 5, 3, 12, 0, 0, TimeSpan.Zero);
        var local = changed.ToLocalTime();

        Assert.Null(DuplicatesText.Changed(Copy()));
        Assert.StartsWith($"Last changed {local.Day} ", DuplicatesText.Changed(Copy(changed: changed)), StringComparison.Ordinal);
        Assert.Contains(local.Year.ToString(System.Globalization.CultureInfo.InvariantCulture), DuplicatesText.Changed(Copy(changed: changed)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_on_a_drive_that_is_away_says_so()
    {
        Assert.Null(DuplicatesText.Away(Copy()));
        Assert.Contains("not connected", DuplicatesText.Away(Copy(online: false)), StringComparison.Ordinal);
    }

    [Fact]
    public void None_found_says_so_and_says_it_is_not_final_while_photos_are_still_being_read()
    {
        Assert.Equal("No identical files", DuplicatesText.Nothing(reading: false).Heading);
        Assert.Contains("RAW", DuplicatesText.Nothing(reading: false).Text, StringComparison.Ordinal);       // what is not counted
        Assert.Equal("No identical files so far", DuplicatesText.Nothing(reading: true).Heading);
        Assert.Contains("still reading", DuplicatesText.Nothing(reading: true).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Photos_are_still_being_read_unless_the_engine_is_idle_paused_or_stopped_by_a_fault()
    {
        Assert.False(DuplicatesText.IsReading(new Idle(3, 3, 3)));
        Assert.False(DuplicatesText.IsReading(new Paused("on battery")));
        Assert.False(DuplicatesText.IsReading(new Faulted("hash", "disk")));
        Assert.True(DuplicatesText.IsReading(new Scanning("Photos", 12)));
    }

    [Fact]
    public void The_promise_says_that_nothing_is_deleted()
    {
        Assert.Contains("never deletes or moves", DuplicatesText.Promise, StringComparison.Ordinal);
    }

    [Fact]
    public void What_is_said_claims_the_size_and_a_fingerprint_and_never_a_comparison_byte_for_byte()
    {
        Assert.Contains("same size", DuplicatesText.Compared, StringComparison.Ordinal);
        Assert.Contains("fingerprint", DuplicatesText.Compared, StringComparison.Ordinal);
        Assert.Contains("does not compare them byte by byte", DuplicatesText.Compared, StringComparison.Ordinal);

        string[] said = [DuplicatesText.Promise, DuplicatesText.Compared, DuplicatesText.ListChanged, DuplicatesText.Nothing(reading: false).Text, DuplicatesText.Nothing(reading: true).Text];
        Assert.All(said, text => Assert.DoesNotContain("byte for byte", text, StringComparison.OrdinalIgnoreCase));
        Assert.All(said, text => Assert.DoesNotContain("exactly the same", text, StringComparison.OrdinalIgnoreCase));
    }
}
