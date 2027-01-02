using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NeonSift.Web.Tests;

/// <summary>A search is in the page's address (design 8.6), and what people search for is not written down.</summary>
public sealed class AddressLogTests
{
    [Fact]
    public async Task What_is_searched_for_and_filtered_by_reaches_no_log()
    {
        using var lines = new Lines();
        using var engine = new Engine();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("services:engine:http:0", "http://engine.test:5310");

            // As when the host is started where its appsettings.json is not found.
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Information");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILoggerProvider>(lines);
                services.AddHttpClient("INeonSiftClient").ConfigurePrimaryHttpMessageHandler(() => engine);
                services.AddSingleton<IStartupFilter>(ComesFrom.Address("127.0.0.1"));
            });
        });
        using var browser = factory.CreateClient();

        using var search = await browser.GetAsync("/?q=secretword&folder=secretfolder&volume=11111111-1111-1111-1111-111111111111", TestContext.Current.CancellationToken);
        using var list = await browser.GetAsync("/?camera=secretcamera", TestContext.Current.CancellationToken);

        // The page was made, with its list asked for by the filter, and something was logged about it.
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains(engine.Asked, address => address.Contains("secretcamera", StringComparison.Ordinal));
        Assert.Contains(lines.Written, line => line.Contains("engine", StringComparison.Ordinal));
        Assert.DoesNotContain(lines.Written, line => line.Contains("secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Which_part_of_the_map_is_looked_at_reaches_no_log()
    {
        using var lines = new Lines();
        using var engine = new Engine();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("services:engine:http:0", "http://engine.test:5310");
            builder.UseSetting("Logging:LogLevel:Default", "Information");
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Information");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILoggerProvider>(lines);
                services.AddHttpClient(ThumbnailForwarder.EngineClient).ConfigurePrimaryHttpMessageHandler(() => engine);
                services.AddSingleton<IStartupFilter>(ComesFrom.Address("127.0.0.1"));
            });
        });
        using var browser = factory.CreateClient();

        using var tile = await browser.GetAsync("/map/tiles/12/655/1430", TestContext.Current.CancellationToken);

        Assert.Contains(engine.Asked, address => address.EndsWith("/map/tiles/12/655/1430", StringComparison.Ordinal));
        Assert.NotEmpty(lines.Written);
        Assert.DoesNotContain(lines.Written, line => line.Contains("655/1430", StringComparison.Ordinal));
    }

    private sealed class Engine : HttpMessageHandler
    {
        public ConcurrentQueue<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Enqueue(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
        }
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Written { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Written.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
