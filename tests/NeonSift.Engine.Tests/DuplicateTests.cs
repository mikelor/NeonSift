using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>Files whose contents are identical, planted in a folder, scanned, and listed through the API.</summary>
public sealed class DuplicateTests : IAsyncDisposable
{
    private readonly EngineFactory _factory = new();
    private readonly TempFolder _photos = new("neonsift-copies");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        _photos.Dispose();
    }

    // Waits for the groups, not only for the files: a file is listed before it is hashed.
    private async Task<INeonSiftClient> ScanAsync(int files, int groups)
    {
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        await WaitForAsync(client, files);
        await WaitUntilAsync(async () => (await client.GetDuplicatesAsync(cancellationToken: Token)).TotalGroups == groups);
        return client;
    }

    private static async Task WaitForAsync(INeonSiftClient client, int files)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!(await client.GetIngestionStatusAsync(timeout.Token) is Idle idle && idle.Assets == files))
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    // Where each file is, within the folder that is watched. The engine gives a folder relative to its volume.
    private string[] Places(DuplicateGroup group)
    {
        var watched = _photos.Path[Path.GetPathRoot(_photos.Path)!.Length..];
        return [.. group.Copies.Select(copy => Path.GetRelativePath(watched, Path.Combine(copy.Folder, copy.Asset.FileName)))];
    }

    [Fact]
    public async Task A_planted_set_of_copies_is_listed_exactly_with_where_each_is_and_the_space_the_extras_take()
    {
        // Three of one file, two of a larger one, and files that are nobody's copy.
        _photos.WriteFile("a.jpg", seed: 1, size: 1000);
        _photos.WriteFile(@"copies\a too.jpg", seed: 1, size: 1000);
        _photos.WriteFile(@"deep\er\a.jpg", seed: 1, size: 1000);
        _photos.WriteFile("b.jpg", seed: 2, size: 5000);
        _photos.WriteFile(@"copies\b.png", seed: 2, size: 5000);        // the name and its ending do not matter: the bytes do
        _photos.WriteFile("alone.jpg", seed: 3, size: 1000);
        _photos.WriteFile("same start.jpg", seed: 1, size: 999);        // one byte short of a.jpg: not a copy

        var client = await ScanAsync(7, groups: 2);
        var page = await client.GetDuplicatesAsync(cancellationToken: Token);

        Assert.Equal((2L, 0, 3L, 7000L), (page.TotalGroups, page.Skip, page.ExtraFiles, page.ExtraBytes));
        Assert.Equal(2, page.Groups.Count);

        // The group whose extra copies take the most space is first: one extra of 5000 against two of 1000.
        Assert.Equal(5000, page.Groups[0].FileSizeBytes);
        Assert.Equal(["b.jpg", @"copies\b.png"], Places(page.Groups[0]).Order(StringComparer.Ordinal));
        Assert.Equal(1000, page.Groups[1].FileSizeBytes);
        Assert.Equal(["a.jpg", @"copies\a too.jpg", @"deep\er\a.jpg"], Places(page.Groups[1]).Order(StringComparer.Ordinal));

        Assert.All(page.Groups.SelectMany(group => group.Copies), copy =>
        {
            Assert.True(copy.Asset.IsVolumeOnline);
            Assert.False(copy.Asset.IsMissing);
            Assert.NotNull(copy.FileModifiedUtc);
            Assert.InRange(copy.FileModifiedUtc.Value, DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddMinutes(1));
        });

        // The folder is the file's own, within the folder that is watched.
        Assert.EndsWith(@"deep\er", page.Groups[1].Copies.Single(copy => copy.Folder.Contains("deep", StringComparison.Ordinal)).Folder, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Groups_are_paged_and_a_page_past_the_end_is_empty_with_the_same_totals()
    {
        for (var i = 1; i <= 5; i++)
        {
            _photos.WriteFile($"{i}.jpg", seed: i, size: 100 * i);
            _photos.WriteFile($@"copy\{i}.jpg", seed: i, size: 100 * i);
        }

        var client = await ScanAsync(10, groups: 5);
        var first = await client.GetDuplicatesAsync(take: 2, cancellationToken: Token);
        var second = await client.GetDuplicatesAsync(skip: 2, take: 2, cancellationToken: Token);
        var last = await client.GetDuplicatesAsync(skip: 4, take: 2, cancellationToken: Token);
        var past = await client.GetDuplicatesAsync(skip: 40, cancellationToken: Token);

        Assert.Equal([500L, 400L], first.Groups.Select(group => group.FileSizeBytes));
        Assert.Equal([300L, 200L], second.Groups.Select(group => group.FileSizeBytes));
        Assert.Equal([100L], last.Groups.Select(group => group.FileSizeBytes));
        Assert.Empty(past.Groups);
        Assert.All([first, second, last, past], page => Assert.Equal((5L, 5L, 1500L), (page.TotalGroups, page.ExtraFiles, page.ExtraBytes)));
        Assert.Equal(2, second.Skip);
    }

    [Fact]
    public async Task Pages_of_one_list_share_a_revision_and_a_change_to_the_ranking_between_two_pages_shows_in_it()
    {
        for (var i = 1; i <= 3; i++)
        {
            _photos.WriteFile($"{i}.jpg", seed: i, size: 100 * i);
            _photos.WriteFile($@"copy\{i}.jpg", seed: i, size: 100 * i);
        }

        var client = await ScanAsync(6, groups: 3);
        var first = await client.GetDuplicatesAsync(take: 2, cancellationToken: Token);
        var same = await client.GetDuplicatesAsync(skip: 2, take: 2, cancellationToken: Token);
        Assert.NotEmpty(first.Revision);
        Assert.Equal(first.Revision, same.Revision);

        // A new largest group: every group moves down a place, so a page at offset 2 now
        // begins with the group that ended the first page. Without the revision that is a repeat.
        _photos.WriteFile("big.jpg", seed: 9, size: 9000);
        _photos.WriteFile(@"copy\big.jpg", seed: 9, size: 9000);
        await client.StartScanAsync(Token);
        await WaitUntilAsync(async () => (await client.GetDuplicatesAsync(cancellationToken: Token)).TotalGroups == 4);

        var after = await client.GetDuplicatesAsync(skip: 2, take: 2, cancellationToken: Token);
        Assert.Equal(first.Groups[^1].FileSizeBytes, after.Groups[0].FileSizeBytes);      // the repeat a list must not show
        Assert.NotEqual(first.Revision, after.Revision);

        // One group goes and another of the same size and number comes: the totals are as they were, the revision is not.
        File.Delete(_photos.Combine(@"copy\1.jpg"));
        _photos.WriteFile("other.jpg", seed: 7, size: 100);
        _photos.WriteFile(@"copy\other.jpg", seed: 7, size: 100);
        await client.StartScanAsync(Token);
        await WaitUntilAsync(async () => (await client.GetDuplicatesAsync(cancellationToken: Token)).Revision is var now && now != after.Revision
            && (await client.GetDuplicatesAsync(cancellationToken: Token)).TotalGroups == 4);
        var swapped = await client.GetDuplicatesAsync(cancellationToken: Token);
        Assert.Equal((after.TotalGroups, after.ExtraFiles, after.ExtraBytes), (swapped.TotalGroups, swapped.ExtraFiles, swapped.ExtraBytes));
        Assert.NotEqual(after.Revision, swapped.Revision);
    }

    [Fact]
    public async Task A_copy_that_has_gone_from_its_drive_no_longer_counts()
    {
        _photos.WriteFile("a.jpg", seed: 1);
        var copy = _photos.WriteFile(@"copies\a.jpg", seed: 1);
        _photos.WriteFile("b.jpg", seed: 2);
        _photos.WriteFile(@"copies\b.jpg", seed: 2);
        _photos.WriteFile(@"more\b.jpg", seed: 2);

        var client = await ScanAsync(5, groups: 2);

        File.Delete(copy);
        File.Delete(_photos.Combine(@"more\b.jpg"));
        await client.StartScanAsync(Token);
        await WaitUntilAsync(async () => (await client.GetDuplicatesAsync(cancellationToken: Token)).TotalGroups == 1);

        // a.jpg is one file now, so no group. b.jpg is still two, and the one that went is not listed among them.
        var page = await client.GetDuplicatesAsync(cancellationToken: Token);
        var group = Assert.Single(page.Groups);
        Assert.Equal(["b.jpg", @"copies\b.jpg"], Places(group).Order(StringComparer.Ordinal));
        Assert.Equal((1L, 4096L), (page.ExtraFiles, page.ExtraBytes));
    }

    [Fact]
    public async Task Empty_files_are_not_copies_of_each_other()
    {
        _photos.WriteFile("empty one.jpg", seed: 1, size: 0);
        _photos.WriteFile("empty two.jpg", seed: 2, size: 0);
        _photos.WriteFile("real.jpg", seed: 3);
        _photos.WriteFile("real again.jpg", seed: 3);       // so that there is a group to wait for: the files have been hashed by then

        var client = await ScanAsync(4, groups: 1);
        var page = await client.GetDuplicatesAsync(cancellationToken: Token);

        Assert.Equal(["real again.jpg", "real.jpg"], Places(Assert.Single(page.Groups)).Order(StringComparer.Ordinal));
        Assert.Equal((1L, 1L, 4096L), (page.TotalGroups, page.ExtraFiles, page.ExtraBytes));
    }

    [Fact]
    public async Task Copies_on_a_drive_that_is_away_are_still_listed_and_say_so()
    {
        _photos.WriteFile("a.jpg", seed: 1);
        _photos.WriteFile(@"copies\a.jpg", seed: 1);
        var client = await ScanAsync(2, groups: 1);

        _factory.Probe.Online = false;
        await WaitUntilAsync(async () => (await client.GetVolumesAsync(Token)).All(volume => !volume.IsOnline));

        var group = Assert.Single((await client.GetDuplicatesAsync(cancellationToken: Token)).Groups);
        Assert.Equal(2, group.Copies.Count);
        Assert.All(group.Copies, copy => Assert.False(copy.Asset.IsVolumeOnline));
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> done)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await done())
        {
            await Task.Delay(50, timeout.Token);
        }
    }
}
