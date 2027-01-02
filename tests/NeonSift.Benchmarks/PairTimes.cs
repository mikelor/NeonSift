using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Benchmarks;

/// <summary>
/// What RAW+JPEG pairs cost (F2.2, #175), in a made-up catalog in which every JPEG has a RAW
/// beside it: finding the pairs, and the grid, the filters, the counts, albums and tags with
/// that many files behind others. The browse targets of section 5.2 of the design are measured
/// here again. Read from and written to the catalog directly: the request and its JSON are not
/// in these figures. The disk is the one the temporary folder is on.
/// </summary>
internal static class PairTimes
{
    public static async Task<int> RunAsync(string[] args)
    {
        var count = args is ["--count", var text] ? int.Parse(text, CultureInfo.InvariantCulture) : 100_000;
        var data = Path.Combine(Path.GetTempPath(), $"neonsift-pairs-{Guid.NewGuid():N}");
        try
        {
            if (args is ["--before"])
            {
                // The catalog as it was before migration 014, to compare the delete of a drive's files with.
                await using var old = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance, [.. Migrator.Embedded.Take(13)]);
                Guid[] drives = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
                await FilterPages.FillAsync(old, drives, 100_000);
                await old.WriteAsync(AddRaws, CancellationToken.None);
                var before = Stopwatch.StartNew();
                var deleted = await old.WriteDurablyAsync((c, t) => DeleteDrive(c, t, drives[0]), CancellationToken.None);
                Console.WriteLine($"before pairs, delete the {deleted:N0} files of one drive:       {before.Elapsed.TotalMilliseconds:F0}  (once)");

                // And the upgrade itself: migration 014 over the files that are left.
                var files = old.Read(c => (long)c.Command("SELECT COUNT(*) FROM Assets;").ExecuteScalar()!);
                await old.DisposeAsync();
                SqliteConnection.ClearAllPools();
                before.Restart();
                await using var upgraded = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
                Console.WriteLine($"open that catalog of {files:N0} files with migration 014:      {before.Elapsed.TotalMilliseconds:F0}  (once)");
                return 0;
            }

            await using var database = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
            Guid[] volumes = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
            await FilterPages.FillAsync(database, volumes, count);

            // Before there are pairs: the same catalog, to compare with.
            Console.WriteLine($"{count:N0} photos, no pairs; milliseconds, median (slowest) of 15 unless it says once");
            Browse(database, count);
            Console.WriteLine($"look for pairs where there are none:                      {FilterPages.Time(() => database.WriteAsync(PairStore.Refresh, CancellationToken.None).GetAwaiter().GetResult())}");

            // A RAW beside every JPEG, as a camera set to RAW+JPEG leaves them.
            var raws = await database.WriteAsync(AddRaws, CancellationToken.None);

            var watch = Stopwatch.StartNew();
            var paired = await database.WriteDurablyAsync(PairStore.Refresh, CancellationToken.None);
            Console.WriteLine();
            Console.WriteLine($"{count + raws:N0} files, {raws:N0} of them a RAW beside its JPEG");
            Console.WriteLine($"find the {paired:N0} pairs for the first time:                  {watch.Elapsed.TotalMilliseconds:F0}  (once)");
            Console.WriteLine($"look again, nothing changed (after every scan):           {FilterPages.Time(() => database.WriteAsync(PairStore.Refresh, CancellationToken.None).GetAwaiter().GetResult())}");
            Browse(database, count);

            var page = database.Read(c => AssetStore.ListIds(c, 0, 100));
            var all = database.Read(c => AssetStore.ListIds(c, 0, count));
            Console.WriteLine($"the files behind a page of 100 photos:                    {FilterPages.Time(() => database.Read(c => PairStore.FilesBehind(c, page)))}");
            Console.WriteLine($"the files behind 5,000 photos (a batch asked by id):      {FilterPages.Time(() => database.Read(c => PairStore.FilesBehind(c, all.Take(5_000).ToArray())))}");
            Console.WriteLine($"which photos have a RAW behind them (a search's filter):  {FilterPages.Time(() => database.Read(c => PairStore.ShownWithKind(c, [PhotoFilter.AnyRaw])))}");
            Console.WriteLine($"which photo each hidden file is (a search by name):       {FilterPages.Time(() => database.Read(PairStore.ShownFor))}");
            Console.WriteLine($"the status's counts:                                      {FilterPages.Time(() => database.Read(AssetStore.Count))}");

            // Albums and tags hold both files of a pair and count it once.
            var now = DateTimeOffset.UtcNow;
            long[] many = [.. all.Where((_, index) => index % 2 == 0).Take(AlbumPhotosRequest.MaxPhotos)];
            var album = await database.WriteDurablyAsync((c, t) => AlbumStore.Create(c, t, "Pairs", now)!.Value, CancellationToken.None);
            watch.Restart();
            await database.WriteDurablyAsync((c, t) => AlbumStore.Add(c, t, album, many, now), CancellationToken.None);
            Console.WriteLine($"add {many.Length:N0} photos to an album, their RAW files with them:  {watch.Elapsed.TotalMilliseconds:F0}  (once)");
            watch.Restart();
            var tag = (await database.WriteDurablyAsync((c, t) => TagStore.Add(c, t, "pairs", many), CancellationToken.None)).TagId!.Value;
            Console.WriteLine($"tag the same {many.Length:N0}:                                       {watch.Elapsed.TotalMilliseconds:F0}  (once)");
            Console.WriteLine($"the albums with their counts:                             {FilterPages.Time(() => database.Read(c => AlbumStore.List(c)))}");
            Console.WriteLine($"the tags with their counts:                               {FilterPages.Time(() => database.Read(c => TagStore.List(c)))}");
            Console.WriteLine($"the first page of that album:                             {FilterPages.Time(() => database.Read(c => new FilteredLists(database).Page(c, new PhotoFilter(Album: album), 0, 100)))}");
            Console.WriteLine($"the first page of that tag:                               {FilterPages.Time(() => database.Read(c => new FilteredLists(database).Page(c, new PhotoFilter(Tags: [tag]), 0, 100)))}");
            Console.WriteLine($"look again with those 50,000 in an album and under a tag: {FilterPages.Time(() => database.WriteAsync(PairStore.Refresh, CancellationToken.None).GetAwaiter().GetResult())}");
            Console.WriteLine($"of which the sharing of albums and tags:                  {FilterPages.Time(() => database.WriteAsync(PairStore.Share, CancellationToken.None).GetAwaiter().GetResult())}");
            Console.WriteLine($"the photo count of one watched folder:                    {FilterPages.Time(() => database.Read(c => AssetStore.CountUnder(c, volumes[0], @"Users\someone\Pictures")))}");
            watch.Restart();
            await database.WriteDurablyAsync((c, t) => AlbumStore.Remove(c, t, album, many), CancellationToken.None);
            Console.WriteLine($"take them out of the album again:                         {watch.Elapsed.TotalMilliseconds:F0}  (once)");

            // A folder is removed: every row deleted asks which rows were behind it.
            watch.Restart();
            var gone = await database.WriteDurablyAsync((c, t) => DeleteDrive(c, t, volumes[0]), CancellationToken.None);
            Console.WriteLine($"delete the {gone:N0} files of one drive:                       {watch.Elapsed.TotalMilliseconds:F0}  (once)");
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

    private static int AddRaws(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var add = connection.Command(
            """
            INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash,
                                CapturedAt, CameraMake, CameraModel, LensModel, Width, Height, Orientation)
            SELECT VolumeId, substr(RelativePath, 1, length(RelativePath) - 4) || '.CR3', 30000000, FileModifiedUtc, 'raw:cr3', 3, FirstSeenUtc, randomblob(16),
                   CapturedAt, CameraMake, CameraModel, LensModel, Width, Height, Orientation
            FROM Assets WHERE MediaType = 'jpeg';
            """, transaction);
        return add.ExecuteNonQuery();
    }

    private static int DeleteDrive(SqliteConnection connection, SqliteTransaction transaction, Guid drive)
    {
        using var delete = connection.Command("DELETE FROM Assets WHERE VolumeId = @volume;", transaction);
        return delete.With("@volume", drive.ToDbText()).ExecuteNonQuery();
    }

    private static void Browse(CatalogDatabase database, int count)
    {
        var whole = new FilteredLists(database);
        string Page(int skip) => FilterPages.Time(() => database.Read(c => whole.Page(c, PhotoFilter.None, skip, 100)));
        string Filtered(PhotoFilter filter, FilteredLists? kept = null) => FilterPages.Time(() => database.Read(c => (kept ?? new FilteredLists(database)).Page(c, filter, 0, 100)));
        var shown = database.Read(AssetStore.CountAll);
        Console.WriteLine($"a page of the grid with its count ({shown:N0} photos): start {Page(0)}, middle {Page((int)shown / 2)}, end {Page((int)Math.Max(0, shown - 100))}");
        Console.WriteLine($"filter on JPEG, first page:                               {Filtered(new PhotoFilter(FileTypes: ["jpeg"]))}");
        Console.WriteLine($"filter on any RAW, first page:                            {Filtered(new PhotoFilter(FileTypes: [PhotoFilter.AnyRaw]))}");
        Console.WriteLine($"filter on one camera, first page:                         {Filtered(new PhotoFilter(Cameras: ["Canon EOS R5"]))}");
        var kept = new FilteredLists(database);
        database.Read(c => kept.Page(c, new PhotoFilter(FileTypes: [PhotoFilter.AnyRaw]), 0, 100));
        Console.WriteLine($"filter on any RAW, a page again:                          {Filtered(new PhotoFilter(FileTypes: [PhotoFilter.AnyRaw]), kept)}");
        Console.WriteLine($"cameras and file types to choose from:                    {FilterPages.Time(() => database.Read(AssetStore.ListFilterChoices))}");
    }
}
