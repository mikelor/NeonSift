using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class FolderChangesTests
{
    private static List<string> Applied(string[] shown, string[] now)
    {
        var (gone, added) = FolderChanges.Between(shown, now);
        var list = shown.ToList();
        foreach (var name in gone)
        {
            Assert.True(list.Remove(name));
        }

        foreach (var (at, name) in added)
        {
            list.Insert(at, name);
        }

        return list;
    }

    [Fact]
    public void Nothing_changes_when_the_folders_are_the_same()
    {
        var (gone, added) = FolderChanges.Between(["2011", "2012"], ["2011", "2012"]);
        Assert.Empty(gone);
        Assert.Empty(added);
    }

    [Fact]
    public void A_folder_a_scan_found_is_put_where_it_belongs()
    {
        var (gone, added) = FolderChanges.Between(["2011", "2013"], ["2010", "2011", "2012", "2013", "2014"]);
        Assert.Empty(gone);
        Assert.Equal([(0, "2010"), (2, "2012"), (4, "2014")], added);
        Assert.Equal(["2010", "2011", "2012", "2013", "2014"], Applied(["2011", "2013"], ["2010", "2011", "2012", "2013", "2014"]));
    }

    [Fact]
    public void A_folder_that_is_gone_is_taken_away()
    {
        var (gone, added) = FolderChanges.Between(["2011", "2012", "2013"], ["2011", "2013"]);
        Assert.Equal(["2012"], gone);
        Assert.Empty(added);
    }

    [Fact]
    public void Folders_come_and_go_at_once_and_the_first_time_there_were_none()
    {
        Assert.Equal(["a", "c", "d"], Applied(["a", "b", "d"], ["a", "c", "d"]));
        Assert.Equal(["x", "y"], Applied([], ["x", "y"]));
        Assert.Empty(Applied(["x", "y"], []));
    }
}
