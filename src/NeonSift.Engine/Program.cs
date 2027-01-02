using NeonSift.Contracts;
using NeonSift.Engine.Api;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Inference.Backends;
using NeonSift.Engine.Inference.Fetch;
using NeonSift.Engine.Inference.Npu;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Map;
using NeonSift.Engine.Media;
using NeonSift.Engine.Media.Wic;
using NeonSift.Engine.Power;
using NeonSift.Engine.Search;
using NeonSift.Engine.Volumes;

var builder = WebApplication.CreateSlimBuilder(args);

builder.AddServiceDefaults();

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, NeonSiftJsonContext.Default));

builder.Services.AddSingleton(services => CatalogOptions.FromConfiguration(services.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton<CatalogDatabase>();
builder.Services.AddSingleton<PhotoPlaces>();
builder.Services.AddSingleton<FilteredLists>();
builder.Services.AddSingleton<PlaceGroupLists>();
builder.Services.AddSingleton(TimeProvider.System);

if (!OperatingSystem.IsWindowsVersionAtLeast(10))
{
    throw new PlatformNotSupportedException(
        "The NeonSift engine identifies storage volumes and decodes images through Windows APIs.");
}

builder.Services.AddHostedService<StopWhenInputCloses>();

// Other devices: off unless whoever starts the engine turns it on (design 6.3).
builder.AddLanListener();
builder.Services.AddSingleton<PairingCodes>();
builder.Services.AddSingleton<DeviceRegistry>();

builder.Services.AddSingleton<IVolumeProbe, WindowsVolumeProbe>();
builder.Services.AddSingleton<VolumeCatalog>();
builder.Services.AddHostedService<VolumeMonitor>();

builder.Services.AddSingleton<IImageCodec, WicImageCodec>();
builder.Services.AddSingleton<ThumbnailCache>();
builder.Services.AddHostedService<ThumbnailCacheSweep>();

builder.Services.AddSingleton<MapConsent>();                             // the map's pictures, from OpenStreetMap's
builder.Services.AddSingleton<MapServerChoiceFile>();                    // server or one the person chose, and only
builder.Services.AddSingleton(services => new MapTiles(                  // after they said yes to it
    services.GetRequiredService<CatalogOptions>(),
    services.GetRequiredService<MapConsent>(),
    services.GetRequiredService<MapServerChoiceFile>(),
    services.GetRequiredService<TimeProvider>(),
    services.GetRequiredService<ILogger<MapTiles>>()));
builder.Services.AddHostedService<MapTilesCleanUp>();

builder.Services.AddSingleton<IPowerProbe, WindowsPowerProbe>();
builder.Services.AddSingleton<EmbedThrottle>();
builder.Services.AddHostedService<PowerWatcher>();

builder.Services.AddSingleton<ModelStore>();
builder.Services.AddSingleton(ModelSource.BuiltIn);                      // where the model is downloaded from,
builder.Services.AddSingleton(_ => new ModelFetcher());                  // which happens only when the person
builder.Services.AddSingleton<ModelSetupService>();                      // at the computer asks for it
builder.Services.AddSingleton<INpuProvider, WindowsMlNpuProvider>();   // Qualcomm's software, which Windows installs
builder.Services.AddSingleton<NpuConsent>();                             // and only after the person said yes
builder.Services.AddSingleton<NpuSetupService>();
builder.Services.AddSingleton<IEmbeddingBackend, QnnHtpBackend>();   // `auto` takes the first that can run here: the NPU,
builder.Services.AddSingleton<IEmbeddingBackend, CpuBackend>();      // then the CPU, which every PC has
builder.Services.AddSingleton<Embedder>();
builder.Services.AddHostedService<EmbeddingReconciler>();         // before ingestion starts

builder.Services.AddSingleton(services => new SearchIndex(
    services.GetRequiredService<CatalogDatabase>(),
    services.GetRequiredService<TimeProvider>(),
    services.GetRequiredService<ILogger<SearchIndex>>(),
    services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping));     // a long load gives way when the engine stops
builder.Services.AddSingleton<SearchService>();
builder.Services.AddSingleton<SearchIndexWarmup>();                 // after the reconciler, and before ingestion, whose
builder.Services.AddHostedService(services => services.GetRequiredService<SearchIndexWarmup>());      // first scan waits for it

builder.Services.AddSingleton<Scanner>();
builder.Services.AddSingleton<IFileHasher, XxHash128FileHasher>();
builder.Services.AddSingleton<IPipelineStage, HashStage>();   // stages run in registration order
builder.Services.AddSingleton<IPipelineStage, ThumbnailStage>();
builder.Services.AddSingleton<IPipelineStage, EmbedStage>();
builder.Services.AddSingleton<IngestionStatusHub>();
builder.Services.AddSingleton<IngestionService>();
builder.Services.AddHostedService(services => services.GetRequiredService<IngestionService>());
builder.Services.AddHostedService<IdleEncoders>();
builder.Services.AddSingleton<IFolderWatching, WindowsFolderWatching>();
builder.Services.AddSingleton<FolderWatchingChoice>();
builder.Services.AddSingleton<LiveFolders>();
builder.Services.AddHostedService(services => services.GetRequiredService<LiveFolders>());

var app = builder.Build();

// Open the catalog and run migrations now, so a database this build cannot read stops
// startup instead of failing the first request.
app.Services.GetRequiredService<CatalogDatabase>();

app.UseTokenGate();
app.AnnounceAddress();

// In every environment: the installed engine runs as Production, and the app that started
// it has only /health to ask whether it is up. It answers "Healthy" and nothing about the
// library, on loopback.
app.MapDefaultEndpoints(outsideDevelopment: true);

var api = app.MapGroup("/api/v1");
api.MapSystemEndpoints();
api.MapRootEndpoints();
api.MapIngestionEndpoints();
api.MapAssetEndpoints();
api.MapAlbumEndpoints();
api.MapTagEndpoints();
api.MapKeepEndpoints();
api.MapSearchEndpoints();
api.MapDeviceEndpoints();
api.MapMapEndpoints();

app.Run();

/// <summary>Entry point; public so integration tests can host the engine in-process.</summary>
public partial class Program;
