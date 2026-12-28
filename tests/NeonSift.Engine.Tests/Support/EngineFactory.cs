using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NeonSift.Engine.Volumes;
using NeonSift.Client;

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

    /// <summary>The real volume probe behind a switch, to play a drive being unplugged.</summary>
    internal SwitchableProbe Probe { get; } = new();

    /// <summary>The engine's scratch data folder.</summary>
    internal string DataDirectory => _data.Path;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Engine:DataDirectory", _data.Path);
        builder.UseSetting("Engine:VolumePollSeconds", "0.1");
        if (Token is not null)
        {
            builder.UseSetting(NeonSift.Contracts.EngineToken.ConfigurationKey, Token);
        }

        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IVolumeProbe>(Probe));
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
