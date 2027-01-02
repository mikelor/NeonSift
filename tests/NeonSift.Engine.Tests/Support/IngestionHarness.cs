using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Media;
using NeonSift.Engine.Power;
using NeonSift.Engine.Search;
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

    private readonly bool _thumbnails;
    private readonly CatalogOptions _options;
    private ModelStore _models = null!;

    private IngestionHarness(bool thumbnails)
    {
        _thumbnails = thumbnails;
        _options = new CatalogOptions(_data.Path);
        Database = new CatalogDatabase(_options, NullLogger<CatalogDatabase>.Instance);
        Volumes = new VolumeCatalog(Database, Probe, TimeProvider.System);
        Thumbnails = new ThumbnailCache(_options);
        Embedder = null!;
        Service = null!;
        Build();
    }

    /// <summary>
    /// Wires the pipeline as the engine does at start-up, around whatever model is in the
    /// models folder now. Calling it again plays an engine restart.
    /// </summary>
    private void Build()
    {
        Service?.Dispose();
        var configuration = new ConfigurationBuilder().Build();
        _models = new ModelStore(_options, configuration, NullLogger<ModelStore>.Instance);
        Embedder = new Embedder(
            _models, [Backend], configuration, NullLogger<Embedder>.Instance,
            FakeModel.Tokenizer);

        Throttle = new EmbedThrottle(Power, configuration, PowerClock, NullLogger<EmbedThrottle>.Instance);

        List<IPipelineStage> stages = [new HashStage(Database, Hasher, NullLogger<HashStage>.Instance)];
        if (_thumbnails)
        {
            stages.Add(new ThumbnailStage(Database, Codec, Thumbnails, NullLogger<ThumbnailStage>.Instance));
            stages.Add(new EmbedStage(Database, Embedder, Codec, Thumbnails, Throttle, NullLogger<EmbedStage>.Instance));
        }

        Index?.Dispose();
        // A clock that stands still: every look at the catalog costs nothing, so none is put off.
        Index = new SearchIndex(Database, new ManualClock(), NullLogger<SearchIndex>.Instance);
        Search = new SearchService(Index, Embedder, Database, new NeonSift.Engine.Data.FilteredLists(Database), new NeonSift.Engine.Data.PhotoPlaces(Database), Volumes, NullLogger<SearchService>.Instance);

        Service = new IngestionService(
            Database,
            Volumes,
            new Scanner(Database, _options, TimeProvider.System, NullLogger<Scanner>.Instance),
            stages,
            Hub,
            Embedder,
            Throttle,
            TimeProvider.System,
            configuration,
            NullLogger<IngestionService>.Instance);
    }

    /// <summary>
    /// Puts a (fake) model in the models folder and restarts the pipeline around it, running
    /// the same start-up check the engine runs.
    /// </summary>
    public async Task InstallModelAsync(CancellationToken cancellationToken, string version = "1", int dimensions = FakeBackend.DefaultDimensions)
    {
        FakeModel.Write(Path.Combine(_data.Path, "models"), version, dimensions);
        Backend.Dimensions = dimensions;
        await RestartAsync(cancellationToken);
    }

    /// <summary>Plays an engine restart: new embedder and stages, then the start-up check.</summary>
    public async Task RestartAsync(CancellationToken cancellationToken)
    {
        await Embedder.DisposeAsync();
        Build();
        if (Reconciler is { } before)
        {
            await before.StopAsync(cancellationToken);
            before.Dispose();
        }

        Reconciler = new EmbeddingReconciler(Database, _models, Embedder, NullLogger<EmbeddingReconciler>.Instance, Service, Lifetime);
        await Reconciler.StartAsync(cancellationToken);
    }

    public FakeBackend Backend { get; } = new();

    /// <summary>What tells the engine's services that it is closing, where a test plays that.</summary>
    public Microsoft.Extensions.Hosting.IHostApplicationLifetime? Lifetime { get; set; }

    /// <summary>The start-up check, once a model has been installed.</summary>
    public EmbeddingReconciler? Reconciler { get; private set; }

    /// <summary>What the machine says about its power and heat. Change it with <see cref="SetPower"/>.</summary>
    public FakePower Power { get; } = new();

    public ManualClock PowerClock { get; } = new();

    public EmbedThrottle Throttle { get; private set; } = null!;

    /// <summary>Changes the machine's power state and lets enough time pass for the engine to look again.</summary>
    public void SetPower(PowerSource source, int? passiveLimitPercent = 100)
    {
        Power.Reading = new PowerReading(source, passiveLimitPercent);
        PowerClock.Advance(TimeSpan.FromSeconds(3));
    }

    /// <summary>Where this engine looks for its model.</summary>
    /// <summary>The engine's own folder, where the catalog and the thumbnails are.</summary>
    public string DataDirectory => _data.Path;

    public string ModelsDirectory => Path.Combine(_data.Path, "models");

    public Embedder Embedder { get; private set; }

    public TempFolder Photos { get; } = new("neonsift-photos");

    public CatalogDatabase Database { get; }

    public SwitchableProbe Probe { get; } = new();

    public CountingHasher Hasher { get; } = new();

    public CountingCodec Codec { get; } = new();

    public ThumbnailCache Thumbnails { get; }

    public VolumeCatalog Volumes { get; }

    public IngestionStatusHub Hub { get; } = new();

    public IngestionService Service { get; private set; }

    public SearchIndex Index { get; private set; } = null!;

    /// <summary>Search over this catalog, wired as the engine wires it.</summary>
    public SearchService Search { get; private set; } = null!;

    public RootRecord Root { get; private set; } = null!;

    /// <summary>A harness whose photo folder is already a watched root.</summary>
    /// <param name="thumbnails">Adds the thumbnail and embedding stages; without them the pipeline stops after hashing.</param>
    /// <param name="model">Installs the fake model, so photos are embedded; without it they stop at browsable.</param>
    public static async Task<IngestionHarness> CreateAsync(CancellationToken cancellationToken, bool thumbnails = false, bool model = false)
    {
        var harness = new IngestionHarness(thumbnails || model);
        if (model)
        {
            await harness.InstallModelAsync(cancellationToken);
        }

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

    /// <summary>The whole catalog as the browse API lists it.</summary>
    public List<AssetListing> Listing() => Database.Read(connection => AssetStore.List(connection, 0, 1000));

    /// <summary>Every file in the thumbnail cache.</summary>
    public string[] CachedFiles() => Directory.Exists(Thumbnails.Root)
        ? Directory.GetFiles(Thumbnails.Root, "*", SearchOption.AllDirectories)
        : [];

    /// <summary>The stored embedding of an asset's content for the model in use, or null.</summary>
    public float[]? Embedding(AssetRow asset) => Database.Read(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ModelId FROM Models WHERE IsActive = 1;";
        return command.ExecuteScalar() is long modelId ? EmbeddingStore.Get(connection, asset.ContentHash!, modelId) : null;
    });

    public long EmbeddingRows() => Database.Read(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Embeddings;";
        return (long)command.ExecuteScalar()!;
    });

    public async ValueTask DisposeAsync()
    {
        if (Reconciler is { } reconciler)
        {
            await reconciler.StopAsync(CancellationToken.None);
            reconciler.Dispose();
        }

        Service.Dispose();
        Index.Dispose();
        await Embedder.DisposeAsync();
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

/// <summary>The real codec, counting decodes, with a hook that runs before each one.</summary>
internal sealed class CountingCodec : IImageCodec
{
    private int _decodes;

    public int Decodes => Volatile.Read(ref _decodes);

    /// <summary>Called with the 1-based decode number before the file is opened.</summary>
    public Action<int>? BeforeDecode { get; set; }

    public IReadOnlySet<string> DecodableMediaTypes => TestImages.Codec.DecodableMediaTypes;

    public void Reset() => Volatile.Write(ref _decodes, 0);

    public DecodedImage Decode(string path, string mediaType, int maxLongEdge)
    {
        var call = Interlocked.Increment(ref _decodes);
        BeforeDecode?.Invoke(call);
        return TestImages.Codec.Decode(path, mediaType, maxLongEdge);
    }

    public byte[] EncodeJpeg(PixelBuffer image, int maxLongEdge) => TestImages.Codec.EncodeJpeg(image, maxLongEdge);
}

/// <summary>The real Windows probe, which a test can switch off to play an unplugged drive.</summary>
internal sealed class SwitchableProbe : IVolumeProbe
{
    private readonly IVolumeProbe _inner = OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600)
        ? new WindowsVolumeProbe()
        : throw new PlatformNotSupportedException();

    public bool Online { get; set; } = true;

    /// <summary>
    /// The drive is listed when a run starts and gone by the time anything looks at it
    /// again: unplugged mid-run.
    /// </summary>
    public bool GoneAfterListing { get; set; }

    /// <summary>Every look fails, as a drive or share in a bad state can make it.</summary>
    public bool Throws { get; set; }

    /// <summary>While set, every look waits here, as a share does whose server is gone. Set it free to end the test.</summary>
    public ManualResetEventSlim? Stuck { get; set; }

    public VolumeIdentity? Probe(string path)
    {
        Stuck?.Wait(TimeSpan.FromMinutes(1));
        return Throws ? throw new IOException("The device is not ready.") : Online && !GoneAfterListing ? _inner.Probe(path) : null;
    }

    public IReadOnlyList<string> GetDrives() =>
        Throws ? throw new IOException("The device is not ready.") : Online ? _inner.GetDrives() : [];

    public IReadOnlyList<VolumeIdentity> GetMounted() =>
        Throws ? throw new IOException("The device is not ready.") : Online ? _inner.GetMounted() : [];
}

/// <summary>A machine whose power source and temperature a test decides.</summary>
internal sealed class FakePower : IPowerProbe
{
    private int _reads;

    public PowerReading Reading { get; set; } = new(PowerSource.Mains, 100);

    /// <summary>When set, reading the state fails with this.</summary>
    public Exception? Failure { get; set; }

    public int Reads => Volatile.Read(ref _reads);

    public PowerReading Read()
    {
        Interlocked.Increment(ref _reads);
        return Failure is { } failure ? throw failure : Reading;
    }
}
