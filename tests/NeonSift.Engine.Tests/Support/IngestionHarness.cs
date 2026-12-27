using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Tests.Support;

/// <summary>
/// The ingestion pipeline wired by hand, without a web host: a scratch catalog, a scratch
/// photo folder watched as a root, the real volume probe behind a switch, and a hasher that
/// counts its calls.
/// </summary>
internal sealed class IngestionHarness : IAsyncDisposable
{
    private readonly TempFolder _data = new("neonsift-data");

    private IngestionHarness()
    {
        Database = new CatalogDatabase(new CatalogOptions(_data.Path), NullLogger<CatalogDatabase>.Instance);
        Volumes = new VolumeCatalog(Database, Probe, TimeProvider.System);
        Service = new IngestionService(
            Database,
            Volumes,
            new Scanner(Database, TimeProvider.System, NullLogger<Scanner>.Instance),
            [new HashStage(Database, Hasher, NullLogger<HashStage>.Instance)],
            Hub,
            TimeProvider.System,
            new ConfigurationBuilder().Build(),
            NullLogger<IngestionService>.Instance);
    }

    public TempFolder Photos { get; } = new("neonsift-photos");

    public CatalogDatabase Database { get; }

    public SwitchableProbe Probe { get; } = new();

    public CountingHasher Hasher { get; } = new();

    public VolumeCatalog Volumes { get; }

    public IngestionStatusHub Hub { get; } = new();

    public IngestionService Service { get; }

    public RootRecord Root { get; private set; } = null!;

    /// <summary>A harness whose photo folder is already a watched root.</summary>
    public static async Task<IngestionHarness> CreateAsync(CancellationToken cancellationToken)
    {
        var harness = new IngestionHarness();
        harness.Root = await harness.AddRootAsync(harness.Photos.Path, cancellationToken);
        return harness;
    }

    public async Task<RootRecord> AddRootAsync(string path, CancellationToken cancellationToken)
    {
        var canonical = RootPath.Canonicalize(path, out var error) ?? throw new InvalidOperationException(error);
        var (volume, relativePath) = await Volumes.ResolveAsync(canonical, cancellationToken)
            ?? throw new InvalidOperationException("The temp volume could not be read.");
        var (root, _) = await Database.WriteAsync(
            (connection, transaction) => VolumeStore.AddRoot(connection, transaction, volume.VolumeId, relativePath),
            cancellationToken);
        return root;
    }

    public Task<IngestionRunResult> RunAsync(CancellationToken cancellationToken) => Service.RunOnceAsync(cancellationToken);

    /// <summary>The catalog row for a file given relative to the photo folder, or null.</summary>
    public AssetRow? Asset(string relativeToPhotos) => Database.Read(connection =>
        AssetStore.GetByPath(connection, Root.VolumeId, Path.Combine(Root.RelativePath, relativeToPhotos)));

    public CatalogCounts Counts() => Database.Read(AssetStore.Count);

    public async ValueTask DisposeAsync()
    {
        Service.Dispose();
        await Database.DisposeAsync();
        Photos.Dispose();
        _data.Dispose();
    }
}

/// <summary>The real hasher, counting calls, with a hook that runs before each file.</summary>
internal sealed class CountingHasher : IFileHasher
{
    private readonly XxHash128FileHasher _inner = new();
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    /// <summary>Called with the 1-based call number before the file is read.</summary>
    public Action<int>? BeforeHash { get; set; }

    public void Reset() => Volatile.Write(ref _calls, 0);

    public ValueTask<byte[]> HashAsync(string path, CancellationToken cancellationToken)
    {
        var call = Interlocked.Increment(ref _calls);
        BeforeHash?.Invoke(call);
        cancellationToken.ThrowIfCancellationRequested();
        return _inner.HashAsync(path, cancellationToken);
    }
}

/// <summary>The real Windows probe, which a test can switch off to play an unplugged drive.</summary>
internal sealed class SwitchableProbe : IVolumeProbe
{
    private readonly IVolumeProbe _inner = OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600)
        ? new WindowsVolumeProbe()
        : throw new PlatformNotSupportedException();

    public bool Online { get; set; } = true;

    public VolumeIdentity? Probe(string path) => Online ? _inner.Probe(path) : null;

    public IReadOnlyList<VolumeIdentity> GetMounted() => Online ? _inner.GetMounted() : [];
}
