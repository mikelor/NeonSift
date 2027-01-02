using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace NeonSift.Web.Tests;

/// <summary>The web host with a stand-in for the engine behind it.</summary>
public sealed class ThumbnailForwarderTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef_grid";
    private static readonly byte[] s_jpeg = [0xFF, 0xD8, 1, 2, 3, 0xFF, 0xD9];

    private readonly FakeEngine _engine = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _browser;

    public ThumbnailForwarderTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            // Where service discovery would find the engine under Aspire.
            builder.UseSetting("services:engine:http:0", "http://engine.test:5310");
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient("engine-thumbnails").ConfigurePrimaryHttpMessageHandler(() => _engine);
                services.AddSingleton<IStartupFilter>(ComesFrom.ThisMachine);
            });
        });
        _browser = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    public void Dispose()
    {
        _browser.Dispose();
        _factory.Dispose();
        _engine.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_thumbnail_comes_from_the_engine_with_its_caching_and_nothing_else()
    {
        _engine.Respond = _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(s_jpeg) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            response.Headers.CacheControl = CacheControlHeaderValue.Parse("private, max-age=31536000, immutable");
            response.Headers.ETag = new EntityTagHeaderValue($"\"{Key}\"");
            response.Headers.Add("Set-Cookie", "engine=secret");
            response.Headers.Add("X-Engine-Internal", "D:\\somewhere");
            return response;
        };

        using var response = await _browser.GetAsync($"/thumbs/{Key}", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(s_jpeg, await response.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(s_jpeg.Length, response.Content.Headers.ContentLength);
        Assert.Equal($"\"{Key}\"", response.Headers.ETag?.Tag);
        Assert.True(response.Headers.CacheControl is { Private: true, MaxAge.TotalDays: >= 365 });
        Assert.Contains("immutable", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.False(response.Headers.Contains("X-Engine-Internal"));

        var request = Assert.Single(_engine.Requests);
        Assert.Equal((HttpMethod.Get, $"/api/v1/thumbs/{Key}", "engine.test"), (request.Method, request.Path, request.Host));
    }

    [Fact]
    public async Task A_picture_of_the_map_comes_from_the_engine_to_be_asked_about_again_each_time()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1];
        _engine.Respond = request =>
        {
            if (request.IfNoneMatch == "\"a\"")
            {
                return new HttpResponseMessage(HttpStatusCode.NotModified) { Headers = { ETag = new EntityTagHeaderValue("\"a\"") } };
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            response.Headers.CacheControl = CacheControlHeaderValue.Parse("private, no-cache");
            response.Headers.ETag = new EntityTagHeaderValue("\"a\"");
            return response;
        };

        using var response = await _browser.GetAsync("/map/tiles/12/655/1430", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(png, await response.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl is { Private: true, NoCache: true });
        Assert.Equal("/api/v1/map/tiles/12/655/1430", Assert.Single(_engine.Requests).Path);

        using var again = new HttpRequestMessage(HttpMethod.Get, "/map/tiles/12/655/1430");
        again.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"a\""));
        using var unchanged = await _browser.SendAsync(again, Token);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
    }

    [Fact]
    public async Task That_the_map_is_off_is_passed_on_without_a_picture()
    {
        _engine.Respond = _ => new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("{}") };

        using var response = await _browser.GetAsync("/map/tiles/0/0/0", Token);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
    }

    [Fact]
    public async Task What_is_not_a_picture_is_never_passed_on_as_another_kind()
    {
        _engine.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<script>", System.Text.Encoding.UTF8, "text/html") };

        using var response = await _browser.GetAsync("/map/tiles/0/0/0", Token);

        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
    }

    [Theory]
    [InlineData("1/2/0")]
    [InlineData("1/0/2")]
    [InlineData("1/-1/0")]
    [InlineData("23/0/0")]
    [InlineData("1/0/0/0")]
    [InlineData("1/0")]
    [InlineData("a/0/0")]
    [InlineData("1/0/0.png")]
    [InlineData("1/0/..%2F..%2Froots")]
    public async Task A_place_that_is_not_on_the_map_never_reaches_the_engine(string tile)
    {
        using var response = await _browser.GetAsync($"/map/tiles/{tile}", Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_engine.Requests);
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF_grid")]
    [InlineData("0123456789abcdef0123456789abcdef_grid.jpg")]
    [InlineData("0123456789abcdef0123456789abcdef_huge")]
    [InlineData("..%2F..%2Fapi%2Fv1%2Froots")]
    [InlineData("..%5C..%5Ccatalog.db")]
    [InlineData("0123456789abcdef0123456789abcdef_grid%3Fx=1")]
    [InlineData("0123456789abcdef0123456789abcdef_grid%2F..%2F..%2Froots")]
    public async Task Anything_that_is_not_a_thumbnail_key_is_not_found_and_never_reaches_the_engine(string key)
    {
        using var response = await _browser.GetAsync($"/thumbs/{key}", Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_engine.Requests);
    }

    [Fact]
    public async Task A_browser_that_already_has_the_thumbnail_is_told_so()
    {
        _engine.Respond = request => request.IfNoneMatch == $"\"{Key}\""
            ? new HttpResponseMessage(HttpStatusCode.NotModified) { Headers = { ETag = new EntityTagHeaderValue($"\"{Key}\"") } }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(s_jpeg) };

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/thumbs/{Key}");
        request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{Key}\""));
        using var response = await _browser.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal($"\"{Key}\"", response.Headers.ETag?.Tag);
    }

    [Fact]
    public async Task A_thumbnail_being_made_again_is_passed_on_at_once_with_when_to_come_back()
    {
        _engine.Respond = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(5)) } };

        var started = DateTime.UtcNow;
        using var response = await _browser.GetAsync($"/thumbs/{Key}", Token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);

        // Asked once: the browser does the coming back, the host does not wait on its behalf.
        Assert.Single(_engine.Requests);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task A_thumbnail_the_engine_does_not_have_is_not_found()
    {
        _engine.Respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        using var response = await _browser.GetAsync($"/thumbs/{Key}", Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task An_engine_error_is_a_bad_gateway_without_the_engines_words()
    {
        _engine.Respond = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("stack trace at D:\\somewhere") };

        using var response = await _browser.GetAsync($"/thumbs/{Key}", Token);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
    }

    [Fact]
    public async Task An_engine_that_is_not_running_is_unavailable_for_now_not_an_error_page()
    {
        _engine.Respond = _ => throw new HttpRequestException("connection refused");

        using var response = await _browser.GetAsync($"/thumbs/{Key}", Token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
    }

    private sealed record Seen(HttpMethod Method, string Path, string Host, string? IfNoneMatch);

    private sealed class FakeEngine : HttpMessageHandler
    {
        private readonly List<Seen> _requests = [];

        public Func<Seen, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        public IReadOnlyList<Seen> Requests
        {
            get
            {
                lock (_requests)
                {
                    return [.. _requests];
                }
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var seen = new Seen(
                request.Method,
                request.RequestUri!.PathAndQuery,
                request.RequestUri.Host,
                request.Headers.TryGetValues("If-None-Match", out var values) ? string.Join(",", values) : null);
            lock (_requests)
            {
                _requests.Add(seen);
            }

            return Task.FromResult(Respond(seen));
        }
    }
}
