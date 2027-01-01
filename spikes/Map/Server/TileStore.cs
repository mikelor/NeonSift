using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace MapSpike.Server;

internal sealed record Tile(byte[] Bytes, string From);

/// <summary>
/// OpenStreetMap's tiles by way of the disk, as its policy asks
/// (https://operations.osmfoundation.org/policies/tiles/): kept for as long as the answer says and
/// seven days when it does not, asked again with If-None-Match, a name of its own, no fetching ahead.
/// </summary>
internal sealed class TileStore : IDisposable
{
    private static readonly TimeSpan s_unsaid = TimeSpan.FromDays(7);
    private readonly ConcurrentDictionary<TileKey, Task<Tile?>> _under = new();
    private readonly ConcurrentDictionary<TileKey, DateTimeOffset> _refused = new();
    private readonly SemaphoreSlim _line = new(2);
    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly string _address;
    private int _left;

    /// <param name="address">With {z}, {x} and {y}.</param>
    /// <param name="budget">The most requests this run may make: a mistake here must not become somebody else's load.</param>
    public TileStore(string folder, string address, int budget)
    {
        (_folder, _address, _left) = (folder, address, budget);
        Directory.CreateDirectory(folder);
        _http = new(new SocketsHttpHandler { UseCookies = false, AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MapTileSpike/0.1");
    }

    public int Asked { get; private set; }

    public int NotChanged { get; private set; }

    public long BytesIn { get; private set; }

    public void Dispose()
    {
        _http.Dispose();
        _line.Dispose();
    }

    /// <summary>Two asking for the same tile wait for the one request. The request is not the first asker's to cancel.</summary>
    public async Task<Tile?> GetAsync(TileKey key, CancellationToken cancellationToken)
    {
        var task = _under.GetOrAdd(key, k => Task.Run(() => LoadAsync(k), CancellationToken.None));
        try
        {
            return await task.WaitAsync(cancellationToken);
        }
        finally
        {
            if (task.IsCompleted)
            {
                _under.TryRemove(key, out _);
            }
        }
    }

    private async Task<Tile?> LoadAsync(TileKey key)
    {
        var path = Path.Combine(_folder, $"{key.Zoom}", $"{key.X}", $"{key.Y}.png");
        var about = path + ".txt";
        byte[]? kept = null;
        string? tag = null;
        if (File.Exists(path) && File.Exists(about))
        {
            kept = await File.ReadAllBytesAsync(path);
            var lines = await File.ReadAllLinesAsync(about);
            tag = lines.Length > 1 && lines[1].Length > 0 ? lines[1] : null;
            if (DateTimeOffset.TryParse(lines[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var until) && until > DateTimeOffset.UtcNow)
            {
                return new(kept, "disk");
            }
        }

        var stale = kept is null ? null : new Tile(kept, "old");
        if (_refused.TryGetValue(key, out var after) && after > DateTimeOffset.UtcNow)
        {
            return stale;
        }

        await _line.WaitAsync();
        try
        {
            if (_left <= 0)
            {
                return stale;
            }

            _left--;
            Asked++;
            var address = _address.Replace("{z}", $"{key.Zoom}").Replace("{x}", $"{key.X}").Replace("{y}", $"{key.Y}");
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (tag is not null && kept is not null)
            {
                request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(tag));
            }

            using var response = await _http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.NotModified && kept is not null)
            {
                NotChanged++;
                await NoteAsync(about, response, tag);
                return new(kept, "disk");
            }

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"{key}: {(int)response.StatusCode}");
                _refused[key] = DateTimeOffset.UtcNow.AddMinutes(1);
                return stale;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync();
            BytesIn += bytes.Length;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes);
            await NoteAsync(about, response, response.Headers.ETag?.ToString());
            return new(bytes, "network");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Console.WriteLine($"{key}: {ex.Message}");
            _refused[key] = DateTimeOffset.UtcNow.AddSeconds(10);
            return stale;
        }
        finally
        {
            _line.Release();
        }
    }

    private static Task NoteAsync(string about, HttpResponseMessage response, string? tag)
    {
        var now = DateTimeOffset.UtcNow;
        var until = response.Headers.CacheControl?.MaxAge is { } age ? now + age - (response.Headers.Age ?? TimeSpan.Zero) : response.Content.Headers.Expires ?? now + s_unsaid;
        return File.WriteAllLinesAsync(about, [until.ToString("O", CultureInfo.InvariantCulture), tag ?? "", $"{response.Headers.CacheControl}"]);
    }
}
