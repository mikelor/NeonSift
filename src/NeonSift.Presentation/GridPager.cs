using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>One photo's place in the grid.</summary>
/// <param name="Index">Position in the catalog as it is filtered, newest first.</param>
/// <param name="Asset">The photo.</param>
/// <param name="MonthLabel">Set on the first photo of each month, so a long scroll has landmarks.</param>
public sealed record GridCell(int Index, AssetInfo Asset, string? MonthLabel);

/// <summary>One row of the grid.</summary>
public sealed record GridRow(int Index, IReadOnlyList<GridCell> Cells);

/// <summary>A row is the same row when it is at the same place; what it holds may change.</summary>
public sealed class GridRowComparer : IEqualityComparer<GridRow>
{
    public static GridRowComparer Instance { get; } = new();

    public bool Equals(GridRow? x, GridRow? y) => x?.Index == y?.Index;

    public int GetHashCode(GridRow row) => row.Index;
}

/// <summary>
/// Turns "rows 400 to 420 at 9 photos a row" into catalog pages. Kept apart from the
/// component so the arithmetic can be tested without a browser.
/// </summary>
public static class GridPager
{
    /// <summary>The engine's page limit.</summary>
    public const int MaxPage = 500;

    /// <summary>How many rows a catalog of <paramref name="total"/> photos needs.</summary>
    public static int RowCount(long total, int columns) =>
        columns <= 0 || total <= 0 ? 0 : (int)Math.Min(int.MaxValue, (total + columns - 1) / columns);

    /// <summary>Loads whole rows. The last row may be short.</summary>
    /// <returns>The rows, and the catalog's total as of this load.</returns>
    public static async Task<(IReadOnlyList<GridRow> Rows, long Total)> LoadRowsAsync(
        INeonSiftClient client, int firstRow, int rowCount, int columns, PhotoFilter filter, CancellationToken cancellationToken)
    {
        var skip = firstRow * columns;
        var wanted = rowCount * columns;

        // One photo earlier than asked for, to know whether the first one starts a new month.
        var lead = skip > 0 ? 1 : 0;
        var assets = new List<AssetInfo>(wanted + lead);
        long total = 0;

        var position = skip - lead;

        // At least one photo is asked for even when no rows are (a list control measuring
        // itself asks for none): the answer carries the catalog's total, and a caller must
        // never mistake "asked for nothing" for "the catalog is empty".
        var remaining = Math.Max(1, wanted + lead);
        while (remaining > 0)
        {
            var page = await client.GetAssetsAsync(position, Math.Min(remaining, MaxPage), filter, cancellationToken).ConfigureAwait(false);
            total = page.Total;
            assets.AddRange(page.Items);
            if (page.Items.Count == 0)
            {
                break;
            }

            position += page.Items.Count;
            remaining -= page.Items.Count;
        }

        var rows = new List<GridRow>(rowCount);
        var previousMonth = lead == 1 && assets.Count > 0 ? PhotoText.Month(assets[0]) ?? NoDate : null;
        for (var i = lead; i < assets.Count && rows.Count < rowCount; i += columns)
        {
            var cells = new List<GridCell>(columns);
            for (var j = i; j < Math.Min(i + columns, assets.Count); j++)
            {
                var month = PhotoText.Month(assets[j]) ?? NoDate;
                cells.Add(new GridCell(skip + j - lead, assets[j], month == previousMonth ? null : month));
                previousMonth = month;
            }

            rows.Add(new GridRow(firstRow + rows.Count, cells));
        }

        return (rows, total);
    }

    private const string NoDate = "No date";
}
