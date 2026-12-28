using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Api;

/// <summary>
/// The devices that may come in. Tokens are recognised by their hash; the answer for a
/// token is remembered so that a page of thumbnails is not a page of database reads, and
/// forgotten the moment the device is revoked. A revoked device's open requests (the status
/// stream above all) are ended, not left to run out.
/// </summary>
internal sealed partial class DeviceRegistry(CatalogDatabase database, TimeProvider time, ILogger<DeviceRegistry> logger)
{
    // How stale "last seen" may be. It is for a person reading a list, and every request
    // writing to the catalog would be a cost with no reader.
    private static readonly TimeSpan s_seenEvery = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, long> _known = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, DateTimeOffset> _seen = new();
    private int _revocations;
    private readonly ConcurrentDictionary<long, ConcurrentDictionary<HttpContext, byte>> _open = new();

    /// <summary>Nothing longer is looked at; a device's token is 64 characters.</summary>
    public const int MaxTokenLength = 256;

    public static byte[] Hash(ReadOnlySpan<char> token)
    {
        Span<byte> bytes = stackalloc byte[MaxTokenLength * 3];
        return token.Length <= MaxTokenLength && Encoding.UTF8.TryGetBytes(token, bytes, out var written) ? SHA256.HashData(bytes[..written]) : [];
    }

    /// <summary>Pairs a device and returns its token, which is not kept.</summary>
    public async Task<(long DeviceId, string Token)> PairAsync(string name, CancellationToken cancellationToken)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var hash = Hash(token);
        var now = time.GetUtcNow();
        var id = await database.WriteAsync(
            (connection, transaction) => DeviceStore.Insert(connection, transaction, name, hash, now), cancellationToken).ConfigureAwait(false);
        LogPaired(id, name);
        return (id, token);
    }

    /// <summary>The paired device this token belongs to; null for anything else, a revoked device's token included.</summary>
    public long? Find(ReadOnlySpan<char> token)
    {
        if (token.Length is 0 or > MaxTokenLength)
        {
            return null;
        }

        var hash = Hash(token);
        var key = Convert.ToHexString(hash);
        if (_known.TryGetValue(key, out var known))
        {
            return known;
        }

        var revocations = Volatile.Read(ref _revocations);
        if (database.Read(connection => DeviceStore.FindByTokenHash(connection, hash)) is not { RevokedUtc: null } device)
        {
            return null;
        }

        // Remembered only if no device was revoked while the catalog was being read: the
        // answer just read could be about a device that has since been removed.
        if (revocations == Volatile.Read(ref _revocations))
        {
            _known[key] = device.DeviceId;
            if (revocations != Volatile.Read(ref _revocations))
            {
                _known.TryRemove(key, out _);
            }
        }

        return device.DeviceId;
    }

    /// <summary>Notes that a device has just been heard from, at most once a minute.</summary>
    public async ValueTask SeenAsync(long deviceId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (_seen.TryGetValue(deviceId, out var last) && now - last < s_seenEvery)
        {
            return;
        }

        _seen[deviceId] = now;
        await database.WriteAsync((connection, transaction) => DeviceStore.Touch(connection, transaction, deviceId, now), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Takes a device's access away: its token is refused from now and what it has open is closed.</summary>
    /// <returns>False when there is no such paired device.</returns>
    public async Task<bool> RevokeAsync(long deviceId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var revoked = await database.WriteAsync(
            (connection, transaction) => DeviceStore.Revoke(connection, transaction, deviceId, now), cancellationToken).ConfigureAwait(false);

        Interlocked.Increment(ref _revocations);

        // Whatever the answer: nothing remembered about this device outlives the call.
        foreach (var (key, id) in _known)
        {
            if (id == deviceId)
            {
                _known.TryRemove(key, out _);
            }
        }

        _seen.TryRemove(deviceId, out _);
        // Taken out of the list, so the list holds only devices that are still paired. A
        // request listed after this asks about its token again and is refused (TokenGate).
        if (_open.TryRemove(deviceId, out var requests))
        {
            foreach (var request in requests.Keys)
            {
                request.Abort();
            }
        }

        if (revoked)
        {
            LogRevoked(deviceId);
        }

        return revoked;
    }

    /// <summary>Marks a device's request as open until the returned value is disposed.</summary>
    public Open Track(long deviceId, HttpContext context)
    {
        var requests = _open.GetOrAdd(deviceId, static _ => new ConcurrentDictionary<HttpContext, byte>());
        requests[context] = 0;
        return new Open(requests, context);
    }

    internal readonly struct Open(ConcurrentDictionary<HttpContext, byte> requests, HttpContext context) : IDisposable
    {
        public void Dispose() => requests.TryRemove(context, out _);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {DeviceId} was paired as \"{Name}\"")]
    private partial void LogPaired(long deviceId, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {DeviceId} was removed; its token is refused from now")]
    private partial void LogRevoked(long deviceId);
}
