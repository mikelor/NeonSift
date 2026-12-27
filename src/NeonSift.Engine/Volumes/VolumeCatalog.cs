using NeonSift.Engine.Data;

namespace NeonSift.Engine.Volumes;

/// <summary>Maps folders to catalog volumes, and catalog volumes to where they are mounted now.</summary>
internal sealed class VolumeCatalog(CatalogDatabase database, IVolumeProbe probe, TimeProvider time)
{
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
        var known = database.Read(connection => VolumeStore.ListVolumes(connection));
        var online = new Dictionary<Guid, VolumeIdentity>();

        foreach (var mounted in probe.GetMounted())
        {
            if (VolumeMatcher.Match(mounted, known) is { } match)
            {
                online.TryAdd(match.VolumeId, mounted);
            }
        }

        // Network shares and volumes mounted in a folder have no drive letter of their own.
        foreach (var volume in known)
        {
            if (!online.ContainsKey(volume.VolumeId) && volume.LastMountPath is { } lastMount &&
                probe.Probe(lastMount) is { } mounted && VolumeMatcher.Match(mounted, [volume]) is not null)
            {
                online.Add(volume.VolumeId, mounted);
            }
        }

        if (online.Count > 0)
        {
            var now = time.GetUtcNow();
            await database.WriteAsync(
                (connection, transaction) =>
                {
                    foreach (var volume in known)
                    {
                        if (online.TryGetValue(volume.VolumeId, out var mounted))
                        {
                            VolumeStore.UpdateVolume(connection, transaction, Seen(volume, mounted, now));
                        }
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }

        return online.ToDictionary(pair => pair.Key, pair => pair.Value.MountPath);
    }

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
