using NeonSift.Client;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

public sealed class SystemEndpointTests(EngineFactory factory) : IClassFixture<EngineFactory>
{
    [Fact]
    public async Task System_endpoint_describes_the_engine_through_the_typed_client()
    {
        var client = new NeonSiftHttpClient(factory.CreateClient());

        var info = await client.GetSystemInfoAsync(TestContext.Current.CancellationToken);

        Assert.False(string.IsNullOrWhiteSpace(info.Version));
        Assert.False(string.IsNullOrWhiteSpace(info.Architecture));
        Assert.Equal("none", info.Backend);                       // the test host has no model installed
        Assert.StartsWith("siglip2-base-patch16-224", info.Model, StringComparison.Ordinal);
        Assert.Contains("is not installed", info.ModelProblem, StringComparison.Ordinal);
        Assert.False(info.IsNativeAot, "The test host runs under the JIT.");
        Assert.True(info.StartedAtUtc <= DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task System_endpoint_uses_camel_case_json()
    {
        var json = await factory.CreateClient()
            .GetStringAsync("/api/v1/system", TestContext.Current.CancellationToken);

        Assert.Contains("\"isNativeAot\"", json, StringComparison.Ordinal);
    }
}
