using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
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

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseSetting("Engine:DataDirectory", _data.Path);

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        _data.Dispose();
    }
}
