using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;

namespace NeonSift.Benchmarks;

/// <summary>
/// How long the engine takes over what a selection from one photo to another asks of it
/// (#169), in a made-up catalog: where a photo is in the list, the list's mark, the
/// identifiers of a stretch, and the photos a copy is of. Read from the catalog directly: the
/// request and its JSON are not in these figures.
/// </summary>
internal static class SelectionStretches
{
    public static async Task<int> RunAsync(string[] args)
    {
        var count = args is ["--count", var text] ? int.Parse(text, CultureInfo.InvariantCulture) : 100_000;
        var data = Path.Combine(Path.GetTempPath(), $"neonsift-selection-{Guid.NewGuid():N}");
        try
        {
            await using var database = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
            await FilterPages.FillAsync(database, [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()], count);
            var all = database.Read(c => AssetStore.ListIds(c, 0, count));
            var (first, middle, last) = (all[0], all[all.Length / 2], all[^1]);
            var most = Math.Min(50_000, count);
            Console.WriteLine($"{all.Length:N0} photos; milliseconds: median (slowest) of 15");
            Console.WriteLine($"the list's mark:                         {FilterPages.Time(() => database.Read(c => AssetStore.ListMark(c)))}");
            Console.WriteLine($"where the first photo is:                {FilterPages.Time(() => database.Read(c => AssetStore.PlaceOf(c, first)))}");
            Console.WriteLine($"where the middle photo is:               {FilterPages.Time(() => database.Read(c => AssetStore.PlaceOf(c, middle)))}");
            Console.WriteLine($"where the last photo is:                 {FilterPages.Time(() => database.Read(c => AssetStore.PlaceOf(c, last)))}");
            Console.WriteLine($"{most,6:N0} identifiers from the start:      {FilterPages.Time(() => database.Read(c => AssetStore.ListIds(c, 0, most)))}");
            Console.WriteLine($"{most,6:N0} identifiers up to the end:       {FilterPages.Time(() => database.Read(c => AssetStore.ListIds(c, count - most, most)))}");
            Console.WriteLine($"one answer, first photo to last (mark, two places, {most:N0} identifiers, one reading): {FilterPages.Time(() => database.Read(c =>
            {
                using var snapshot = c.BeginTransaction(deferred: true);
                _ = AssetStore.ListMark(c, snapshot);
                _ = AssetStore.PlaceOf(c, first, snapshot);
                _ = AssetStore.PlaceOf(c, last, snapshot);
                return AssetStore.ListIds(c, 0, most, snapshot);
            }))}");
            long[] copied = [.. all.Where((_, index) => index % Math.Max(1, count / 200) == 0).Take(200)];
            Console.WriteLine($"{copied.Length} photos by identifier, from all over: {FilterPages.Time(() => database.Read(c => AssetStore.ListByIds(c, copied)))}");
            Console.WriteLine($"the same, one at a time:                 {FilterPages.Time(() => database.Read(c => copied.Select(id => AssetStore.GetListing(c, id)).ToList()))}");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(data))
            {
                Directory.Delete(data, recursive: true);
            }
        }

        return 0;
    }
}
