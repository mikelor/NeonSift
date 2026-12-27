using System.IO.Enumeration;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// The Discover and Stat stages: walks a watched folder and brings the catalog in line with
/// what is on disk, using only directory listings. No file is opened here.
/// </summary>
internal sealed partial class Scanner(CatalogDatabase database, TimeProvider time, ILogger<Scanner> logger)
{
    private const int BatchSize = 500;

    // FILE_ATTRIBUTE_RECALL_ON_OPEN and FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS: cloud placeholders
    // (OneDrive Files On-Demand and similar). Reading one makes the sync client download it.
    private const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x0004_0000 | (FileAttributes)0x0040_0000;

    /// <summary>
    /// Scans one watched folder. New and changed assets are passed to <paramref name="emit"/>
    /// as soon as they are stored, so later stages can start before the walk ends.
    /// </summary>
    /// <returns>False when the walk broke off (for example the drive was unplugged); nothing is marked missing then.</returns>
    public async Task<bool> ScanRootAsync(
        Guid volumeId,
        string mountPath,
        string relativeRoot,
        IngestionCounters counters,
        Func<long, CancellationToken, ValueTask> emit,
        CancellationToken cancellationToken)
    {
        var directory = Path.Join(mountPath, relativeRoot);
        var known = database.Read(connection => AssetStore.LoadUnder(connection, volumeId, relativeRoot));

        var upserts = new List<FoundFile>(BatchSize);
        var restored = new List<long>();

        try
        {
            foreach (var entry in Enumerate(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var relativePath = entry.FullPath[mountPath.Length..];
                counters.AddDiscovered();

                if (known.Remove(relativePath, out var existing))
                {
                    if (entry.IsCloudOnly)
                    {
                        // Still there; leave the catalog entry as it is.
                        counters.AddCloudOnly();
                        continue;
                    }

                    if (existing.FileSizeBytes == entry.Length && existing.FileModifiedUtc == entry.ModifiedUtc)
                    {
                        counters.AddUnchanged();
                        if (existing.IsMissing)
                        {
                            counters.AddRestored();
                            restored.Add(existing.AssetId);
                        }

                        continue;
                    }

                    counters.AddChanged();
                }
                else if (entry.IsCloudOnly)
                {
                    counters.AddCloudOnly();
                    continue;
                }
                else
                {
                    counters.AddAdded();
                }

                upserts.Add(new FoundFile(relativePath, entry.Length, entry.ModifiedUtc, entry.MediaType));
                if (upserts.Count == BatchSize)
                {
                    await FlushAsync(volumeId, upserts, emit, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            // The volume is mounted but the watched folder is gone: everything under it is missing.
            LogRootFolderGone(relativeRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The walk itself failed, most likely because the drive went away. What was found
            // so far is kept; nothing is marked missing on the strength of half a listing.
            LogWalkFailed(ex, relativeRoot);
            await FlushAsync(volumeId, upserts, emit, cancellationToken).ConfigureAwait(false);
            return false;
        }

        await FlushAsync(volumeId, upserts, emit, cancellationToken).ConfigureAwait(false);

        var missing = known.Where(pair => !pair.Value.IsMissing).Select(pair => (pair.Value.AssetId, pair.Key)).ToList();
        if (restored.Count > 0 || missing.Count > 0)
        {
            var marked = await database.WriteAsync(
                (connection, transaction) =>
                {
                    AssetStore.MarkFound(connection, transaction, restored);
                    return AssetStore.MarkMissing(connection, transaction, missing);
                },
                cancellationToken).ConfigureAwait(false);
            counters.AddMissing(marked);
        }

        return true;
    }

    private static FileSystemEnumerable<Entry> Enumerate(string directory) =>
        new(
            directory,
            (ref FileSystemEntry entry) => new Entry(
                entry.ToFullPath(),
                entry.Length,
                entry.LastWriteTimeUtc.ToDbText(),
                MediaTypes.FromFileName(entry.FileName)!,
                (entry.Attributes & CloudOnly) != 0),
            new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,       // a folder we may not list is skipped, not fatal
                AttributesToSkip = FileAttributes.None,
                ReturnSpecialDirectories = false,
            })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                !entry.IsDirectory && MediaTypes.FromFileName(entry.FileName) is not null,

            // Junctions and symbolic links can loop or leave the watched folder; system folders
            // are the recycle bin and "System Volume Information".
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                (entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) == 0,
        };

    private async Task FlushAsync(
        Guid volumeId, List<FoundFile> upserts, Func<long, CancellationToken, ValueTask> emit, CancellationToken cancellationToken)
    {
        if (upserts.Count == 0)
        {
            return;
        }

        var batch = upserts.ToArray();
        upserts.Clear();

        var now = time.GetUtcNow();
        var ids = await database.WriteAsync(
            (connection, transaction) => AssetStore.Upsert(connection, transaction, volumeId, batch, now),
            cancellationToken).ConfigureAwait(false);

        foreach (var id in ids)
        {
            await emit(id, cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Watched folder '{RelativeRoot}' no longer exists on its volume")]
    private partial void LogRootFolderGone(string relativeRoot);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Walking watched folder '{RelativeRoot}' stopped early")]
    private partial void LogWalkFailed(Exception exception, string relativeRoot);

    private readonly record struct Entry(string FullPath, long Length, string ModifiedUtc, string MediaType, bool IsCloudOnly);
}
