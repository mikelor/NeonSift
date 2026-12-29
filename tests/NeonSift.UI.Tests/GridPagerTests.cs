using System.Globalization;
using NeonSift.Contracts;
using NeonSift.UI.Services;

namespace NeonSift.UI.Tests;

public sealed class GridPagerTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public GridPagerTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Photos newest first: <paramref name="perMonth"/> in each month going back from December 2026.</summary>
    private static LibraryClient Library(int count, int perMonth)
    {
        var client = new LibraryClient();
        for (var i = 0; i < count; i++)
        {
            client.Assets.Add(LibraryClient.Photo(i + 1, new DateTime(2026, 12, 15).AddMonths(-(i / perMonth))));
        }

        return client;
    }

    [Theory]
    [InlineData(0, 5, 0)]
    [InlineData(1, 5, 1)]
    [InlineData(5, 5, 1)]
    [InlineData(6, 5, 2)]
    [InlineData(100_000, 9, 11_112)]
    [InlineData(10, 0, 0)]              // before the width is known: no rows, not a division by zero
    [InlineData(10, -1, 0)]
    public void Rows_needed_round_up(long total, int columns, int expected) =>
        Assert.Equal(expected, GridPager.RowCount(total, columns));

    [Fact]
    public async Task The_first_rows_start_at_the_first_photo_and_label_each_new_month()
    {
        var client = Library(count: 10, perMonth: 4);

        var (rows, total) = await GridPager.LoadRowsAsync(client, firstRow: 0, rowCount: 3, columns: 3, PhotoFilter.None, Token);

        Assert.Equal(10, total);
        Assert.Equal([0, 1, 2], rows.Select(row => row.Index));
        Assert.Equal(Enumerable.Range(0, 9), rows.SelectMany(row => row.Cells).Select(cell => cell.Index));
        Assert.Equal(Enumerable.Range(1, 9).Select(i => (long)i), rows.SelectMany(row => row.Cells).Select(cell => cell.Asset.AssetId));
        Assert.Equal(
            ["December 2026", null, null, null, "November 2026", null, null, null, "October 2026"],
            rows.SelectMany(row => row.Cells).Select(cell => cell.MonthLabel));
        Assert.Equal((0, 9), Assert.Single(client.Pages));
    }

    [Fact]
    public async Task Rows_in_the_middle_only_label_a_month_that_really_starts_there()
    {
        var client = Library(count: 40, perMonth: 4);

        // Row 4 at 3 a row starts at photo 12, which is the first of its month; row 5 at photo 15 is not.
        var (fromTwelve, _) = await GridPager.LoadRowsAsync(client, firstRow: 4, rowCount: 1, columns: 3, PhotoFilter.None, Token);
        var (fromFifteen, _) = await GridPager.LoadRowsAsync(client, firstRow: 5, rowCount: 1, columns: 3, PhotoFilter.None, Token);

        Assert.Equal(["September 2026", null, null], fromTwelve[0].Cells.Select(cell => cell.MonthLabel));
        Assert.Equal([12, 13, 14], fromTwelve[0].Cells.Select(cell => cell.Index));
        Assert.Equal([null, "August 2026", null], fromFifteen[0].Cells.Select(cell => cell.MonthLabel));
        Assert.Equal(5, fromFifteen[0].Index);

        // One photo earlier than the row is fetched, to compare months with.
        Assert.Equal([(11, 4), (14, 4)], client.Pages);
    }

    [Fact]
    public async Task The_last_row_may_be_short_and_rows_past_the_end_are_empty()
    {
        var client = Library(count: 10, perMonth: 100);

        var (rows, _) = await GridPager.LoadRowsAsync(client, firstRow: 2, rowCount: 5, columns: 4, PhotoFilter.None, Token);
        var (past, total) = await GridPager.LoadRowsAsync(client, firstRow: 50, rowCount: 5, columns: 4, PhotoFilter.None, Token);

        var row = Assert.Single(rows);
        Assert.Equal((2, 2), (row.Index, row.Cells.Count));
        Assert.Equal([8, 9], row.Cells.Select(cell => cell.Index));
        Assert.Empty(past);
        Assert.Equal(10, total);
    }

    [Fact]
    public async Task Asking_for_no_rows_still_reports_how_many_photos_there_are()
    {
        var client = Library(count: 10, perMonth: 100);

        var (atStart, totalAtStart) = await GridPager.LoadRowsAsync(client, firstRow: 0, rowCount: 0, columns: 4, PhotoFilter.None, Token);
        var (later, totalLater) = await GridPager.LoadRowsAsync(client, firstRow: 1, rowCount: 0, columns: 4, PhotoFilter.None, Token);

        // A list control measuring itself asks for nothing; that must not read as an empty catalog.
        Assert.Empty(atStart);
        Assert.Empty(later);
        Assert.Equal((10, 10), (totalAtStart, totalLater));
    }

    [Fact]
    public async Task A_request_larger_than_one_page_is_fetched_in_pages()
    {
        var client = Library(count: 1300, perMonth: 1300);

        var (rows, _) = await GridPager.LoadRowsAsync(client, firstRow: 1, rowCount: 120, columns: 10, PhotoFilter.None, Token);

        Assert.Equal(120, rows.Count);
        Assert.Equal(Enumerable.Range(10, 1200), rows.SelectMany(row => row.Cells).Select(cell => cell.Index));
        Assert.Equal([(9, 500), (509, 500), (1009, 201)], client.Pages);
        Assert.All(client.Pages, page => Assert.True(page.Take <= GridPager.MaxPage));
    }

    [Fact]
    public async Task Photos_without_a_date_are_gathered_under_their_own_label()
    {
        var client = new LibraryClient();
        client.Assets.Add(LibraryClient.Photo(1, new DateTime(2026, 12, 1)));
        client.Assets.Add(LibraryClient.Photo(2));
        client.Assets.Add(LibraryClient.Photo(3));

        var (rows, _) = await GridPager.LoadRowsAsync(client, firstRow: 0, rowCount: 1, columns: 3, PhotoFilter.None, Token);

        Assert.Equal(["December 2026", "No date", null], rows[0].Cells.Select(cell => cell.MonthLabel));
    }

    [Fact]
    public void A_row_is_the_same_row_by_position()
    {
        var comparer = GridRowComparer.Instance;

        Assert.True(comparer.Equals(new GridRow(3, []), new GridRow(3, [new GridCell(0, LibraryClient.Photo(1), null)])));
        Assert.False(comparer.Equals(new GridRow(3, []), new GridRow(4, [])));
        Assert.Equal(comparer.GetHashCode(new GridRow(3, [])), comparer.GetHashCode(new GridRow(3, [])));
    }
}
