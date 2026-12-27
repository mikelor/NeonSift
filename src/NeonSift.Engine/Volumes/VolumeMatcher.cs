namespace NeonSift.Engine.Volumes;

/// <summary>
/// Decides whether a mounted volume is one the catalog already knows.
/// <para>
/// Neither key is enough alone. A volume GUID path belongs to the device slot on this
/// machine, so two memory cards used in the same reader share it. A serial number is only
/// 32 bits and is copied by disk-cloning tools. So:
/// </para>
/// <list type="number">
/// <item>GUID path and serial both equal: the same volume in the same place.</item>
/// <item>Serial, label and size all equal: the same volume on another port or machine.</item>
/// <item>Otherwise it is new.</item>
/// </list>
/// </summary>
internal static class VolumeMatcher
{
    public static VolumeRecord? Match(VolumeIdentity mounted, IEnumerable<VolumeRecord> known)
    {
        VolumeRecord? portable = null;

        foreach (var record in known)
        {
            if (mounted.SerialNumber is null || record.SerialNumber != mounted.SerialNumber)
            {
                continue;
            }

            if (mounted.VolumeGuidPath is not null &&
                string.Equals(record.VolumeGuidPath, mounted.VolumeGuidPath, StringComparison.OrdinalIgnoreCase))
            {
                return record;
            }

            if (string.Equals(record.Label, mounted.Label, StringComparison.Ordinal) &&
                record.TotalSizeBytes == mounted.TotalSizeBytes &&
                (portable is null || record.LastSeenUtc > portable.LastSeenUtc))
            {
                // More than one candidate is possible (cloned disks). Until the UI can ask,
                // prefer the one seen most recently.
                portable = record;
            }
        }

        return portable;
    }
}
