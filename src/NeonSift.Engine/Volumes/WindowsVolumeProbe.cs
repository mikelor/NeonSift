using System.Runtime.Versioning;
using Windows.Win32;

namespace NeonSift.Engine.Volumes;

/// <summary>Reads volume identity through Win32. Read-only: nothing is written to any volume.</summary>
[SupportedOSPlatform("windows5.1.2600")]
internal sealed class WindowsVolumeProbe : IVolumeProbe
{
    private const uint DriveRemovable = 2;
    private const uint DriveCdRom = 5;
    private const int MaxPath = 32768;

    public VolumeIdentity? Probe(string path)
    {
        Span<char> buffer = stackalloc char[1024];
        Span<char> mountBuffer = path.Length + 2 <= buffer.Length ? buffer : new char[Math.Min(path.Length + 2, MaxPath)];

        if (!PInvoke.GetVolumePathName(path, mountBuffer))
        {
            return null;
        }

        var mount = Terminated(mountBuffer);

        Span<char> label = stackalloc char[261];
        Span<char> fileSystem = stackalloc char[261];
        if (!PInvoke.GetVolumeInformation(mount, label, out var serial, out _, out _, fileSystem))
        {
            // Mounted but unreadable: an empty card reader, an ejected disc.
            return null;
        }

        Span<char> guidPath = stackalloc char[64];
        var hasGuidPath = PInvoke.GetVolumeNameForVolumeMountPoint(mount, guidPath);

        long? totalSize = PInvoke.GetDiskFreeSpaceEx(mount, out _, out var totalBytes, out _) ? (long)totalBytes : null;
        var driveType = PInvoke.GetDriveType(mount);
        var fileSystemName = Terminated(fileSystem);

        return new VolumeIdentity(
            mount,
            hasGuidPath ? Terminated(guidPath) : null,
            serial,
            Terminated(label),
            fileSystemName.Length == 0 ? null : fileSystemName,
            totalSize,
            driveType is DriveRemovable or DriveCdRom);
    }

    public IReadOnlyList<string> GetDrives() => Environment.GetLogicalDrives();

    public IReadOnlyList<VolumeIdentity> GetMounted()
    {
        var mounted = new List<VolumeIdentity>();
        foreach (var drive in Environment.GetLogicalDrives())
        {
            if (Probe(drive) is { } identity)
            {
                mounted.Add(identity);
            }
        }

        return mounted;
    }

    private static string Terminated(ReadOnlySpan<char> buffer)
    {
        var end = buffer.IndexOf('\0');
        return new string(end < 0 ? buffer : buffer[..end]);
    }
}
