using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Benchmarks;

/// <summary>
/// How long tags take in the engine (F2.13, #172), in a made-up catalog: putting a tag on many
/// photos at once, the list of tags with their counts, the tags of a selection, and a tag as a
/// filter. Read from and written to the catalog directly: the request and its JSON are not in
/// these figures. The disk is the one the temporary folder is on.
/// </summary>
internal static class TagTimes
{
    public static async Task<int> RunAsync(string[] args)
    {
        var count = args is ["--count", var text] ? int.Parse(text, CultureInfo.InvariantCulture) : 100_000;
        var data = Path.Combine(Path.GetTempPath(), $"neonsift-tags-{Guid.NewGuid():N}");
        try
        {
            await using var database = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
            await FilterPages.FillAsync(database, [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()], count);
            var all = database.Read(c => AssetStore.ListIds(c, 0, count));
            Console.WriteLine($"{all.Length:N0} photos; milliseconds");

            // Each once, a tag of its own, every photo marked for the first time: the dearest case.
            long big = 0, small = 0;
            long[] most = [];
            foreach (var many in new[] { 200, 5_000, Math.Min(TagPhotosRequest.MaxPhotos, count) })
            {
                long[] photos = [.. all.Where((_, index) => index % (count / many) == 0).Take(many)];
                var watch = Stopwatch.StartNew();
                var tag = (await database.WriteDurablyAsync((c, t) => TagStore.Add(c, t, $"Tag of {many}", photos), CancellationToken.None)).TagId!.Value;
                Console.WriteLine($"put a new tag on {photos.Length,6:N0} photos, one request:          {watch.Elapsed.TotalMilliseconds:F0}  (once)");
                (small, big, most) = (small == 0 ? tag : small, tag, photos);
                if (many != 5_000)
                {
                    watch.Restart();
                    await database.WriteDurablyAsync((c, t) => TagStore.Add(c, t, $"Tag of {many}", photos), CancellationToken.None);
                    Console.WriteLine($"the same {photos.Length,6:N0} again, all have it already:          {watch.Elapsed.TotalMilliseconds:F0}  (once)");
                }
            }

            // Many tags, as a person who tags a lot has them: 500, each on 100 photos, a photo with up to five.
            await database.WriteDurablyAsync(
                (c, t) =>
                {
                    for (var i = 0; i < 500; i++)
                    {
                        TagStore.Add(c, t, $"Word {i}", all.Skip(i * 20 % Math.Max(1, count - 100)).Take(100));
                    }

                    return 0;
                }, CancellationToken.None);

            var tags = database.Read(c => TagStore.List(c));
            Console.WriteLine($"list {tags.Count} tags (one on {tags.Max(tag => tag.Photos):N0}, most on 100), with counts:   {FilterPages.Time(() => database.Read(c => TagStore.List(c)))}  (median (slowest) of 15, as below)");
            Console.WriteLine($"one tag on 50,000 with its count:                         {FilterPages.Time(() => database.Read(c => TagStore.Get(c, big)))}");
            Console.WriteLine($"the tag of a name, as every add and rename looks:         {FilterPages.Time(() => database.Read(c => TagStore.Named(c, "word 499")))}");
            Console.WriteLine($"the tags of one photo:                                    {FilterPages.Time(() => database.Read(c => TagStore.OfAsset(c, all[0])))}");
            Console.WriteLine($"the tags of a selection of 200:                           {FilterPages.Time(() => database.Read(c => TagStore.Of(c, all.Take(200))))}");
            Console.WriteLine($"the tags of a selection of {most.Length:N0}:                        {FilterPages.Time(() => database.Read(c => TagStore.Of(c, most)))}");
            Console.WriteLine($"the first page of the photos with the tag on 200:         {FilterPages.Time(() => database.Read(c => new FilteredLists(database).Page(c, new PhotoFilter(Tags: [small]), 0, 100)))}");
            Console.WriteLine($"the first page of the photos with the tag on 50,000:      {FilterPages.Time(() => database.Read(c => new FilteredLists(database).Page(c, new PhotoFilter(Tags: [big]), 0, 100)))}");
            var kept = new FilteredLists(database);
            database.Read(c => kept.Page(c, new PhotoFilter(Tags: [big]), 0, 100));
            Console.WriteLine($"a later page of them:                                     {FilterPages.Time(() => database.Read(c => kept.Page(c, new PhotoFilter(Tags: [big]), 25_000, 100)))}");
            var camera = database.Read(AssetStore.ListFilterChoices).Cameras[0];
            Console.WriteLine($"the tag on 50,000 and one camera, first page:             {FilterPages.Time(() => database.Read(c => new FilteredLists(database).Page(c, new PhotoFilter(Cameras: [camera], Tags: [big]), 0, 100)))}");
            Console.WriteLine($"three tags at once, first page:                           {FilterPages.Time(() => database.Read(c => new FilteredLists(database).Page(c, new PhotoFilter(Tags: [small, big, tags[0].TagId]), 0, 100)))}");
            Console.WriteLine($"which photos a search with the tag on 50,000 may return:  {FilterPages.Time(() => database.Read(c => TagStore.AssetIds(c, [big])))}");

            var taken = Stopwatch.StartNew();
            await database.WriteDurablyAsync((c, t) => TagStore.Rename(c, t, big, "Another name"), CancellationToken.None);
            Console.WriteLine($"rename the tag on 50,000:                                 {taken.Elapsed.TotalMilliseconds:F0}  (once)");
            taken.Restart();
            await database.WriteDurablyAsync((c, t) => TagStore.Remove(c, t, big, most.Take(most.Length / 2)), CancellationToken.None);
            Console.WriteLine($"take the tag off {most.Length / 2:N0} of its photos:                      {taken.Elapsed.TotalMilliseconds:F0}  (once)");
            taken.Restart();
            await database.WriteDurablyAsync((c, t) => TagStore.Delete(c, t, big), CancellationToken.None);
            Console.WriteLine($"remove the tag from the {most.Length - (most.Length / 2):N0} it is still on:              {taken.Elapsed.TotalMilliseconds:F0}  (once)");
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
