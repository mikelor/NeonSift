using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Client;

namespace NeonSift.Web.Tests;

/// <summary>The web host shows the engine its token, and shows the browser nothing of it.</summary>
public sealed class EngineTokenTests
{
    private const string Key = "0123456789abcdef0123456789abcdef_grid";
    private const string EngineTokenValue = "a-token-for-this-test-of-at-least-32-characters";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(EngineTokenValue, "Bearer " + EngineTokenValue)]
    [InlineData(null, null)]
    public async Task Calls_to_the_engine_carry_the_token_when_there_is_one(string? configured, string? expected)
    {
        using var engine = new RecordingEngine();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("services:engine:http:0", "http://engine.test:5310");
            if (configured is not null)
            {
                builder.UseSetting("Engine:Token", configured);
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient("engine-thumbnails").ConfigurePrimaryHttpMessageHandler(() => engine);
                services.AddHttpClient("INeonSiftClient").ConfigurePrimaryHttpMessageHandler(() => engine);
                services.AddSingleton<IStartupFilter>(ComesFrom.ThisMachine);
            });
        });
        using var browser = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var thumbnail = await browser.GetAsync($"/thumbs/{Key}", Token);
        using var scope = factory.Services.CreateScope();

        // As a screen session on the engine's machine is told it is (Routes.razor).
        scope.ServiceProvider.GetRequiredService<EngineIdentity>().BecomeOwner(scope.ServiceProvider.GetRequiredService<LaunchToken>().Value);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => scope.ServiceProvider.GetRequiredService<INeonSiftClient>().GetVolumesAsync(Token));

        Assert.Equal(2, engine.Authorizations.Count);
        Assert.All(engine.Authorizations, seen => Assert.Equal(expected, seen));

        // Nothing the browser gets back names the token.
        Assert.DoesNotContain(thumbnail.Headers, header => header.Value.Any(value => value.Contains(EngineTokenValue, StringComparison.Ordinal)));
        Assert.DoesNotContain(EngineTokenValue, await thumbnail.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_that_is_nobody_sends_the_engine_nothing()
    {
        using var engine = new RecordingEngine();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("services:engine:http:0", "http://engine.test:5310");
            builder.ConfigureTestServices(services => services.AddHttpClient("INeonSiftClient").ConfigurePrimaryHttpMessageHandler(() => engine));
        });
        using var scope = factory.Services.CreateScope();

        // Matters most for an engine started by hand with no token, which takes a call with no token as the owner's.
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => scope.ServiceProvider.GetRequiredService<INeonSiftClient>().GetVolumesAsync(Token));

        Assert.Empty(engine.Authorizations);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Unauthorized, 1)]      // removed while its page was open
    [InlineData(true, HttpStatusCode.Forbidden, 0)]         // asked for something a device may not have
    [InlineData(true, HttpStatusCode.NotFound, 0)]
    [InlineData(false, HttpStatusCode.Unauthorized, 0)]     // the owner is never sent to pair
    public async Task A_device_the_engine_no_longer_knows_is_told_so_once_however_many_calls_are_refused(bool device, HttpStatusCode answer, int told)
    {
        using var engine = new RecordingEngine { Answer = answer };
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("services:engine:http:0", "http://engine.test:5310");
            builder.ConfigureTestServices(services => services.AddHttpClient("INeonSiftClient").ConfigurePrimaryHttpMessageHandler(() => engine));
        });
        using var scope = factory.Services.CreateScope();
        var identity = scope.ServiceProvider.GetRequiredService<EngineIdentity>();
        var raised = 0;
        identity.DeviceRefused += () => raised++;
        if (device)
        {
            identity.BecomeDevice(new string('d', 64));
        }
        else
        {
            identity.BecomeOwner(EngineTokenValue);
        }

        var client = scope.ServiceProvider.GetRequiredService<INeonSiftClient>();
        for (var call = 0; call < 3; call++)
        {
            // The screen that asked still gets the engine's answer, as an error it shows.
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetVolumesAsync(Token));
        }

        Assert.Equal(3, engine.Authorizations.Count);
        Assert.Equal(told, raised);
        Assert.Equal(told == 1, identity.WasRefused);
    }

    private sealed class RecordingEngine : HttpMessageHandler
    {
        public List<string?> Authorizations { get; } = [];

        public HttpStatusCode Answer { get; init; } = HttpStatusCode.NotFound;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Authorizations)
            {
                Authorizations.Add(request.Headers.Authorization?.ToString());
            }

            return Task.FromResult(new HttpResponseMessage(Answer));
        }
    }
}
