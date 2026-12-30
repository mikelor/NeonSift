using NeonSift.Engine.Data;

namespace NeonSift.Engine.Volumes;

/// <summary>Maps folders to catalog volumes, and catalog volumes to where they are mounted now.</summary>
internal sealed class VolumeCatalog(CatalogDatabase database, IVolumeProbe probe, TimeProvider time)
{
    /// <summary>
    /// How long a drive gets to say what it is. A network share whose server is gone answers
    /// nothing for most of a minute, and every list of photos would wait behind it.
    /// </summary>
    internal static readonly TimeSpan LongestLook = TimeSpan.FromSeconds(4);

    private readonly Dictionary<string, (Task<VolumeIdentity?> Look, long Began)> _looking = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan s_sightingInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan s_mountsMaxAge = TimeSpan.FromSeconds(10);
    private readonly Lock _mountsGate = new();
    private MountSnapshot? _mounts;
    private int _volumesChanged;

    /// <summary>
    /// Where known volumes are mounted, as of a recent look, so listing photos does not probe
    /// every drive per request. <see cref="VolumeMonitor"/> normally keeps this a few seconds
    /// fresh; when it is not running, a look older than ten seconds is repeated here.
    /// </summary>
    public async ValueTask<IReadOnlyDictionary<Guid, string>> GetMountsAsync(CancellationToken cancellationToken) =>
        Volatile.Read(ref _mounts) is { } snapshot && time.GetUtcNow() - snapshot.Taken <= s_mountsMaxAge
            ? snapshot.Mounts
            : await RefreshMountsAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Finds the catalog volume that holds an existing folder, creating it the first time
    /// the volume is seen.
    /// </summary>
    /// <returns>The volume and the folder's path relative to its mount point, or null when the volume cannot be read.</returns>
    public async Task<(VolumeRecord Volume, string RelativePath)?> ResolveAsync(string canonicalPath, CancellationToken cancellationToken)
    {
        if (probe.Probe(canonicalPath) is not { } mounted)
        {
            return null;
        }

        var now = time.GetUtcNow();
        var volume = await database.WriteAsync(
            (connection, transaction) =>
            {
                var known = VolumeMatcher.Match(mounted, VolumeStore.ListVolumes(connection, transaction));
                if (known is not null)
                {
                    var updated = Seen(known, mounted, now);
                    VolumeStore.UpdateVolume(connection, transaction, updated);
                    return updated;
                }

                var created = Seen(
                    new VolumeRecord(Guid.NewGuid(), null, null, mounted.Label, null, null, mounted.IsRemovable, null, now),
                    mounted,
                    now);
                VolumeStore.InsertVolume(connection, transaction, created);
                return created;
            },
            cancellationToken).ConfigureAwait(false);

        // A look taken before this volume was known does not have it, and would show its
        // photos as offline until the next one. Drop that look, and any still under way.
        lock (_mountsGate)
        {
            _volumesChanged++;
            _mounts = null;
        }

        var relative = canonicalPath.Length <= mounted.MountPath.Length
            ? string.Empty
            : canonicalPath[mounted.MountPath.Length..].Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return (volume, relative);
    }

    /// <summary>
    /// Works out which known volumes are mounted and where, and records the sighting.
    /// A volume missing from the result is offline.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, string>> RefreshMountsAsync(CancellationToken cancellationToken)
    {
        var asOf = Volatile.Read(ref _volumesChanged);
        var known = database.Read(connection => VolumeStore.ListVolumes(connection));
        var online = new Dictionary<Guid, VolumeIdentity>();

        // All at once, each with its own limit: one drive that does not answer costs the
        // others nothing, and is away for as long as it does not.
        foreach (var mounted in await Task.WhenAll(probe.GetDrives().Select(drive => LookAsync(drive, cancellationToken))).ConfigureAwait(false))
        {
            if (mounted is not null && VolumeMatcher.Match(mounted, known) is { } match)
            {
                online.TryAdd(match.VolumeId, mounted);
            }
        }

        // Network shares and volumes mounted in a folder have no drive letter of their own.
        var away = known.Where(volume => !online.ContainsKey(volume.VolumeId) && volume.LastMountPath is not null).ToList();
        var looks = await Task.WhenAll(away.Select(volume => LookAsync(volume.LastMountPath!, cancellationToken))).ConfigureAwait(false);
        for (var i = 0; i < away.Count; i++)
        {
            if (looks[i] is { } mounted && VolumeMatcher.Match(mounted, [away[i]]) is not null)
            {
                online.TryAdd(away[i].VolumeId, mounted);
            }
        }

        // Record the sighting, but not on every poll: only when something about the volume
        // changed (it moved to another letter, was relabeled) or the last record is stale.
        var now = time.GetUtcNow();
        var updates = new List<VolumeRecord>();
        foreach (var volume in known)
        {
            if (online.TryGetValue(volume.VolumeId, out var mounted))
            {
                var seen = Seen(volume, mounted, now);
                if (seen with { LastSeenUtc = volume.LastSeenUtc } != volume || now - volume.LastSeenUtc > s_sightingInterval)
                {
                    updates.Add(seen);
                }
            }
        }

        if (updates.Count > 0)
        {
            await database.WriteAsync(
                (connection, transaction) =>
                {
                    foreach (var update in updates)
                    {
                        VolumeStore.UpdateVolume(connection, transaction, update);
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }

        var mounts = online.ToDictionary(pair => pair.Key, pair => pair.Value.MountPath);
        lock (_mountsGate)
        {
            // Kept only if no volume became known while this look was being taken.
            if (asOf == _volumesChanged)
            {
                _mounts = new MountSnapshot(mounts, now);
            }
        }

        return mounts;
    }

    /// <summary>Whether a known volume is still what is mounted at a path. One probe; nothing is stored.</summary>
    public bool IsStillMounted(Guid volumeId, string mountPath)
    {
        var volume = database.Read(connection => VolumeStore.ListVolumes(connection)).FirstOrDefault(v => v.VolumeId == volumeId);
        return volume is not null && probe.Probe(mountPath) is { } mounted && VolumeMatcher.Match(mounted, [volume]) is not null;
    }

    /// <summary>
    /// What is mounted at a path, or null when it cannot be read or has not said within
    /// <see cref="LongestLook"/> of being asked. Whoever asks while a look is out waits for that
    /// one, for what is left of its time: a dead share holds one waiting thread, not one for
    /// every request, and once its time is up everybody is told at once that it is away.
    /// </summary>
    private async Task<VolumeIdentity?> LookAsync(string path, CancellationToken cancellationToken)
    {
        Task<VolumeIdentity?> look;
        TimeSpan left;
        lock (_looking)
        {
            if (_looking.TryGetValue(path, out var earlier) && !earlier.Look.IsCompleted)
            {
                (look, left) = (earlier.Look, LongestLook - time.GetElapsedTime(earlier.Began));
            }
            else
            {
                look = Task.Run(() => probe.Probe(path), CancellationToken.None);
                _looking[path] = (look, time.GetTimestamp());
                left = LongestLook;

                // Whatever a look says after its time is up is for nobody, a failure too.
                _ = look.ContinueWith(static late => _ = late.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            }
        }

        if (left <= TimeSpan.Zero)
        {
            return null;
        }

        try
        {
            return await look.WaitAsync(left, time, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private sealed record MountSnapshot(IReadOnlyDictionary<Guid, string> Mounts, DateTimeOffset Taken);

    private static VolumeRecord Seen(VolumeRecord volume, VolumeIdentity mounted, DateTimeOffset now) => volume with
    {
        VolumeGuidPath = mounted.VolumeGuidPath,
        SerialNumber = mounted.SerialNumber,
        Label = mounted.Label,
        FileSystem = mounted.FileSystem,
        TotalSizeBytes = mounted.TotalSizeBytes,
        IsRemovable = mounted.IsRemovable,
        LastMountPath = mounted.MountPath,
        LastSeenUtc = now,
    };
}
