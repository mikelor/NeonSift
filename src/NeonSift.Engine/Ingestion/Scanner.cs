using System.IO.Enumeration;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// The Discover and Stat stages: walks a watched folder and brings the catalog in line with
/// what is on disk, using only directory listings. No file is opened here.
/// </summary>
internal sealed partial class Scanner(CatalogDatabase database, CatalogOptions options, TimeProvider time, ILogger<Scanner> logger)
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
        Func<bool> volumeStillMounted,
        CancellationToken cancellationToken)
    {
        var directory = Path.Join(mountPath, relativeRoot);
        var known = database.Read(connection => AssetStore.LoadUnder(connection, volumeId, relativeRoot));

        var upserts = new List<FoundFile>(BatchSize);
        var restored = new List<long>();

        // Folders that exist but could not be listed. What the catalog holds under them was
        // not looked at, so it must not be taken for deleted.
        var unlisted = new List<string>();

        // Walked folder by folder, not with RecurseSubdirectories, so that a folder that
        // cannot be listed is known by name.
        var pending = new Stack<string>();
        pending.Push(directory);

        try
        {
            while (pending.TryPop(out var current))
            {
                try
                {
                    foreach (var entry in Enumerate(current))
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        if (entry.IsDirectory)
                        {
                            // The engine's own folder, when a watched folder holds it: its thumbnails are not photos.
                            if (!FolderChange.IsWithin(entry.FullPath, options.DataDirectory))
                            {
                                pending.Push(entry.FullPath);
                            }

                            continue;
                        }

                        var relativePath = entry.FullPath[mountPath.Length..];
                        counters.AddDiscovered();

                        if (known.Remove(relativePath, out var existing))
                        {
                            var unchanged = existing.FileSizeBytes == entry.Length && existing.FileModifiedUtc == entry.ModifiedUtc;
                            if (entry.IsCloudOnly || unchanged)
                            {
                                // A cloud placeholder is left as it is whatever its size says:
                                // reading it would download it. Either way the file is here.
                                if (entry.IsCloudOnly)
                                {
                                    counters.AddCloudOnly();
                                }
                                else
                                {
                                    counters.AddUnchanged();
                                }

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

                        upserts.Add(new FoundFile(relativePath, entry.Length, entry.ModifiedUtc, entry.MediaType!));
                        if (upserts.Count == BatchSize)
                        {
                            await FlushAsync(volumeId, upserts, emit, cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    // One folder we may not list is skipped, not fatal.
                    unlisted.Add(current[mountPath.Length..]);
                    LogFolderNotListed(current[mountPath.Length..]);
                }
                catch (DirectoryNotFoundException) when (!ReferenceEquals(current, directory))
                {
                    // A subfolder removed while the walk was under way: its files are gone.
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            // The volume is mounted but the watched folder is gone: everything under it is missing.
            LogRootFolderGone(relativeRoot);
        }
        catch (IOException ex)
        {
            // The walk itself failed, most likely because the drive went away. What was found
            // so far is kept; nothing is marked missing on the strength of half a listing.
            LogWalkFailed(ex, relativeRoot);
            await FlushAsync(volumeId, upserts, emit, cancellationToken).ConfigureAwait(false);
            return false;
        }

        await FlushAsync(volumeId, upserts, emit, cancellationToken).ConfigureAwait(false);

        // An unplugged drive can look exactly like an emptied folder ("path not found", or a
        // listing that just ends). Files are only missing if the volume is still there.
        if (!volumeStillMounted())
        {
            LogVolumeWentAway(relativeRoot);
            return false;
        }

        var missing = known
            .Where(pair => !pair.Value.IsMissing && !IsUnder(pair.Key, unlisted))
            .Select(pair => (pair.Value.AssetId, pair.Key))
            .ToList();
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

    private static bool IsUnder(string relativePath, List<string> folders)
    {
        foreach (var folder in folders)
        {
            if (folder.Length == 0 ||
                (relativePath.Length > folder.Length &&
                 relativePath[folder.Length] == Path.DirectorySeparatorChar &&
                 relativePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The supported files and the subfolders to enter, directly inside one folder.</summary>
    private static FileSystemEnumerable<Entry> Enumerate(string directory) =>
        new(
            directory,
            (ref FileSystemEntry entry) => entry.IsDirectory
                ? new Entry(entry.ToFullPath(), 0, string.Empty, null, false, IsDirectory: true)
                : new Entry(
                    entry.ToFullPath(),
                    entry.Length,
                    entry.LastWriteTimeUtc.ToDbText(),
                    MediaTypes.FromFileName(entry.FileName),
                    (entry.Attributes & CloudOnly) != 0,
                    IsDirectory: false),
            new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = false,      // the caller needs to know which folder it was
                AttributesToSkip = FileAttributes.None,
                ReturnSpecialDirectories = false,
            })
        {
            // Junctions and symbolic links can loop or leave the watched folder; system folders
            // are the recycle bin and "System Volume Information".
            ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory
                ? (entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) == 0
                : MediaTypes.FromFileName(entry.FileName) is not null,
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Folder '{RelativeFolder}' cannot be listed; its catalog entries are left as they are")]
    private partial void LogFolderNotListed(string relativeFolder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The volume holding '{RelativeRoot}' went away during the walk; nothing is marked missing")]
    private partial void LogVolumeWentAway(string relativeRoot);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Walking watched folder '{RelativeRoot}' stopped early")]
    private partial void LogWalkFailed(Exception exception, string relativeRoot);

    private readonly record struct Entry(
        string FullPath, long Length, string ModifiedUtc, string? MediaType, bool IsCloudOnly, bool IsDirectory);
}
