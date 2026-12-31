using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using NeonSift.Engine.Data;
using NeonSift.Engine.Volumes;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Ioctl;

namespace NeonSift.Engine.Ingestion;

/// <summary>Being told by the operating system that something under a folder changed. Replaced by a fake in tests.</summary>
internal interface IFolderWatching
{
    /// <summary>
    /// Whether a watch may be kept on a volume. A watch is an open handle on the folder, and an
    /// open handle is what makes Windows refuse to eject a drive; a network share may report
    /// nothing at all. Neither is watched: both are scanned now and then instead.
    /// </summary>
    bool MayBeWatched(VolumeRecord volume);

    /// <summary>
    /// Watches a folder and everything under it until disposed. <paramref name="changed"/> is
    /// called for a change that could add, remove or alter a photo; <paramref name="lost"/> once,
    /// when the watch can no longer be kept. Both come from other threads. Nothing is written.
    /// </summary>
    IFolderWatch Watch(string directory, Action changed, Action lost);
}

/// <summary>A watch that is being kept. Disposing it lets go of the folder.</summary>
internal interface IFolderWatch : IDisposable
{
    /// <summary>
    /// Whether the folder watched is still the one at the path it was opened by. A watch follows
    /// the folder, not its name: when the folder is renamed or moved on its disk Windows reports
    /// nothing, and goes on reporting changes from wherever the folder is now.
    /// </summary>
    bool IsStillThere();
}

/// <summary>The watch Windows offers: <c>ReadDirectoryChangesW</c>, through <see cref="FileSystemWatcher"/>.</summary>
[SupportedOSPlatform("windows5.1.2600")]
internal sealed class WindowsFolderWatching(CatalogOptions options) : IFolderWatching
{
    // The most Windows allows; a flood that overflows it is answered with a scan.
    private const int BufferBytes = 64 * 1024;

    public bool MayBeWatched(VolumeRecord volume) =>
        !volume.IsRemovable && volume.VolumeGuidPath is { } path && IsFixedInPlace(path);

    public IFolderWatch Watch(string directory, Action changed, Action lost)
    {
        // What the engine writes for itself (thumbnails are JPEG files) is no change to the photos,
        // wherever its data folder is: a watched folder may hold it.
        var own = options.DataDirectory;
        var watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = BufferBytes,

            // Not the time of last access: reading a photo, which the engine does, must not look like a change.
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        try
        {
            void OnChange(object sender, FileSystemEventArgs change)
            {
                var from = (change as RenamedEventArgs)?.OldName;
                if (!FolderChange.IsWithin(change.FullPath, own) &&
                    FolderChange.Matters(change.ChangeType, change.Name, from, () => Directory.Exists(change.FullPath)))
                {
                    changed();
                }
            }

            watcher.Created += OnChange;
            watcher.Changed += OnChange;
            watcher.Deleted += OnChange;
            watcher.Renamed += (sender, renamed) => OnChange(sender, renamed);
            watcher.Error += (_, error) =>
            {
                // More changes than the buffer holds: which ones is not known, the watch goes on.
                if (error.GetException() is InternalBufferOverflowException)
                {
                    changed();
                }
                else
                {
                    lost();
                }
            };
            watcher.EnableRaisingEvents = true;
            return new Kept(watcher, directory, Identity(directory));
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
    }

    private sealed class Kept(FileSystemWatcher watcher, string directory, (uint, uint, uint)? identity) : IFolderWatch
    {
        public bool IsStillThere() => identity is not null && Identity(directory) == identity;

        public void Dispose() => watcher.Dispose();
    }

    /// <summary>
    /// Which folder is at a path: the same for a folder under a new name, another for a new folder
    /// under the old one. Null when there is none or it will not say. Opened for no access at all,
    /// for the length of the question.
    /// </summary>
    private static (uint Volume, uint High, uint Low)? Identity(string directory)
    {
        using var folder = new SafeFileHandle(PInvoke.CreateFile(
            directory,
            0,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
            (Windows.Win32.Security.SECURITY_ATTRIBUTES?)null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS,       // what opening a folder takes
            default), ownsHandle: true);
        return !folder.IsInvalid && PInvoke.GetFileInformationByHandle((Windows.Win32.Foundation.HANDLE)folder.DangerousGetHandle(), out var information)
            ? (information.dwVolumeSerialNumber, information.nFileIndexHigh, information.nFileIndexLow)
            : null;
    }

    /// <summary>
    /// False for a disk that can be unplugged while the machine runs (a USB disk says it is a
    /// fixed drive), and for one that will not say. Asking opens the volume for no access at
    /// all, for the length of the question.
    /// </summary>
    private static unsafe bool IsFixedInPlace(string volumeGuidPath)
    {
        // "\\?\Volume{...}\" names the root folder; without the last separator, the volume itself.
        using var volume = new SafeFileHandle(PInvoke.CreateFile(
            volumeGuidPath.TrimEnd('\\'),
            0,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
            (Windows.Win32.Security.SECURITY_ATTRIBUTES?)null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            (FILE_FLAGS_AND_ATTRIBUTES)0,
            default), ownsHandle: true);
        if (volume.IsInvalid)
        {
            return false;
        }

        STORAGE_HOTPLUG_INFO info = default;
        uint returned = 0;
        return PInvoke.DeviceIoControl((Windows.Win32.Foundation.HANDLE)volume.DangerousGetHandle(), PInvoke.IOCTL_STORAGE_GET_HOTPLUG_INFO, null, 0, &info, (uint)sizeof(STORAGE_HOTPLUG_INFO), &returned, null)
            && !info.MediaRemovable && !info.MediaHotplug && !info.DeviceHotplug;
    }
}

/// <summary>Which of the changes Windows reports could change what the library shows.</summary>
internal static class FolderChange
{
    /// <param name="name">The changed file or folder, as reported: relative, and null when Windows gave none.</param>
    /// <param name="from">For a rename, the name before.</param>
    /// <param name="isFolder">Asked only for something that is there and is not a photo by its name.</param>
    public static bool Matters(WatcherChangeTypes change, string? name, string? from, Func<bool> isFolder)
    {
        if (name is null || IsPhoto(name) || (from is not null && IsPhoto(from)))
        {
            return true;
        }

        return change switch
        {
            // Something else was written to (a sidecar, a log), or a folder's own date moved
            // because of a file in it, which is reported by itself.
            WatcherChangeTypes.Changed => false,

            // A folder copied, moved in or renamed is reported alone, with nothing said of its photos.
            WatcherChangeTypes.Created or WatcherChangeTypes.Renamed => isFolder(),

            // Gone: whether it was a folder of photos can no longer be asked. A name that ends
            // like a file's (".tmp", ".xmp") is taken for a file; other programs delete those all
            // day, and a folder so named that was missed is found by the scan every so often.
            _ => !EndsLikeAFile(name),
        };
    }

    /// <summary>Whether a path is a folder or anything under it.</summary>
    public static bool IsWithin(string path, string folder)
    {
        var parent = Path.TrimEndingDirectorySeparator(folder.AsSpan());
        return path.AsSpan().StartsWith(parent, StringComparison.OrdinalIgnoreCase) &&
            (path.Length == parent.Length || path[parent.Length] is '\\' or '/');
    }

    private static bool IsPhoto(string name) => MediaTypes.FromFileName(Path.GetFileName(name.AsSpan())) is not null;

    // One to ten letters after the last dot: "2026.05" and "Trip v1.2" do not, "notes.txt" does.
    private static bool EndsLikeAFile(string name)
    {
        var extension = Path.GetExtension(Path.GetFileName(name.AsSpan()));
        return extension.Length is > 1 and <= 11 && !extension[1..].ContainsAnyExcept(s_letters);
    }

    private static readonly System.Buffers.SearchValues<char> s_letters =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ");
}
