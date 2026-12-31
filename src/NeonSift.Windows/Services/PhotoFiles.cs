using System.Diagnostics;
using NeonSift.Contracts;
using NeonSift.EngineHost;
using NeonSift.Presentation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace NeonSift.WindowsApp.Services;

/// <summary>
/// The photos' own files, for what Windows does with them: showing one in Explorer, opening
/// it, copying, dragging out. NeonSift itself never changes, moves or deletes one.
/// </summary>
internal sealed class PhotoFiles(Backend backend)
{
    /// <summary>
    /// How many files one copy or drag takes. Each photo's folder is a request of its own
    /// today (about 5 ms); albums will bring one request for many.
    /// </summary>
    public const int Most = 200;

    private const string NotAnswering = "The drive this file is on is not answering. If it is a network drive, check the connection.";

    // A network drive that has just gone away answers nothing for half a minute or more, and
    // the engine has not marked it as away yet. The window must not wait that long.
    private static readonly TimeSpan s_longestLook = TimeSpan.FromSeconds(5);

    /// <summary>Where a photo's file is, or why that cannot be said, in words for a person.</summary>
    public Task<(string? Path, string? Problem)> FindAsync(AssetInfo asset, CancellationToken cancellationToken) => FindAsync(asset.AssetId, cancellationToken);

    /// <summary>The same for a file by its identifier: the RAW of a pair is a file the grid has no photo for.</summary>
    public async Task<(string? Path, string? Problem)> FindAsync(long assetId, CancellationToken cancellationToken)
    {
        try
        {
            var volumes = await backend.Client.GetVolumesAsync(cancellationToken);
            if (await backend.Client.GetAssetAsync(assetId, cancellationToken) is not { } detail)
            {
                return (null, "This file is no longer in the catalog.");
            }

            if (LibraryText.PathOf(detail, volumes) is not { } path)
            {
                return (null, $"Connect {PhotoText.VolumeName(detail)} to get at this file.");
            }

            // A full local or share path and nothing else: it may become part of a command line.
            if (RevealPaths.Normalize(path) is not { } full)
            {
                return (null, "That is not a path Windows can be shown.");
            }

            // Never on the window's own thread: this is the one place the app itself touches the drive.
            var there = await Task.Run(() => File.Exists(full), cancellationToken).WaitAsync(s_longestLook, cancellationToken);
            return there ? (full, null) : (null, "The file is not there any more. It may have been moved or renamed since the last scan.");
        }
        catch (TimeoutException)
        {
            return (null, NotAnswering);
        }
        catch (Exception ex) when (Retries.IsPassing(ex, cancellationToken))
        {
            return (null, $"The engine is not answering: {ex.Message}");
        }
    }

    /// <summary>Opens the photo's folder in Explorer with the file selected. Null when it did, otherwise why not.</summary>
    public Task<string?> RevealAsync(AssetInfo asset, CancellationToken cancellationToken) => RevealAsync(asset.AssetId, cancellationToken);

    /// <summary>The same for one file of a photo, by its identifier.</summary>
    public async Task<string?> RevealAsync(long assetId, CancellationToken cancellationToken)
    {
        var (path, problem) = await FindAsync(assetId, cancellationToken);
        if (path is null)
        {
            return problem;
        }

        try
        {
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            backend.Note("Explorer could not be started to show a file", ex);
            return "Explorer could not be opened.";
        }
    }

    /// <summary>Opens the original in the program Windows opens such files with. Null when it did, otherwise why not.</summary>
    public async Task<string?> OpenAsync(AssetInfo asset, CancellationToken cancellationToken)
    {
        var (path, problem) = await FindAsync(asset, cancellationToken);
        if (path is null)
        {
            return problem;
        }

        try
        {
            // Windows looks at the file to find its program, which can take long on a network drive.
            await Task.Run(() => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(), cancellationToken);
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            backend.Note("A photo could not be opened in its own program", ex);
            return "Windows has no program set to open this kind of file.";
        }
    }

    /// <summary>The files of some photos, as Windows takes them on the clipboard or in a drag. Those that cannot be reached are left out.</summary>
    public async Task<List<IStorageItem>> FilesAsync(IEnumerable<AssetInfo> assets, CancellationToken cancellationToken)
    {
        var files = new List<IStorageItem>();
        foreach (var asset in assets.Take(Most))
        {
            var (path, problem) = await FindAsync(asset, cancellationToken);
            if (problem == NotAnswering)
            {
                break;      // the others are on the same drive, as a rule: not five seconds for each
            }

            if (path is not null)
            {
                files.Add(await StorageFile.GetFileFromPathAsync(path));
            }
        }

        return files;
    }

    /// <summary>Puts the photos' files on the clipboard, to paste in Explorer or another program. Says what it did.</summary>
    public async Task<string> CopyAsync(IReadOnlyList<AssetInfo> assets, int asked, CancellationToken cancellationToken)
    {
        var files = await FilesAsync(assets, cancellationToken);
        if (files.Count == 0)
        {
            return asked == 1 ? "The file cannot be reached, so it was not copied." : "None of the files can be reached, so nothing was copied.";
        }

        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetStorageItems(files, readOnly: true);
        Clipboard.SetContent(package);
        return CopiedText.For(files.Count, asked, Most);
    }
}
