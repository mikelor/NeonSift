using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Map;

/// <summary>
/// The map's pictures, from OpenStreetMap's server, or one the person chose, by way of the disk
/// (design 11, decision 12).
/// Nothing is asked of the server until the person at the computer has turned the map on, and
/// nothing after they turn it off: what is on its way then is given up, and what was kept is
/// deleted, since it shows where they looked.
/// </summary>
/// <remarks>
/// How the server's policy (https://operations.osmfoundation.org/policies/tiles/) is kept to:
/// a tile is kept for as long as the answer says, seven days when it does not say, and is then
/// asked about with <c>If-None-Match</c>; the requests name NeonSift and where its makers are found; at most two run at once;
/// a tile is asked for only while somebody is waiting for it, so nothing is fetched ahead; and
/// after a refusal the server is left alone for a while. The credit is the screens' part.
/// </remarks>
internal sealed partial class MapTiles : IDisposable
{
    public const string FolderName = "map-tiles";

    // For whoever runs the server: somebody to write to before they turn NeonSift away.
    private const string Contact = "(+https://github.com/mikelor/NeonSift)";

    // A tile is some ten kilobytes. Anything near this is not one.
    private const long MostTileBytes = 1024 * 1024;

    private static readonly TimeSpan s_keptWhenUnsaid = TimeSpan.FromDays(7);
    private static readonly TimeSpan s_afterNoAnswer = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_afterRefusal = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan s_longestPause = TimeSpan.FromHours(1);
    private static readonly TimeSpan s_afterMissing = TimeSpan.FromHours(1);
    private static readonly TimeSpan s_usedToThe = TimeSpan.FromDays(1);

    // A few megabytes at most: enough for going back and forth over one place.
    private const int MostUnkept = 256;
    private const int MostMissing = 1000;

    private readonly MapConsent _consent;
    private readonly MapServerChoiceFile _choice;
    private readonly TimeProvider _time;
    private readonly ILogger<MapTiles> _logger;
    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly SemaphoreSlim _line = new(2);

    // Three locks, taken in this order and never the other way. _switch: turning on and off, one
    // at a time and as a whole. _disk: each change to the folder. _gate: the fields below it, and
    // never held while the disk works, since every tile and the status wait for it.
    private readonly Lock _switch = new();
    private readonly Lock _disk = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<TileKey, Pending> _pending = [];
    private CancellationTokenSource? _on;       // null while the map is off; canceled when it is turned off
    private MapServer _server;                  // changes only while the map is off
    private DateTimeOffset _pausedUntil;
    private string? _problem;
    private readonly Dictionary<TileKey, DateTimeOffset> _missing = [];     // the server has no such tile; not asked again until then
    private readonly Dictionary<TileKey, MapTile> _unkept = [];             // for a disk that is full: else every look would be a request
    private long _keptBytes;
    private bool _tidying;
    private bool _saidNotKept;

    /// <param name="handler">Sends the requests; tests pass one that answers from memory.</param>
    public MapTiles(CatalogOptions catalog, MapConsent consent, MapServerChoiceFile choice, TimeProvider time, ILogger<MapTiles> logger, HttpMessageHandler? handler = null)
    {
        (_consent, _choice, _time, _logger) = (consent, choice, time, logger);
        _folder = Path.Combine(catalog.DataDirectory, FolderName);
        _server = choice.Read();
        _on = consent.IsGiven(_server) ? new CancellationTokenSource() : null;

        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,          // what is asked for would otherwise reach a server nobody agreed to
            ActivityHeadersPropagator = null,   // no trace id in the request, and no trace of it: that would name the tile, and a key
        })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = MostTileBytes,
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NeonSift", null));
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(Contact));
    }

    /// <summary>The most room the kept tiles may take.</summary>
    public long MostKeptBytes { get; init; } = 500L * 1024 * 1024;

    /// <summary>The last making of room, which runs beside the tiles; tests wait for it.</summary>
    internal Task Tidying { get; private set; } = Task.CompletedTask;

    public bool IsOn
    {
        get
        {
            lock (_gate)
            {
                return _on is not null;
            }
        }
    }

    /// <param name="withAddress">Whether to name the whole address of a server the person chose: for them alone.</param>
    public MapSetup Status(bool withAddress = false)
    {
        lock (_gate)
        {
            return new MapSetup(
                _on is not null,
                _server.Name,
                _server.IsOwn,
                _server.Credit,
                _server.CreditUrl,
                TileKey.MaxZoom,
                _on is null ? null : _problem,
                withAddress && _server.IsOwn ? _server.Address : null);
        }
    }

    /// <summary>
    /// Once at start-up: with the map off, deletes what an earlier run could not, or what a yes to
    /// other terms left behind; with it on, counts what is kept.
    /// </summary>
    public void CleanUp()
    {
        lock (_switch)
        {
            if (!IsOn)
            {
                DeleteKept();
                return;
            }
        }

        try
        {
            var bytes = Files().Sum(file => file.Length);
            lock (_gate)
            {
                _keptBytes += bytes;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogNotCounted(Reason(ex));      // turned off while counting, or trouble with the disk: the next start counts
        }

        MakeRoomIfNeeded();
    }

    /// <summary>The person at the computer said yes. Nothing is fetched until a map asks for a tile.</summary>
    /// <exception cref="IOException">The yes could not be written down, and the map stays off. Or <see cref="UnauthorizedAccessException"/>.</exception>
    public MapSetup TurnOn()
    {
        lock (_switch)
        {
            if (!IsOn)
            {
                _consent.Give(_server, _time.GetUtcNow());      // written down first: no yes, no request
                lock (_gate)
                {
                    _on = new CancellationTokenSource();
                    (_problem, _pausedUntil) = (null, default);
                }
            }

            return Status();
        }
    }

    /// <summary>The yes is taken back: requests on their way are given up, and the tiles are deleted.</summary>
    /// <exception cref="IOException">The map is off, but that could not be written down, and the next start would have it on. Or <see cref="UnauthorizedAccessException"/>.</exception>
    public MapSetup TurnOff()
    {
        lock (_switch)
        {
            TurnOff(_server);
            return Status();
        }
    }

    /// <param name="next">The server from now on: taken over in the same step, so that no request can go to one that has no yes.</param>
    private void TurnOff(MapServer next)
    {
        CancellationTokenSource? was;
        lock (_gate)
        {
            (was, _on, _server) = (_on, null, next);
            _pending.Clear();           // turned on again at once, nobody joins a request that was given up
            _missing.Clear();
            _unkept.Clear();
        }

        // Not disposed: requests being given up still look at its token, and it holds nothing that needs freeing.
        was?.Cancel();
        try
        {
            _consent.TakeBack();
        }
        finally
        {
            DeleteKept();
        }
    }

    /// <summary>
    /// Has the pictures come from another server. The yes was for the one before, so the map is
    /// off until the person says yes to this one, and the other's tiles are deleted. Naming the
    /// server in use again changes at most its credit.
    /// </summary>
    /// <exception cref="IOException">
    /// Or <see cref="UnauthorizedAccessException"/>. It could not be written down: nothing has
    /// changed. Or it was, and an old yes to this same server could not be taken back
    /// (<see cref="IsUsing"/> is then true): the map is off, and the next start would have it on.
    /// </exception>
    public MapSetup Use(MapServer server)
    {
        lock (_switch)
        {
            // First: from here on the yes to the server before does not count, whatever becomes of its file.
            _choice.Write(server);
            if (IsUsing(server))
            {
                lock (_gate)
                {
                    _server = server;       // its credit
                }

                return Status();
            }

            try
            {
                TurnOff(server);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !_consent.IsGiven(server))
            {
                LogYesLeft(Reason(ex));
            }

            return Status();
        }
    }

    public bool IsUsing(MapServer server)
    {
        lock (_gate)
        {
            return _server.Address == server.Address;
        }
    }

    private void DeleteKept()
    {
        lock (_disk)
        {
            try
            {
                if (Directory.Exists(_folder))
                {
                    Directory.Delete(_folder, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The map is off all the same. The next start tries again.
                LogNotDeleted(Reason(ex));
            }
        }

        lock (_gate)
        {
            _keptBytes = 0;
        }
    }

    /// <summary>
    /// A tile: the one kept while it is fresh, or the server's, or the one kept however old when
    /// the server does not give one. Null when there is none to give, and while the map is off.
    /// Several asking for the same tile wait for one request. One who stops waiting does not end
    /// it for the others, and a request nobody waits for any longer is never sent.
    /// </summary>
    public async Task<MapTile?> GetAsync(TileKey key, CancellationToken cancellationToken)
    {
        Pending pending;
        lock (_gate)
        {
            if (_on is null)
            {
                return null;
            }

            if (!_pending.TryGetValue(key, out pending!))
            {
                var (on, server) = (_on.Token, _server);
                pending = new Pending();
                _pending.Add(key, pending);
                var mine = pending;
                pending.Load = Task.Run(() => LoadAsync(key, mine, server, on), CancellationToken.None);
            }

            pending.Waiting++;
        }

        try
        {
            return await pending.Load.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                pending.Waiting--;
            }
        }
    }

    public void Dispose()
    {
        // Not the semaphore: a request still on its way releases it, and it holds nothing that needs freeing.
        lock (_gate)
        {
            _on?.Cancel();
        }

        _http.Dispose();
    }

    private async Task<MapTile?> LoadAsync(TileKey key, Pending pending, MapServer server, CancellationToken on)
    {
        try
        {
            var kept = await ReadAsync(key, on).ConfigureAwait(false);
            if ((kept is not null && kept.FreshUntil > _time.GetUtcNow()) || IsPaused() || IsMissing(key))
            {
                return kept;
            }

            await _line.WaitAsync(on).ConfigureAwait(false);
            try
            {
                // Turning the map off ends the requests under way, which lets the next in line through
                // before it has heard of it. It is not to get as far as being sent.
                on.ThrowIfCancellationRequested();

                // The line may have been long: the server may have refused the one before, or the map moved on.
                return IsPaused() || GaveUp(key, pending) ? kept : await AskAsync(server, key, kept, on).ConfigureAwait(false);
            }
            finally
            {
                _line.Release();
            }
        }
        catch (OperationCanceledException) when (on.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            lock (_gate)
            {
                Forget(key, pending);
            }
        }
    }

    private async Task<MapTile?> AskAsync(MapServer server, TileKey key, MapTile? kept, CancellationToken on)
    {
        MapTile tile;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, server.For(key));
            if (kept?.Tag is { } tag)
            {
                request.Headers.IfNoneMatch.Add(tag);
            }

            using var response = await _http.SendAsync(request, on).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified && kept is not null)
            {
                tile = kept with { FreshUntil = FreshUntil(response), Tag = response.Headers.ETag ?? kept.Tag };
            }
            else if (response.StatusCode == HttpStatusCode.OK
                && await response.Content.ReadAsByteArrayAsync(on).ConfigureAwait(false) is var picture && MapTile.IsPicture(picture))
            {
                tile = new MapTile(picture, FreshUntil(response), response.Headers.ETag);
            }
            else if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                // This one tile, and nothing wrong with the server: the others are asked for as before.
                NoteMissing(key);
                return kept;
            }
            else
            {
                LogRefused((int)response.StatusCode);
                Pause(MapProblem.Refused, RetryAfter(response) ?? s_afterRefusal);
                return kept;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !on.IsCancellationRequested)
        {
            LogUnreachable(ex is HttpRequestException failed ? $"{failed.HttpRequestError}" : "no answer in time");
            Pause(MapProblem.Unreachable, s_afterNoAnswer);
            return kept;
        }

        lock (_gate)
        {
            // An answer ends the wait after none: the one that failed was alone in that. It does not end the
            // wait after a refusal, which holds for all that come after it, and is then still what is the matter.
            if (_problem == MapProblem.Unreachable || _pausedUntil <= _time.GetUtcNow())
            {
                (_problem, _pausedUntil) = (null, default);
            }
        }

        Keep(key, tile, on);

        return tile;
    }

    private DateTimeOffset FreshUntil(HttpResponseMessage response)
    {
        var now = _time.GetUtcNow();
        var said = response.Headers.CacheControl is { } cache && (cache.NoCache || cache.NoStore || cache.MaxAge is not null)
            ? now + (cache.NoCache || cache.NoStore ? TimeSpan.Zero : cache.MaxAge!.Value) - (response.Headers.Age ?? TimeSpan.Zero)
            : response.Content.Headers.Expires;
        return said ?? now + s_keptWhenUnsaid;
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var wait = response.Headers.RetryAfter is { } after ? after.Delta ?? after.Date - _time.GetUtcNow() : null;
        return wait is not { } said ? null : said < s_afterRefusal ? s_afterRefusal : said > s_longestPause ? s_longestPause : said;
    }

    private bool IsPaused()
    {
        lock (_gate)
        {
            return _pausedUntil > _time.GetUtcNow();
        }
    }

    private bool IsMissing(TileKey key)
    {
        lock (_gate)
        {
            return _missing.TryGetValue(key, out var until) && until > _time.GetUtcNow();
        }
    }

    private void NoteMissing(TileKey key)
    {
        lock (_gate)
        {
            if (_missing.Count >= MostMissing)
            {
                _missing.Clear();
            }

            _missing[key] = _time.GetUtcNow() + s_afterMissing;
        }
    }

    // For every tile, not the one: a server that is away or says no to one is not asked for the next forty.
    private void Pause(string problem, TimeSpan length)
    {
        lock (_gate)
        {
            (_problem, _pausedUntil) = (problem, _time.GetUtcNow() + length);
        }
    }

    // Decided and taken off the list in one step, so nobody can begin waiting for a tile that will not come.
    private bool GaveUp(TileKey key, Pending pending)
    {
        lock (_gate)
        {
            if (pending.Waiting > 0)
            {
                return false;
            }

            Forget(key, pending);
            return true;
        }
    }

    private void Forget(TileKey key, Pending pending)
    {
        if (_pending.TryGetValue(key, out var listed) && listed == pending)
        {
            _pending.Remove(key);
        }
    }

    private string PathFor(TileKey key) => Path.Combine(_folder, $"{key.Zoom}", $"{key.X}", $"{key.Y}.tile");

    private async Task<MapTile?> ReadAsync(TileKey key, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_unkept.TryGetValue(key, out var unkept))
            {
                return unkept;
            }
        }

        var path = PathFor(key);
        try
        {
            var tile = MapTile.FromFile(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));

            // The file's time says when it was last looked at, to the day: room is made by it.
            var now = _time.GetUtcNow().UtcDateTime;
            if (tile is not null && now - File.GetLastWriteTimeUtc(path) > s_usedToThe)
            {
                File.SetLastWriteTimeUtc(path, now);
            }

            return tile;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogNotRead(ex, key);
            return null;
        }
    }

    // A tile that cannot be kept is still shown, and is held in memory so that the next look is not another request.
    private void Keep(TileKey key, MapTile tile, CancellationToken on)
    {
        var path = PathFor(key);
        var part = path + ".part";
        var bytes = tile.ToFile();
        try
        {
            lock (_disk)
            {
                // Turning the map off cancels first and deletes the folder after, under this lock:
                // either this is seen here, or what is written here is deleted there.
                on.ThrowIfCancellationRequested();
                var before = new FileInfo(path) is { Exists: true } old ? old.Length : 0;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(part, bytes);
                File.Move(part, path, overwrite: true);
                lock (_gate)
                {
                    _keptBytes += bytes.Length - before;
                    _unkept.Remove(key);
                    _saidNotKept = false;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bool first;
            lock (_gate)
            {
                on.ThrowIfCancellationRequested();
                if (_unkept.Count >= MostUnkept)
                {
                    _unkept.Clear();
                }

                _unkept[key] = tile;
                (first, _saidNotKept) = (!_saidNotKept, true);
            }

            if (first)
            {
                LogNotKept(Reason(ex));
            }

            return;
        }

        MakeRoomIfNeeded();
    }

    private void MakeRoomIfNeeded()
    {
        lock (_gate)
        {
            if (_keptBytes > MostKeptBytes && !_tidying)
            {
                _tidying = true;
                Tidying = Task.Run(MakeRoom);
            }
        }
    }

    /// <summary>
    /// Deletes the tiles looked at longest ago, down to nine tenths of the limit, and corrects the
    /// count. Beside the tiles and not before them: the disk is held for one file at a time.
    /// </summary>
    private void MakeRoom()
    {
        try
        {
            var files = Files().OrderBy(file => file.LastWriteTimeUtc).ToList();
            var left = files.Sum(file => file.Length);
            var removed = 0;
            foreach (var file in files)
            {
                if (left <= MostKeptBytes / 10 * 9)
                {
                    break;
                }

                var length = file.Length;       // before: a deleted file has none
                try
                {
                    lock (_disk)
                    {
                        file.Delete();
                        if (file.Directory is { } folder && !folder.EnumerateFileSystemInfos().Any())
                        {
                            folder.Delete();
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;       // in use, or gone with the folder: the next oldest goes in its place
                }

                left -= length;
                removed++;
            }

            lock (_gate)
            {
                _keptBytes = left;
            }

            LogMadeRoom(removed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogNoRoomMade(Reason(ex));      // the map was turned off meanwhile, or the next tile kept tries again
        }
        finally
        {
            lock (_gate)
            {
                _tidying = false;
            }
        }
    }

    private IEnumerable<FileInfo> Files() => Directory.Exists(_folder) ? new DirectoryInfo(_folder).EnumerateFiles("*", SearchOption.AllDirectories) : [];

    // Not the exception's own words: they name the file, and the file's name is the place on the map.
    private static string Reason(Exception ex) => string.Create(CultureInfo.InvariantCulture, $"{ex.GetType().Name} 0x{ex.HResult:X8}");

    private sealed class Pending
    {
        public Task<MapTile?> Load { get; set; } = null!;

        public int Waiting { get; set; }
    }

    // Nor is the server's name or address in any: either may hold a key.
    // Which tile is never in a message above Debug: a log of them would be a log of where the person looked.
    [LoggerMessage(Level = LogLevel.Warning, Message = "The map's server answered {Status} and no picture; it is left alone for a while")]
    private partial void LogRefused(int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The map's server could not be reached: {Why}")]
    private partial void LogUnreachable(string why);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Map tile {Key} could not be read")]
    private partial void LogNotRead(Exception exception, TileKey key);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The map's pictures cannot be kept on the disk ({Why}); the last of them are held in memory")]
    private partial void LogNotKept(string why);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The map is off, but its kept pictures could not all be deleted ({Why}); the next start tries again")]
    private partial void LogNotDeleted(string why);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The map's server was changed, and the yes to the one before could not be deleted ({Why}); it does not count for the new one")]
    private partial void LogYesLeft(string why);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The kept map pictures could not be counted ({Why})")]
    private partial void LogNotCounted(string why);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No room could be made among the kept map pictures ({Why})")]
    private partial void LogNoRoomMade(string why);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} old map tile(s) to stay within the room they may take")]
    private partial void LogMadeRoom(int count);
}
