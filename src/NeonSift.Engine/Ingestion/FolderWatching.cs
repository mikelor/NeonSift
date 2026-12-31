using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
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
    IDisposable Watch(string directory, Action changed, Action lost);
}

/// <summary>The watch Windows offers: <c>ReadDirectoryChangesW</c>, through <see cref="FileSystemWatcher"/>.</summary>
[SupportedOSPlatform("windows5.1.2600")]
internal sealed class WindowsFolderWatching : IFolderWatching
{
    // The most Windows allows; a flood that overflows it is answered with a scan.
    private const int BufferBytes = 64 * 1024;

    public bool MayBeWatched(VolumeRecord volume) =>
        !volume.IsRemovable && volume.VolumeGuidPath is { } path && IsFixedInPlace(path);

    public IDisposable Watch(string directory, Action changed, Action lost)
    {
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
                if (FolderChange.Matters(change.ChangeType, change.Name, () => Directory.Exists(change.FullPath)))
                {
                    changed();
                }
            }

            watcher.Created += OnChange;
            watcher.Changed += OnChange;
            watcher.Deleted += OnChange;
            watcher.Renamed += (_, _) => changed();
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
            return watcher;
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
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
    /// <param name="isFolder">Asked only for something new that is not a photo by its name.</param>
    public static bool Matters(WatcherChangeTypes change, string? name, Func<bool> isFolder)
    {
        if (name is null || MediaTypes.FromFileName(Path.GetFileName(name.AsSpan())) is not null)
        {
            return true;
        }

        return change switch
        {
            // Something else was written to (a sidecar, a log), or a folder's own date moved
            // because of a file in it, which is reported by itself.
            WatcherChangeTypes.Changed => false,

            // A folder copied or moved in may be reported alone, with nothing said of its photos.
            WatcherChangeTypes.Created => isFolder(),

            // Gone or renamed: whether it was a folder of photos can no longer be asked.
            _ => true,
        };
    }
}
