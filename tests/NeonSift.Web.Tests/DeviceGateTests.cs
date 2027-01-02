using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Contracts;

namespace NeonSift.Web.Tests;

/// <summary>A browser on another device reaches the library only after pairing, and loses it when removed (sprint 10).</summary>
public sealed class DeviceGateTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef_grid";
    private const string Launch = "this-launch's-token-of-at-least-32-characters";
    private const string DeviceToken = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string Phone = "192.168.4.37";

    private readonly StandInEngine _engine = new();
    private readonly string _data = Directory.CreateTempSubdirectory("neonsift-web-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_data, recursive: true);
    }

    private WebApplicationFactory<Program> Host(string? from, bool lan = true) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseSetting("services:engine:http:0", "http://engine.test:5310");
        builder.UseSetting("Engine:Token", Launch);
        builder.UseSetting("Engine:Lan:Enabled", lan ? "true" : "false");
        builder.UseSetting("Engine:DataDirectory", _data);
        builder.ConfigureTestServices(services =>
        {
            foreach (var name in (string[])["engine-thumbnails", "engine-anonymous", "INeonSiftClient"])
            {
                services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => _engine);
            }

            services.AddSingleton<IStartupFilter>(ComesFrom.Address(from));
        });
    });

    private static HttpClient Browser(WebApplicationFactory<Program> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static HttpRequestMessage Page(string path, string? cookie = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.ParseAdd("text/html");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return request;
    }

    /// <summary>Pairs through the form and returns the cookie the browser was given, as it would send it back.</summary>
    private async Task<string> PairAsync(HttpClient browser)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "123 456", ["name"] = "" });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/pair") { Content = form };
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (iPhone; CPU iPhone OS 20_0 like Mac OS X)");
        using var response = await browser.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.OriginalString);
        var set = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith(DeviceGate.CookieName + "=", set, StringComparison.Ordinal);
        Assert.Contains("httponly", set, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", set, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", set, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(DeviceToken, set, StringComparison.OrdinalIgnoreCase);
        return set.Split(';')[0];
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/folders")]
    [InlineData("/engine")]
    public async Task An_unpaired_browser_on_another_device_is_sent_to_the_pairing_page(string path)
    {
        await using var host = Host(from: Phone);
        using var response = await Browser(host).SendAsync(Page(path), Token);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/pair", response.Headers.Location?.OriginalString);
        Assert.Empty(_engine.Seen);
    }

    [Theory]
    [InlineData("GET", "/thumbs/" + Key)]
    [InlineData("GET", "/map/tiles/1/0/0")]
    [InlineData("POST", "/_blazor/negotiate")]
    [InlineData("GET", "/_blazor")]
    [InlineData("GET", "/health")]
    [InlineData("GET", "/alive")]
    public async Task An_unpaired_browser_gets_no_pictures_no_live_connection_and_nothing_else(string method, string path)
    {
        await using var host = Host(from: Phone);
        using var response = await Browser(host).SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        Assert.Empty(_engine.Seen);
    }

    [Fact]
    public async Task The_pairing_page_says_what_to_do_and_shows_nothing_of_the_library()
    {
        await using var host = Host(from: Phone);
        var html = await Browser(host).GetStringAsync("/pair", Token);

        Assert.Contains("Pair this device", html, StringComparison.Ordinal);
        Assert.Contains("name=\"code\"", html, StringComparison.Ordinal);
        Assert.Contains("Show a pairing code", html, StringComparison.Ordinal);
        Assert.DoesNotContain("blazor", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Launch, html, StringComparison.Ordinal);
        Assert.Empty(_engine.Seen);
    }

    [Fact]
    public async Task A_wrong_code_says_so_and_leaves_the_browser_unpaired()
    {
        _engine.CodeIsRight = false;
        await using var host = Host(from: Phone);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "000000", ["name"] = "<b>Pat's</b> phone" });
        using var response = await Browser(host).PostAsync("/pair", form, Token);
        var html = await response.Content.ReadAsStringAsync(Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Contains("That code is not right, or it has run out", html, StringComparison.Ordinal);

        // What was typed comes back in the form as text, not as markup.
        Assert.DoesNotContain("<b>Pat", html, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;Pat", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_address_that_keeps_sending_wrong_codes_is_no_longer_passed_on_to_the_engine()
    {
        _engine.CodeIsRight = false;
        await using var host = Host(from: Phone);
        var browser = Browser(host);
        for (var guess = 0; guess < 8; guess++)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "000000" });
            using var response = await browser.PostAsync("/pair", form, Token);

            // The same answer every time: nothing says the guesses ran out.
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("That code is not right, or it has run out", await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        }

        // The engine heard only the first few, so the code's own guesses are not used up.
        Assert.Equal(5, _engine.Seen.Count(seen => seen.Path == "/api/v1/pairing/claim"));
    }

    [Fact]
    public async Task Pairing_is_asked_of_the_engine_as_nobody_and_gives_the_browser_a_cookie_that_does_not_show_the_token()
    {
        await using var host = Host(from: Phone);
        await PairAsync(Browser(host));

        var claim = Assert.Single(_engine.Seen);
        Assert.Equal(("POST", "/api/v1/pairing/claim", null), (claim.Method, claim.Path, claim.Authorization));
        Assert.Equal(new ClaimPairingRequest("123 456", "Browser on iPhone"), _engine.Claimed);
    }

    [Fact]
    public async Task A_paired_browser_gets_its_pages_and_pictures_as_that_device_never_as_the_owner()
    {
        await using var host = Host(from: Phone);
        var browser = Browser(host);
        var cookie = await PairAsync(browser);
        _engine.Seen.Clear();

        using var page = await browser.SendAsync(Page("/folders", cookie), Token);
        var html = await page.Content.ReadAsStringAsync(Token);
        using var thumbnailRequest = new HttpRequestMessage(HttpMethod.Get, "/thumbs/" + Key);
        thumbnailRequest.Headers.Add("Cookie", cookie);
        using var thumbnail = await browser.SendAsync(thumbnailRequest, Token);
        using var tileRequest = new HttpRequestMessage(HttpMethod.Get, "/map/tiles/3/1/2");
        tileRequest.Headers.Add("Cookie", cookie);
        using var tile = await browser.SendAsync(tileRequest, Token);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Open NeonSift there to add one", html, StringComparison.Ordinal);     // not the engine's machine
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);

        Assert.NotEmpty(_engine.Seen);
        Assert.Contains(_engine.Seen, seen => seen.Path == "/api/v1/devices/me");
        Assert.Contains(_engine.Seen, seen => seen.Path == "/api/v1/roots");
        Assert.Contains(_engine.Seen, seen => seen.Path == "/api/v1/thumbs/" + Key);
        Assert.Contains(_engine.Seen, seen => seen.Path == "/api/v1/map/tiles/3/1/2");
        Assert.All(_engine.Seen, seen => Assert.Equal("Bearer " + DeviceToken, seen.Authorization));

        // The token is not in the page the browser is sent.
        Assert.DoesNotContain(DeviceToken, html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Launch, html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_removed_device_is_back_at_the_pairing_page_and_its_cookie_is_taken_away()
    {
        await using var host = Host(from: Phone);
        var browser = Browser(host);
        var cookie = await PairAsync(browser);

        _engine.Removed = true;
        using var page = await browser.SendAsync(Page("/", cookie), Token);
        using var thumbnailRequest = new HttpRequestMessage(HttpMethod.Get, "/thumbs/" + Key);
        thumbnailRequest.Headers.Add("Cookie", cookie);
        using var thumbnail = await browser.SendAsync(thumbnailRequest, Token);

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Equal("/pair", page.Headers.Location?.OriginalString);
        Assert.Contains(page.Headers.GetValues("Set-Cookie"), value => value.StartsWith(DeviceGate.CookieName + "=;", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Unauthorized, thumbnail.StatusCode);
    }

    [Fact]
    public async Task While_the_engine_is_not_answering_a_paired_browser_waits_and_is_not_forgotten()
    {
        await using var host = Host(from: Phone);
        var browser = Browser(host);
        var cookie = await PairAsync(browser);

        _engine.Down = true;
        using var page = await browser.SendAsync(Page("/", cookie), Token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, page.StatusCode);
        Assert.False(page.Headers.Contains("Set-Cookie"));
    }

    [Theory]
    [InlineData("not-a-cookie-this-host-made")]
    [InlineData("")]
    public async Task A_cookie_this_host_did_not_make_is_no_cookie(string value)
    {
        await using var host = Host(from: Phone);
        using var response = await Browser(host).SendAsync(Page("/", $"{DeviceGate.CookieName}={value}"), Token);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Empty(_engine.Seen);
    }

    [Theory]
    [InlineData("/_content/NeonSift.UI/favicon.svg", "image/svg+xml")]
    [InlineData("/_content/NeonSift.UI/favicon.png", "image/png")]
    public async Task The_pairing_page_has_a_tab_icon_that_a_device_can_fetch_before_it_pairs(string path, string type)
    {
        await using var host = Host(from: Phone);
        var browser = Browser(host);

        var html = await browser.GetStringAsync("/pair", Token);
        Assert.Contains($"<link rel=\"icon\" href=\"{path.TrimStart('/')}\"", html, StringComparison.Ordinal);

        using var icon = await browser.SendAsync(Page(path), Token);
        Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
        Assert.Equal(type, icon.Content.Headers.ContentType?.MediaType);
        Assert.NotEmpty(await icon.Content.ReadAsByteArrayAsync(Token));
        Assert.Empty(_engine.Seen);
    }

    [Fact]
    public async Task The_apps_own_page_has_a_tab_icon()
    {
        await using var host = Host(from: "127.0.0.1");
        var html = await Browser(host).GetStringAsync("/", Token);

        Assert.Contains("rel=\"icon\"", html, StringComparison.Ordinal);
        Assert.Contains("favicon", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/pair")]
    [InlineData("/thumbs/" + Key)]
    [InlineData("/_content/NeonSift.UI/neonsift.css")]
    [InlineData("/_content/NeonSift.UI/favicon.svg")]
    public async Task With_lan_access_off_another_device_gets_nothing_at_all(string path)
    {
        await using var host = Host(from: Phone, lan: false);
        using var response = await Browser(host).SendAsync(Page(path), Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_engine.Seen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_browser_on_the_engines_machine_is_the_owner_and_never_pairs(bool lan)
    {
        await using var host = Host(from: "127.0.0.1", lan);
        var browser = Browser(host);

        using var page = await browser.SendAsync(Page("/folders"), Token);
        using var pair = await browser.SendAsync(Page("/pair"), Token);
        using var thumbnail = await browser.GetAsync("/thumbs/" + Key, Token);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("id=\"ns-path\"", await page.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.Redirect, "/"), (pair.StatusCode, pair.Headers.Location?.OriginalString));
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        Assert.NotEmpty(_engine.Seen);
        Assert.All(_engine.Seen, seen => Assert.Equal("Bearer " + Launch, seen.Authorization));
    }

    [Theory]
    [InlineData("X-Forwarded-For", "127.0.0.1")]
    [InlineData("Forwarded", "for=127.0.0.1")]
    [InlineData("X-Real-IP", "::1")]
    public async Task A_header_that_claims_to_come_from_this_machine_changes_nothing(string header, string value)
    {
        await using var host = Host(from: Phone);
        var request = Page("/folders");
        request.Headers.Add(header, value);
        using var response = await Browser(host).SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/pair", response.Headers.Location?.OriginalString);
        Assert.Empty(_engine.Seen);
    }

    [Theory]
    [InlineData("rebound.example")]
    [InlineData("rebound.example:5320")]
    [InlineData("localhost.rebound.example")]
    [InlineData("192.168.4.20")]
    public async Task A_page_elsewhere_whose_name_was_pointed_at_this_machine_is_not_the_owner(string name)
    {
        await using var host = Host(from: "127.0.0.1");
        var browser = Browser(host);

        foreach (var path in (string[])["/folders", "/thumbs/" + Key, "/_blazor/negotiate", "/pair"])
        {
            var request = Page(path);
            request.Headers.Host = name;
            using var response = await browser.SendAsync(request, Token);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        }

        Assert.Empty(_engine.Seen);
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("LOCALHOST", true)]
    [InlineData("web.dev.localhost", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.8.9.10", true)]
    [InlineData("[::1]", true)]
    [InlineData("::1", true)]
    [InlineData("rebound.example", false)]
    [InlineData("localhost.rebound.example", false)]
    [InlineData("notlocalhost", false)]
    [InlineData("192.168.4.20", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_name_that_can_mean_nothing_but_this_machine_is_taken_for_it(string? name, bool expected) =>
        Assert.Equal(expected, HostLocality.IsThisMachinesName(name));

    [Fact]
    public async Task What_another_device_is_sent_may_not_be_shown_inside_another_sites_page()
    {
        await using var host = Host(from: Phone);
        using var response = await Browser(host).SendAsync(Page("/pair"), Token);

        Assert.Equal("frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Contains("compare the certificate's SHA-256 fingerprint", await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_connection_from_nowhere_known_is_treated_as_another_device()
    {
        await using var host = Host(from: null);
        using var response = await Browser(host).SendAsync(Page("/"), Token);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/pair", response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/pair", false, true, GateAnswer.Allow)]
    [InlineData("/pair", false, false, GateAnswer.Allow)]
    [InlineData("/_content/NeonSift.UI/neonsift.css", false, false, GateAnswer.Allow)]
    [InlineData("/_framework/blazor.web.js", false, false, GateAnswer.Allow)]
    [InlineData("/", false, true, GateAnswer.Pair)]
    [InlineData("/", false, false, GateAnswer.Refuse)]
    [InlineData("/pairing", false, true, GateAnswer.Pair)]
    [InlineData("/_contentious", false, false, GateAnswer.Refuse)]
    [InlineData("/thumbs/abc", false, false, GateAnswer.Refuse)]
    [InlineData("/_blazor", false, false, GateAnswer.Refuse)]
    [InlineData("/thumbs/abc", true, false, GateAnswer.Allow)]
    [InlineData("/map/tiles/1/0/0", false, false, GateAnswer.Refuse)]
    [InlineData("/map/tiles/1/0/0", true, false, GateAnswer.Allow)]
    [InlineData("/map", false, true, GateAnswer.Pair)]
    [InlineData("/map", true, true, GateAnswer.AllowIfStillPaired)]
    [InlineData("/_blazor/negotiate", true, false, GateAnswer.Allow)]
    [InlineData("/", true, true, GateAnswer.AllowIfStillPaired)]
    [InlineData("/folders", true, true, GateAnswer.AllowIfStillPaired)]
    [InlineData("/health", true, false, GateAnswer.Refuse)]
    public void What_the_gate_does_with_another_devices_request(string path, bool hasToken, bool wantsPage, GateAnswer expected) =>
        Assert.Equal(expected, DeviceGate.Decide(new PathString(path), hasToken, wantsPage));

    [Theory]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 20_0 like Mac OS X)", "Browser on iPhone")]
    [InlineData("Mozilla/5.0 (Linux; Android 16; Pixel 10)", "Browser on Android device")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64)", "Browser on Windows PC")]
    [InlineData("", "Browser on a device")]
    public void A_device_that_gives_no_name_is_called_after_what_its_browser_says_it_is(string userAgent, string expected) =>
        Assert.Equal(expected, DeviceGate.DeviceLabel(userAgent));


    private sealed record Call(string Method, string Path, string? Authorization);

    /// <summary>An engine that knows one device and one code.</summary>
    private sealed class StandInEngine : HttpMessageHandler
    {
        public List<Call> Seen { get; } = [];

        public bool CodeIsRight { get; set; } = true;

        public bool Removed { get; set; }

        public bool Down { get; set; }

        public ClaimPairingRequest? Claimed { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down)
            {
                throw new HttpRequestException("Connection refused");
            }

            var call = new Call(request.Method.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString());
            lock (Seen)
            {
                Seen.Add(call);
            }

            if (call.Path == "/api/v1/pairing/claim")
            {
                Claimed = await request.Content!.ReadFromJsonAsync(NeonSiftJsonContext.Default.ClaimPairingRequest, cancellationToken);
                return CodeIsRight
                    ? Json(new PairedDevice(7, Claimed!.DeviceName ?? "", DeviceToken), NeonSiftJsonContext.Default.PairedDevice)
                    : new HttpResponseMessage(HttpStatusCode.Forbidden)
                    {
                        Content = JsonContent.Create(new ApiError("pairing_refused", "No."), NeonSiftJsonContext.Default.ApiError),
                    };
            }

            var asDevice = call.Authorization == "Bearer " + DeviceToken;
            if (asDevice ? Removed : call.Authorization != "Bearer " + Launch)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            return call.Path switch
            {
                "/api/v1/devices/me" when asDevice => Json(new DeviceInfo(7, "Phone", DateTimeOffset.UnixEpoch, null), NeonSiftJsonContext.Default.DeviceInfo),
                "/api/v1/roots" => Json<IReadOnlyList<RootInfo>>([], NeonSiftJsonContext.Default.IReadOnlyListRootInfo),
                "/api/v1/volumes" => Json<IReadOnlyList<VolumeInfo>>([], NeonSiftJsonContext.Default.IReadOnlyListVolumeInfo),
                _ when call.Path.StartsWith("/api/v1/thumbs/", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xD9]),
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private static HttpResponseMessage Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(value, type) };
    }
}
