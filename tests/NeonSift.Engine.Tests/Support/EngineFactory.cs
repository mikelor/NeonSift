using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Inference.Fetch;
using NeonSift.Engine.Inference.Npu;
using NeonSift.Engine.Map;
using NeonSift.Engine.Volumes;
using NeonSift.Client;
using NeonSift.Engine.Data;
using Microsoft.Extensions.Logging;

namespace NeonSift.Engine.Tests.Support;

/// <summary>
/// Hosts the engine in memory with its catalog in a scratch folder, so tests never touch
/// the real catalog under the user's profile.
/// </summary>
public sealed class EngineFactory : WebApplicationFactory<Program>
{
    private readonly TempFolder _data = new("neonsift-data");

    public INeonSiftClient CreateNeonSiftClient() => new NeonSiftHttpClient(CreateClient());

    /// <summary>The token the engine is started with; null (the default) leaves the API open, as a hand-started engine is.</summary>
    public string? Token { get; init; }

    /// <summary>Further settings for the engine, as configuration keys.</summary>
    public Dictionary<string, string> Settings { get; } = [];

    /// <summary>
    /// The port requests are played as arriving on. Set to the LAN port (with LAN access on
    /// in <see cref="Settings"/>) they are requests from the network; left at zero they are loopback's.
    /// </summary>
    public int ArrivesOnPort { get; set; }

    /// <summary>The address requests are played as coming from; null is the test server's own "no address".</summary>
    public System.Net.IPAddress? ArrivesFrom { get; set; }

    /// <summary>Windows' provider catalog, played, so no test asks the real one for anything.</summary>
    internal FakeNpuProvider Npu { get; } = new();

    /// <summary>
    /// The servers a model is downloaded from, played, so no test reaches the internet. Left
    /// alone it has nothing and answers 404; with <see cref="TinyModel"/> it has that model.
    /// </summary>
    internal FakeModelHost ModelHost { get; } = new();

    /// <summary>OpenStreetMap's server, played, so no test asks the real one for anything.</summary>
    internal FakeTileServer TileServer { get; } = new();

    /// <summary>Has the engine expect, and know where to download, a model of a few bytes in place of the real one.</summary>
    public bool TinyModel { get; init; }

    /// <summary>The real volume probe behind a switch, to play a drive being unplugged.</summary>
    internal SwitchableProbe Probe { get; } = new();

    /// <summary>The watch on folders to use in place of the one Windows offers, when a test brings its own.</summary>
    internal NeonSift.Engine.Ingestion.IFolderWatching? Watching { get; set; }

    /// <summary>What reads files for their hashes, when a test wants to count or hold the reading.</summary>
    internal NeonSift.Engine.Ingestion.IFileHasher? Hasher { get; set; }

    /// <summary>The engine's scratch data folder.</summary>
    internal string DataDirectory => _data.Path;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Engine:DataDirectory", _data.Path);
        builder.UseSetting("Engine:VolumePollSeconds", "0.1");

        // Off unless a test turns it on: a test says when its folders are scanned.
        builder.UseSetting(NeonSift.Engine.Ingestion.LiveFolders.EnabledKey, "false");
        if (Token is not null)
        {
            builder.UseSetting(NeonSift.Contracts.EngineToken.ConfigurationKey, Token);
        }

        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
        if (TinyModel)
        {
            var models = Path.Combine(_data.Path, "models");
            Directory.CreateDirectory(models);
            File.WriteAllText(Path.Combine(models, ModelStore.ManifestFileName), FakeModel.Manifest());
            ModelHost.Files[Support.TinyModel.Archive] = Support.TinyModel.Zip();
            ModelHost.Files[Support.TinyModel.Tokenizer] = Support.TinyModel.TokenizerFile;
        }

        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton(new ModelFetcher(ModelHost)));
            services.Replace(ServiceDescriptor.Singleton(provider => new MapTiles(
                provider.GetRequiredService<CatalogOptions>(),
                provider.GetRequiredService<MapConsent>(),
                provider.GetRequiredService<MapServerChoiceFile>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILogger<MapTiles>>(),
                TileServer)));
            if (TinyModel)
            {
                services.Replace(ServiceDescriptor.Singleton(Support.TinyModel.Source()));
            }

            services.Replace(ServiceDescriptor.Singleton<IVolumeProbe>(Probe));
            services.Replace(ServiceDescriptor.Singleton<INpuProvider>(Npu));
            if (Watching is not null)
            {
                services.Replace(ServiceDescriptor.Singleton(Watching));
            }

            if (Hasher is not null)
            {
                services.Replace(ServiceDescriptor.Singleton(Hasher));
            }

            services.AddSingleton<IStartupFilter>(new ArrivalPort(this));
        });
    }

    private sealed class ArrivalPort(EngineFactory factory) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.LocalPort = factory.ArrivesOnPort;
                if (factory.ArrivesFrom is { } from)
                {
                    context.Connection.RemoteIpAddress = from;
                }

                return following(context);
            });
            next(app);
        };
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        _data.Dispose();
    }
}
