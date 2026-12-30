using System.Globalization;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class CopiedTextTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public CopiedTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    [Fact]
    public void Says_what_to_do_next_when_every_file_was_copied()
    {
        Assert.Equal("Copied 1 file. Paste them in Explorer or another program.", CopiedText.For(copied: 1, asked: 1, most: 200));
        Assert.Equal("Copied 12 files. Paste them in Explorer or another program.", CopiedText.For(copied: 12, asked: 12, most: 200));
    }

    [Fact]
    public void Says_how_many_could_not_be_reached()
    {
        Assert.Equal(
            "Copied 9 files. 3 could not be reached: their drive is away or the file is gone.",
            CopiedText.For(copied: 9, asked: 12, most: 200));
        Assert.Equal(
            "Copied 0 files. 2 could not be reached: their drive is away or the file is gone.",
            CopiedText.For(copied: 0, asked: 2, most: 200));
    }

    [Fact]
    public void Says_that_one_copy_takes_only_so_many()
    {
        Assert.Equal(
            "Copied 200 files. One copy takes the first 200 of the 1,500 selected.",
            CopiedText.For(copied: 200, asked: 1500, most: 200));
    }

    [Fact]
    public void Says_both_when_over_the_most_and_some_could_not_be_reached()
    {
        Assert.Equal(
            "Copied 150 files. One copy takes the first 200 of the 1,500 selected, and 50 of those could not be reached: their drive is away or the file is gone.",
            CopiedText.For(copied: 150, asked: 1500, most: 200));
    }
}
