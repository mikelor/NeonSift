using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>The engine started with a token answers only callers that hold it (design 6.3).</summary>
public sealed class TokenGateTests : IAsyncDisposable
{
    private static readonly string s_token = EngineToken.Create();

    private readonly EngineFactory _factory = new() { Token = s_token };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private HttpClient Client(string? token)
    {
        var http = _factory.CreateClient();
        EngineToken.Apply(http, token);
        return http;
    }

    public static TheoryData<string> Endpoints =>
    [
        "/api/v1/system", "/api/v1/assets", "/api/v1/roots", "/api/v1/volumes", "/api/v1/ingestion/status",
        "/api/v1/ingestion/events", "/api/v1/thumbs/0123456789abcdef0123456789abcdef-g", "/api/v1/nothing-here",
    ];

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Without_the_token_every_api_address_is_refused_and_says_nothing(string path)
    {
        using var response = await Client(token: null).GetAsync(path, HttpCompletionOption.ResponseHeadersRead, Token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, response.Content.Headers.ContentLength ?? (await response.Content.ReadAsByteArrayAsync(Token)).Length);
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData("")]
    [InlineData("00000000000000000000000000000000000000000000000000000000000000000")]
    public async Task A_wrong_token_is_refused_whatever_its_length(string wrong)
    {
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + wrong);

        using var response = await http.GetAsync("/api/v1/system", Token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_token_that_is_nearly_right_or_sent_another_way_is_refused()
    {
        var nearly = s_token[..^1] + (s_token[^1] == '0' ? '1' : '0');
        using var almost = await Client(nearly).GetAsync("/api/v1/system", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, almost.StatusCode);

        // Only the Authorization header counts: not the address, not another scheme.
        using var inQuery = await Client(token: null).GetAsync($"/api/v1/system?token={s_token}", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, inQuery.StatusCode);

        var basic = _factory.CreateClient();
        basic.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", s_token);
        using var otherScheme = await basic.GetAsync("/api/v1/system", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, otherScheme.StatusCode);
    }

    [Fact]
    public async Task With_the_token_the_client_works_as_before_including_the_event_stream()
    {
        INeonSiftClient client = new NeonSiftHttpClient(Client(s_token));

        // This test assembly is given its version by the same property as the engine (Directory.Build.props).
        var built = typeof(TokenGateTests).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
        Assert.Equal(built, (await client.GetSystemInfoAsync(Token)).Version);
        Assert.Empty(await client.GetRootsAsync(Token));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await foreach (var status in client.WatchIngestionAsync(timeout.Token))
        {
            Assert.IsType<Idle>(status);
            break;
        }
    }

    [Fact]
    public async Task Health_stays_open_so_a_supervisor_can_tell_starting_from_refused()
    {
        using var response = await Client(token: null).GetAsync("/health", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_token_is_not_in_anything_the_engine_logs_or_reports()
    {
        var logged = new CollectingLoggerProvider();
        await using var factory = new EngineFactory { Token = s_token };
        using var watched = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddLogging(logging =>
            logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logged))));

        var http = watched.CreateClient();
        EngineToken.Apply(http, s_token);
        var system = await http.GetStringAsync("/api/v1/system", Token);
        using var refused = await watched.CreateClient().GetAsync("/api/v1/system", Token);

        Assert.DoesNotContain(s_token, system, StringComparison.Ordinal);
        Assert.NotEmpty(logged.Lines);
        Assert.DoesNotContain(logged.Lines, line => line.Contains(s_token, StringComparison.Ordinal));
        Assert.Contains(logged.Lines, line => line.Contains("only requests that carry this launch's token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_photos_are_filtered_by_is_not_in_the_log_of_a_request()
    {
        var logged = new CollectingLoggerProvider();

        // As when the engine is started where its appsettings.json is not found.
        await using var factory = new EngineFactory { Settings = { ["Logging:LogLevel:Microsoft.AspNetCore"] = "Information" } };
        using var watched = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddLogging(logging => logging.AddProvider(logged))));

        using var response = await watched.CreateClient().GetAsync("/api/v1/assets?camera=secretcamera&volumeId=11111111-1111-1111-1111-111111111111&folder=secretfolder", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(logged.Lines, line => line.Contains("/assets", StringComparison.Ordinal));      // the request was logged, by its route
        Assert.DoesNotContain(logged.Lines, line => line.Contains("secret", StringComparison.Ordinal));
    }

    [Fact]
    public void A_token_too_short_to_be_a_secret_stops_the_engine_from_starting()
    {
        using var factory = new EngineFactory { Token = "letmein" };

        var failure = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("shorter than 32 characters", failure.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("letmein", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_token_set_the_api_is_open_and_the_engine_says_so_at_start()
    {
        var logged = new CollectingLoggerProvider();
        await using var factory = new EngineFactory();
        using var watched = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddLogging(logging => logging.AddProvider(logged))));

        using var response = await watched.CreateClient().GetAsync("/api/v1/system", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(logged.Lines, line => line.Contains("No Engine:Token is set", StringComparison.Ordinal));
    }

    [Fact]
    public void New_tokens_are_long_and_never_the_same()
    {
        var tokens = Enumerable.Range(0, 50).Select(_ => EngineToken.Create()).ToHashSet();

        Assert.Equal(50, tokens.Count);
        Assert.All(tokens, token => Assert.Equal(64, token.Length));
    }

    private sealed class CollectingLoggerProvider : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines;

        public ILogger CreateLogger(string categoryName) => new Collector(_lines);

        public void Dispose()
        {
        }

        private sealed class Collector(System.Collections.Concurrent.ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue(formatter(state, exception) + exception);
        }
    }
}
