using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Benchmarks;

/// <summary>
/// How long the file of albums and tags takes (F2.14, #174), in a made-up catalog: writing it,
/// and reading it back in when everything is still there, and when every album and tag is gone.
/// Read from and written to the catalog directly: the request is not in these figures, the JSON
/// has rows of its own. The disk is the one the temporary folder is on.
/// </summary>
internal static class KeepTimes
{
    public static async Task<int> RunAsync(string[] args)
    {
        var count = args is ["--count", var text] ? int.Parse(text, CultureInfo.InvariantCulture) : 100_000;
        var data = Path.Combine(Path.GetTempPath(), $"neonsift-keep-{Guid.NewGuid():N}");
        try
        {
            await using var database = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
            await FilterPages.FillAsync(database, [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()], count);
            var all = database.Read(c => AssetStore.ListIds(c, 0, count));

            // As a person who organizes a lot has it: 500 tags on 100 photos each, one tag on half of
            // everything, 50 albums of 400.
            await database.WriteDurablyAsync(
                (c, t) =>
                {
                    // The made-up drives carry a word where the time they were last seen belongs.
                    using (var seen = c.Command("UPDATE Volumes SET LastSeenUtc = @now;", t))
                    {
                        seen.Parameters.AddWithValue("@now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                        seen.ExecuteNonQuery();
                    }

                    for (var i = 0; i < 500; i++)
                    {
                        TagStore.Add(c, t, $"Word {i}", all.Skip(i * 20 % Math.Max(1, count - 100)).Take(100));
                    }

                    TagStore.Add(c, t, "On half", all.Where((_, index) => index % 2 == 0).Take(TagPhotosRequest.MaxPhotos));
                    for (var i = 0; i < 50; i++)
                    {
                        var album = AlbumStore.Create(c, t, $"Album {i}", DateTimeOffset.UtcNow)!.Value;
                        AlbumStore.Add(c, t, album, [.. all.Skip(i * 997 % Math.Max(1, count - 400)).Take(400)], DateTimeOffset.UtcNow);
                    }

                    return 0;
                }, CancellationToken.None);

            var file = database.Read(c => KeepStore.Export(c, DateTimeOffset.UtcNow));
            Console.WriteLine($"{all.Length:N0} photos; {file.Albums.Count} albums, {file.Tags.Count} tags, {file.Photos.Count:N0} photos in them; milliseconds");
            Console.WriteLine($"gather what the file holds from the catalog:      {FilterPages.Time(() => database.Read(c => KeepStore.Export(c, DateTimeOffset.UtcNow)))}  (median (slowest) of 15, as the next two)");
            var json = JsonSerializer.Serialize(file, NeonSiftJsonContext.Default.KeepFile);
            Console.WriteLine($"write it as JSON ({json.Length / 1024.0 / 1024.0:F1} MB, not indented):           {FilterPages.Time(() => JsonSerializer.Serialize(file, NeonSiftJsonContext.Default.KeepFile))}");
            Console.WriteLine($"read the JSON and check it:                       {FilterPages.Time(() => KeepStore.Problem(JsonSerializer.Deserialize(json, NeonSiftJsonContext.Default.KeepFile)))}");

            var watch = Stopwatch.StartNew();
            var same = await database.WriteDurablyAsync((c, t) => KeepStore.Import(c, t, file, DateTimeOffset.UtcNow), CancellationToken.None);
            Console.WriteLine($"read it in, everything already there:             {watch.Elapsed.TotalMilliseconds:F0}  (once; added {same.Added:N0})");

            var tags = database.Read(c => TagStore.List(c));
            await database.WriteDurablyAsync(
                (c, t) =>
                {
                    foreach (var album in AlbumStore.List(c, t))
                    {
                        AlbumStore.Delete(c, t, album.AlbumId);
                    }

                    foreach (var tag in tags)
                    {
                        TagStore.Delete(c, t, tag.TagId);
                    }

                    return 0;
                }, CancellationToken.None);
            watch.Restart();
            var back = await database.WriteDurablyAsync((c, t) => KeepStore.Import(c, t, file, DateTimeOffset.UtcNow), CancellationToken.None);
            Console.WriteLine($"read it in, every album and tag gone:             {watch.Elapsed.TotalMilliseconds:F0}  (once; made {back.AlbumsMade} albums and {back.TagsMade} tags, added {back.Added:N0}, found {back.Found:N0} of {back.Photos:N0} photos)");

            // As in a catalog made anew whose folders are not added yet: the drives known, no photo of them.
            await database.WriteDurablyAsync(
                (c, t) =>
                {
                    foreach (var sql in new[] { "DELETE FROM Albums;", "DELETE FROM PhotoTags;", "DELETE FROM Tags;", "DELETE FROM Assets;" })
                    {
                        using var command = c.Command(sql, t);
                        command.ExecuteNonQuery();
                    }

                    return MarkedPhotoStore.Reattach(c, t);
                }, CancellationToken.None);
            watch.Restart();
            var early = await database.WriteDurablyAsync((c, t) => KeepStore.Import(c, t, file, DateTimeOffset.UtcNow), CancellationToken.None);
            Console.WriteLine($"read it in, no photo of it in the catalog yet:    {watch.Elapsed.TotalMilliseconds:F0}  (once; {early.Waiting:N0} wait, {early.NotFound:N0} left out)");
            watch.Restart();
            var again = await database.WriteDurablyAsync((c, t) => KeepStore.Import(c, t, file, DateTimeOffset.UtcNow), CancellationToken.None);
            Console.WriteLine($"the same again, all of them waiting:              {watch.Elapsed.TotalMilliseconds:F0}  (once; added {again.Added:N0})");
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
