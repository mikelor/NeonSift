using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace NeonSift.Engine.Inference.Fetch;

/// <summary>The model could not be fetched. The message is for the person at the computer.</summary>
internal sealed class ModelFetchException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Downloads the files a <see cref="ModelSource"/> names into a models folder. Nothing is
/// put in place before its SHA-256 has been checked, a download that stopped half way is
/// carried on from where it stopped, and the requests carry nothing but the address asked
/// for: no cookie, no account, nothing about the catalog.
/// </summary>
internal sealed class ModelFetcher : IDisposable
{
    /// <summary>Kept beside the model while it is being fetched; removed when it is in place.</summary>
    public const string WorkFolder = ".download";

    // Room for the file system's own needs on top of the bytes that will be written.
    private const long SpareBytes = 64L * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly TimeSpan _stallAfter;

    /// <param name="handler">Sends the requests; tests pass one that answers from memory.</param>
    /// <param name="stallAfter">How long a server may send nothing before the download is given up.</param>
    public ModelFetcher(HttpMessageHandler? handler = null, TimeSpan? stallAfter = null)
    {
        // Redirects are followed, a few and only to HTTPS (.NET never follows one from HTTPS
        // to HTTP): Hugging Face answers with the address of the file on its own content
        // network. Whatever host ends up sending, the bytes are held to the hash in the build.
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            MaxAutomaticRedirections = 5,
        })
        {
            // A gigabyte takes as long as it takes; what is watched is whether bytes keep coming.
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NeonSift", null));
        _stallAfter = stallAfter ?? TimeSpan.FromSeconds(60);
    }

    /// <summary>The free bytes on the drive a folder is on; null when that cannot be asked. Tests play a full drive with it.</summary>
    public Func<string, long?> FreeSpace { get; init; } = static directory =>
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // shortcut: a network share has no drive to ask, so there is no check before the
            // download. Running out is then reported when it happens, and the archive stays
            // in the work folder for the next try or for the person to delete.
            return null;
        }
    };

    public void Dispose() => _http.Dispose();

    /// <summary>Fetches whatever of <paramref name="source"/> is not yet in <paramref name="directory"/>.</summary>
    /// <exception cref="ModelFetchException">It could not be fetched; the message says why.</exception>
    public async Task FetchAsync(ModelSource source, string directory, IProgress<double> progress, CancellationToken cancellationToken)
    {
        try
        {
            await FetchCoreAsync(source, directory, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModelFetchException($"The models folder could not be written to: {ex.Message}", ex);
        }
    }

    private async Task FetchCoreAsync(ModelSource source, string directory, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var work = Path.Combine(directory, WorkFolder);
        Directory.CreateDirectory(work);

        var files = source.Files.Where(file => !InPlace(directory, file.Path, file.Bytes)).ToList();
        var entries = source.Archive.Entries.Where(entry => !InPlace(directory, entry.Path, entry.Bytes)).ToList();
        var archive = Path.Combine(work, Path.GetFileName(source.Archive.Url.LocalPath) + ".part");

        // Downloaded bytes and unpacked bytes both count: unpacking a gigabyte is not instant.
        var toDownload = files.Sum(file => file.Bytes) + (entries.Count > 0 ? source.Archive.Bytes : 0);
        var toUnpack = entries.Sum(entry => entry.Bytes);
        var tally = new Tally(toDownload + toUnpack, progress);

        CheckRoom(directory, toDownload + toUnpack - Have(archive, source.Archive.Bytes));

        // The small files first: a server that says no says it before the gigabyte, not after.
        foreach (var file in files)
        {
            var part = Path.Combine(work, Path.GetFileName(file.Path) + ".part");
            await DownloadAsync(file.Url, part, file.Bytes, tally, cancellationToken).ConfigureAwait(false);

            string hash;
            await using (var arrived = File.OpenRead(part))
            {
                hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(arrived, cancellationToken).ConfigureAwait(false));
            }

            if (hash != file.Sha256)
            {
                File.Delete(part);
                throw NotAsExpected(file.Url);
            }

            Place(part, Path.Combine(directory, file.Path));
        }

        if (entries.Count > 0)
        {
            await DownloadAsync(source.Archive.Url, archive, source.Archive.Bytes, tally, cancellationToken).ConfigureAwait(false);
            try
            {
                await UnpackAsync(source.Archive, archive, entries, directory, tally, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException ex)
            {
                // Not a zip, or not this zip. Kept, it would fail the same way at every try.
                File.Delete(archive);
                throw NotAsExpected(source.Archive.Url, ex);
            }
        }

        File.Delete(archive);
        if (!Directory.EnumerateFileSystemEntries(work).Any())
        {
            Directory.Delete(work);
        }

        progress.Report(1);
    }

    private static async Task UnpackAsync(
        ModelArchive source, string archive, List<ArchiveEntry> entries, string directory, Tally tally, CancellationToken cancellationToken)
    {
        using var zip = ZipFile.OpenRead(archive);
        var buffer = new byte[1024 * 1024];
        foreach (var wanted in entries)
        {
            var entry = zip.GetEntry(wanted.Name);
            if (entry is null || entry.Length != wanted.Bytes)
            {
                throw new InvalidDataException($"{wanted.Name} is not in the archive at the size expected.");
            }

            var target = Path.Combine(directory, wanted.Path);
            var part = target + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            // A half-unpacked file is worth nothing to the next try, which unpacks from the
            // archive again; so whatever stops this (a full drive, "stop", a wrong file), it goes.
            try
            {
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var from = entry.Open())
                await using (var to = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1, useAsync: true))
                {
                    // No watch for a stall here as there is on a download: this reads a file on
                    // the local disk. And no count of bytes against the size expected: the
                    // entry's declared size was checked above, and .NET stops reading an entry
                    // at its declared size and throws when the data does not end there (a
                    // test holds it to that with an archive whose directory lies).
                    int read;
                    while ((read = await from.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        sha.AppendData(buffer, 0, read);
                        await to.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        tally.Add(read);
                    }
                }

                if (Convert.ToHexStringLower(sha.GetHashAndReset()) != wanted.Sha256)
                {
                    throw new InvalidDataException($"{wanted.Name} in the archive from {source.Url.Host} is not the file expected.");
                }

                File.Move(part, target, overwrite: true);
            }
            catch
            {
                DeleteQuietly(part);
                throw;
            }
        }
    }

    /// <summary>Downloads to <paramref name="part"/>, carrying on from what is already there.</summary>
    private async Task DownloadAsync(Uri url, string part, long bytes, Tally tally, CancellationToken cancellationToken)
    {
        var have = Have(part, bytes);
        if (have == 0)
        {
            File.Delete(part);      // nothing, or more than there can be
        }

        tally.Add(have);
        if (have == bytes)
        {
            return;
        }

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0)
            {
                request.Headers.Range = new RangeHeaderValue(have, null);
            }

            stall.CancelAfter(_stallAfter);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);

            if (have > 0 && response.StatusCode == HttpStatusCode.OK)
            {
                // The server will not carry on from the middle and is sending it all again.
                tally.Add(-have);
                have = 0;
            }
            else if (have > 0 && (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable ||
                response.IsSuccessStatusCode && (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != have)))
            {
                // The server has answered about this very range, and what it says does not fit
                // what is here. Only then is what arrived given up.
                File.Delete(part);
                throw new ModelFetchException(
                    $"{url.Host} would not carry on the download where it stopped (it answered {(int)response.StatusCode}), so it starts again at the next try.");
            }
            else if (!response.IsSuccessStatusCode)
            {
                // Busy, down, or saying no for now: that says nothing about what has arrived, which is kept.
                throw new ModelFetchException(have > 0
                    ? $"{url.Host} answered {(int)response.StatusCode} ({response.ReasonPhrase}) and sent no more of the file. What has arrived is kept, and the next try carries on from there."
                    : $"{url.Host} answered {(int)response.StatusCode} ({response.ReasonPhrase}) and sent no file.");
            }

            if (response.Content.Headers.ContentLength is { } length && length != bytes - have)
            {
                throw new ModelFetchException($"The file at {url.Host} is not the size NeonSift expects, so it was not downloaded.");
            }

            await using var from = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            await using var to = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1, useAsync: true);
            var buffer = new byte[256 * 1024];
            while (true)
            {
                stall.CancelAfter(_stallAfter);
                var read = await from.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                have += read;
                if (have > bytes)
                {
                    throw new ModelFetchException($"{url.Host} sent more than the file NeonSift expects, so it was not kept.");
                }

                await to.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
                tally.Add(read);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ModelFetchException(
                $"{url.Host} sent nothing for {_stallAfter.TotalSeconds:0} seconds. What has arrived is kept, and the next try carries on from there.");
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is IOException && ex.InnerException is System.Net.Sockets.SocketException)
        {
            throw new ModelFetchException(
                $"{url.Host} could not be reached, or the connection broke: {ex.Message} What has arrived is kept, and the next try carries on from there.", ex);
        }

        if (have != bytes)
        {
            throw new ModelFetchException(
                $"{url.Host} closed the connection before the file was complete. What has arrived is kept, and the next try carries on from there.");
        }
    }

    private static ModelFetchException NotAsExpected(Uri url, Exception? inner = null) => new(
        $"What {url.Host} sent is not the file NeonSift expects, so none of it is used. The next try downloads it again.", inner);

    private static bool InPlace(string directory, string path, long bytes) =>
        new FileInfo(Path.Combine(directory, path)) is { Exists: true } file && file.Length == bytes;

    /// <summary>How much of a download is already there; 0 when it is longer than the file can be.</summary>
    private static long Have(string part, long bytes) =>
        new FileInfo(part) is { Exists: true } file && file.Length <= bytes ? file.Length : 0;

    /// <summary>Removes a leftover on the way out of a failure, which is what gets reported; this one is not.</summary>
    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still there, then. The next unpack overwrites it.
        }
    }

    private static void Place(string part, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(part, target, overwrite: true);
    }

    private void CheckRoom(string directory, long needed)
    {
        if (FreeSpace(directory) is { } free && free < needed + SpareBytes)
        {
            throw new ModelFetchException(
                $"The model needs {Gigabytes(needed + SpareBytes)} GB free where the models folder is while it is downloaded and unpacked; there are {Gigabytes(free)} GB.");
        }
    }

    private static string Gigabytes(long bytes) => (bytes / 1e9).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Counts bytes done against bytes to do. One download at a time, so no lock.</summary>
    private sealed class Tally(long total, IProgress<double> progress)
    {
        private long _done;

        public void Add(long bytes)
        {
            _done += bytes;
            progress.Report(total > 0 ? Math.Clamp((double)_done / total, 0, 1) : 1);
        }
    }
}
