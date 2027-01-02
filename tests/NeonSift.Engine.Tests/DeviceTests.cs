using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Api;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>Pairing, what a paired device may do, and taking that away (design 6.3, sprint 10).</summary>
public sealed class DeviceTests : IAsyncDisposable
{
    private const int LanPort = 7391;
    private static readonly string s_launch = EngineToken.Create();

    private readonly EngineFactory _factory = new() { Token = s_launch };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private HttpClient Http(string? token)
    {
        var http = _factory.CreateClient();
        EngineToken.Apply(http, token);
        return http;
    }

    private INeonSiftClient Owner() => new NeonSiftHttpClient(Http(s_launch));

    private async Task<PairedDevice> PairAsync(string? name = "Kitchen tablet")
    {
        var code = await Owner().CreatePairingCodeAsync(Token);
        return Assert.IsType<PairedDevice>(await new NeonSiftHttpClient(Http(token: null)).ClaimPairingAsync(code.Code, name, Token));
    }

    [Fact]
    public async Task A_code_pairs_one_device_which_gets_a_token_of_its_own()
    {
        var code = await Owner().CreatePairingCodeAsync(Token);
        Assert.Matches("^[0-9]{6}$", code.Code);
        Assert.InRange(code.ExpiresUtc - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5.1));

        var anyone = new NeonSiftHttpClient(Http(token: null));
        var paired = Assert.IsType<PairedDevice>(await anyone.ClaimPairingAsync(code.Code, "  Kitchen\ttablet\r\n ", Token));

        Assert.Equal("Kitchen tablet", paired.Name);
        Assert.Equal(64, paired.Token.Length);
        Assert.NotEqual(s_launch, paired.Token);
        Assert.DoesNotContain(paired.Token, paired.ToString(), StringComparison.Ordinal);

        // Good once.
        Assert.Null(await anyone.ClaimPairingAsync(code.Code, "Someone else", Token));

        var listed = Assert.Single(await Owner().GetDevicesAsync(Token));
        Assert.Equal((paired.DeviceId, "Kitchen tablet", null), (listed.DeviceId, listed.Name, listed.LastSeenUtc));
    }

    [Fact]
    public async Task A_wrong_code_is_refused_without_saying_why_and_a_few_of_them_withdraw_the_code()
    {
        var code = await Owner().CreatePairingCodeAsync(Token);
        var wrong = code.Code == "000000" ? "000001" : "000000";
        var http = Http(token: null);

        for (var guess = 0; guess < PairingCodes.WrongGuessesAllowed; guess++)
        {
            using var refused = await http.PostAsJsonAsync("/api/v1/pairing/claim", new ClaimPairingRequest(wrong, "Guesser"), NeonSiftJsonContext.Default.ClaimPairingRequest, Token);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("pairing_refused", (await refused.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.ApiError, Token))!.Code);
        }

        // The right code, too late: it went with the last wrong one allowed, and the answer is the same.
        Assert.Null(await new NeonSiftHttpClient(http).ClaimPairingAsync(code.Code, "Guesser", Token));
        Assert.Empty(await Owner().GetDevicesAsync(Token));
    }

    [Fact]
    public async Task A_new_code_replaces_the_one_before()
    {
        var first = await Owner().CreatePairingCodeAsync(Token);
        var second = await Owner().CreatePairingCodeAsync(Token);
        var anyone = new NeonSiftHttpClient(Http(token: null));

        if (first.Code != second.Code)
        {
            Assert.Null(await anyone.ClaimPairingAsync(first.Code, "Late", Token));
            second = await Owner().CreatePairingCodeAsync(Token);     // the miss above counted against it; start clean
        }

        Assert.NotNull(await anyone.ClaimPairingAsync(second.Code, "In time", Token));
    }

    [Theory]
    [InlineData("/api/v1/system")]
    [InlineData("/api/v1/assets")]
    [InlineData("/api/v1/volumes")]
    [InlineData("/api/v1/roots")]
    [InlineData("/api/v1/ingestion/status")]
    [InlineData("/api/v1/devices/me")]
    [InlineData("/api/v1/albums")]
    [InlineData("/api/v1/assets?album=1")]
    [InlineData("/api/v1/tags")]
    [InlineData("/api/v1/assets?tag=1")]
    public async Task A_device_may_look(string path)
    {
        var device = await PairAsync();

        using var response = await Http(device.Token).GetAsync(path, Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_device_may_search()
    {
        var device = await PairAsync();

        using var response = await Http(device.Token).PostAsJsonAsync("/api/v1/search", new SearchRequest("a red boat"), NeonSiftJsonContext.Default.SearchRequest, Token);

        // No model in this test, so the search is refused for that reason, not for who asked.
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    public static TheoryData<string, string> OwnersOnly => new()
    {
        { "POST", "/api/v1/roots" },
        { "DELETE", "/api/v1/roots/1" },
        { "GET", "/api/v1/roots/watching" },
        { "POST", "/api/v1/roots/watching" },
        { "DELETE", "/api/v1/roots/watching" },
        { "POST", "/api/v1/ingestion/scan" },
        { "POST", "/api/v1/ingestion/cancel" },
        { "POST", "/api/v1/pairing/codes" },
        { "GET", "/api/v1/devices" },
        { "DELETE", "/api/v1/devices/1" },
        { "GET", "/api/v1/lan" },
        { "GET", "/api/v1/something-added-later" },
        { "PUT", "/api/v1/assets/1" },

        // Albums are viewed on a device and changed by the owner alone.
        { "POST", "/api/v1/albums" },
        { "PUT", "/api/v1/albums/1" },
        { "DELETE", "/api/v1/albums/1" },
        { "POST", "/api/v1/albums/1/photos" },
        { "POST", "/api/v1/albums/1/photos/remove" },
        { "GET", "/api/v1/albums/1" },

        // Tags too: a device sees them, and filters by them, and changes none.
        { "POST", "/api/v1/tags/photos" },
        { "POST", "/api/v1/tags/of" },
        { "POST", "/api/v1/tags/1/photos/remove" },
        { "PUT", "/api/v1/tags/1" },
        { "DELETE", "/api/v1/tags/1" },

        // The file of albums and tags names every marked photo's folder, and reading one in changes them.
        { "GET", "/api/v1/keep/export" },
        { "POST", "/api/v1/keep/import" },
    };

    [Theory]
    [MemberData(nameof(OwnersOnly))]
    public async Task A_device_may_not_change_the_library_pair_others_or_see_who_else_is_paired(string method, string path)
    {
        var device = await PairAsync();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new AddRootRequest(@"C:\Windows"), NeonSiftJsonContext.Default.AddRootRequest);
        }

        using var response = await Http(device.Token).SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await Owner().GetRootsAsync(Token));
        Assert.Single(await Owner().GetDevicesAsync(Token));
    }

    [Fact]
    public async Task A_removed_device_is_refused_from_then_on_and_what_it_had_open_is_closed()
    {
        var device = await PairAsync();
        var other = await PairAsync("Phone");
        var http = Http(device.Token);
        Assert.NotNull(await new NeonSiftHttpClient(http).GetThisDeviceAsync(Token));

        // The status stream, held open as a screen holds it.
        using var stream = await http.GetAsync("/api/v1/ingestion/events", HttpCompletionOption.ResponseHeadersRead, Token);
        Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
        var body = await stream.Content.ReadAsStreamAsync(Token);
        var buffer = new byte[4096];
        Assert.True(await body.ReadAsync(buffer, Token) > 0);

        Assert.True(await Owner().RemoveDeviceAsync(device.DeviceId, Token));
        Assert.False(await Owner().RemoveDeviceAsync(device.DeviceId, Token));

        using var after = await http.GetAsync("/api/v1/assets", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.Null(await new NeonSiftHttpClient(http).GetThisDeviceAsync(Token));

        // The open stream ends: with an error or with no more to read, never by going on.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            while (await body.ReadAsync(buffer, limit.Token) > 0)
            {
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException && !limit.IsCancellationRequested)
        {
        }

        Assert.False(limit.IsCancellationRequested, "The removed device's status stream was still open after 20 s.");

        // The other device is untouched.
        var left = Assert.Single(await Owner().GetDevicesAsync(Token));
        Assert.Equal(other.DeviceId, left.DeviceId);
        using var others = await Http(other.Token).GetAsync("/api/v1/assets", Token);
        Assert.Equal(HttpStatusCode.OK, others.StatusCode);
    }

    [Fact]
    public async Task A_device_that_has_asked_for_something_is_shown_as_seen()
    {
        var device = await PairAsync();
        using var response = await Http(device.Token).GetAsync("/api/v1/assets", Token);

        var seen = Assert.Single(await Owner().GetDevicesAsync(Token)).LastSeenUtc;

        Assert.NotNull(seen);
        Assert.InRange(DateTimeOffset.UtcNow - seen.Value, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task The_token_is_not_kept_anywhere_it_could_be_read_back()
    {
        var device = await PairAsync();
        using var response = await Http(device.Token).GetAsync("/api/v1/assets", Token);

        // Everything the engine has written: the catalog, its write-ahead log, anything else.
        var files = Directory.GetFiles(_factory.DataDirectory, "*", SearchOption.AllDirectories);
        Assert.Contains(files, file => Path.GetFileName(file) == "catalog.db");
        foreach (var file in files)
        {
            var text = System.Text.Encoding.Latin1.GetString(await ReadSharedAsync(file));
            Assert.DoesNotContain(device.Token, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<byte[]> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes, Token);
        return bytes;
    }

    [Fact]
    public async Task With_lan_access_off_nothing_about_a_request_makes_it_the_networks()
    {
        _factory.ArrivesOnPort = LanOptions.DefaultPort;

        Assert.False((await Owner().GetLanStatusAsync(Token)).Enabled);
        using var health = await Http(token: null).GetAsync("/health", Token);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task From_the_network_only_a_paired_device_and_the_pairing_claim_get_in()
    {
        _factory.Settings[LanOptions.EnabledKey] = "true";
        _factory.Settings[LanOptions.PortKey] = LanPort.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // Paired and asked about from loopback first.
        var status = await Owner().GetLanStatusAsync(Token);
        Assert.Equal((true, LanPort), (status.Enabled, status.Port));
        Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", status.CertificateFingerprint);
        var code = await Owner().CreatePairingCodeAsync(Token);

        _factory.ArrivesOnPort = LanPort;

        // The launch token is the owner's, and the owner is never on the network.
        foreach (var path in (string[])["/api/v1/assets", "/api/v1/devices", "/api/v1/lan", "/api/v1/devices/me"])
        {
            using var asOwner = await Http(s_launch).GetAsync(path, Token);
            Assert.Equal(HttpStatusCode.Unauthorized, asOwner.StatusCode);
        }

        using var newCode = await Http(s_launch).PostAsync("/api/v1/pairing/codes", content: null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, newCode.StatusCode);
        using var nobody = await Http(token: null).GetAsync("/api/v1/assets", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
        using var health = await Http(token: null).GetAsync("/health", Token);
        Assert.Equal(HttpStatusCode.NotFound, health.StatusCode);

        // A device pairs over the network and then gets in, to look only.
        var device = Assert.IsType<PairedDevice>(await new NeonSiftHttpClient(Http(token: null)).ClaimPairingAsync(code.Code, "Phone", Token));
        using var looking = await Http(device.Token).GetAsync("/api/v1/assets", Token);
        Assert.Equal(HttpStatusCode.OK, looking.StatusCode);
        using var changing = await Http(device.Token).PostAsync("/api/v1/ingestion/scan", content: null, Token);
        Assert.Equal(HttpStatusCode.Forbidden, changing.StatusCode);
    }

    [Fact]
    public async Task An_engine_started_by_hand_with_no_token_is_still_closed_to_the_network()
    {
        await using var open = new EngineFactory();
        open.Settings[LanOptions.EnabledKey] = "true";
        open.Settings[LanOptions.PortKey] = LanPort.ToString(System.Globalization.CultureInfo.InvariantCulture);

        using var local = await open.CreateClient().GetAsync("/api/v1/assets", Token);
        Assert.Equal(HttpStatusCode.OK, local.StatusCode);

        open.ArrivesOnPort = LanPort;
        using var remote = await open.CreateClient().GetAsync("/api/v1/assets", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, remote.StatusCode);
    }
}

/// <summary>The parts of pairing that need no engine.</summary>
public sealed class PairingLogicTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_code_runs_out()
    {
        var clock = new Clock();
        var codes = new PairingCodes(clock);
        var (code, expires) = codes.Create();
        Assert.Equal(clock.Now + PairingCodes.Lifetime, expires);

        clock.Now = expires;

        Assert.False(codes.TryRedeem(code));
        clock.Now = expires.AddMinutes(-1);
        Assert.False(codes.TryRedeem(code));        // gone for good, not waiting for the clock to go back
    }

    [Fact]
    public void One_address_guessing_wrong_is_shut_out_and_cannot_take_the_code_from_the_person_pairing()
    {
        var codes = new PairingCodes(new Clock());
        var (code, _) = codes.Create();
        var wrong = code == "000000" ? "000001" : "000000";
        var guesser = System.Net.IPAddress.Parse("192.168.4.99");
        var phone = System.Net.IPAddress.Parse("192.168.4.20");

        // Far more guesses than one address is allowed: only the first few count against the code.
        for (var guess = 0; guess < PairingCodes.WrongGuessesAllowed * 3; guess++)
        {
            Assert.False(codes.TryRedeem(wrong, guesser));
        }

        // Shut out even with the right code, and as an IPv4 address seen through IPv6.
        Assert.False(codes.TryRedeem(code, guesser));
        Assert.False(codes.TryRedeem(code, guesser.MapToIPv6()));

        // The person pairing is not affected.
        Assert.True(codes.TryRedeem(code, phone));
    }

    [Fact]
    public void Wrong_guesses_from_many_addresses_withdraw_the_code_in_the_end()
    {
        var codes = new PairingCodes(new Clock());
        var (code, _) = codes.Create();
        var wrong = code == "000000" ? "000001" : "000000";

        for (var guess = 0; guess < PairingCodes.WrongGuessesAllowed; guess++)
        {
            Assert.False(codes.TryRedeem(wrong, System.Net.IPAddress.Parse($"192.168.4.{100 + guess}")));
        }

        Assert.False(codes.TryRedeem(code, System.Net.IPAddress.Parse("192.168.4.20")));
    }

    [Fact]
    public void A_new_code_gives_every_address_its_guesses_back()
    {
        var codes = new PairingCodes(new Clock());
        var (first, _) = codes.Create();
        var wrong = first == "000000" ? "000001" : "000000";
        var address = System.Net.IPAddress.Parse("192.168.4.20");
        for (var guess = 0; guess < PairingCodes.WrongGuessesPerAddress; guess++)
        {
            Assert.False(codes.TryRedeem(wrong, address));
        }

        var (second, _) = codes.Create();

        Assert.True(codes.TryRedeem(second, address));
    }

    [Fact]
    public void A_code_is_taken_as_typed_with_spaces_or_dashes_and_only_once()
    {
        var codes = new PairingCodes(new Clock());
        var (code, _) = codes.Create();

        Assert.True(codes.TryRedeem($" {code[..3]} - {code[3..]} "));
        Assert.False(codes.TryRedeem(code));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abcdef")]
    [InlineData("12345678901234567890123456789012345678901234567890")]
    public void Nothing_and_nonsense_are_wrong_codes_and_there_is_no_code_until_one_is_made(string? given)
    {
        var codes = new PairingCodes(new Clock());
        Assert.False(codes.TryRedeem(given));

        codes.Create();
        Assert.False(codes.TryRedeem(given));
    }

    [Theory]
    [InlineData("GET", "/api/v1/assets", true)]
    [InlineData("GET", "/api/v1/assets/12", true)]
    [InlineData("GET", "/api/v1/assets/filters", true)]
    [InlineData("GET", "/api/v1/assets/batch", true)]       // what a page of them says already
    [InlineData("GET", "/api/v1/assets/ids", true)]         // of the photos a device may list already
    [InlineData("GET", "/api/v1/assets/folders", true)]
    [InlineData("GET", "/api/v1/duplicates", false)]
    [InlineData("GET", "/api/v1/roots", true)]
    [InlineData("GET", "/api/v1/roots/watching", false)]
    [InlineData("GET", "/api/v1/albums", true)]
    [InlineData("POST", "/api/v1/albums", false)]
    [InlineData("PUT", "/api/v1/albums/3", false)]
    [InlineData("DELETE", "/api/v1/albums/3", false)]
    [InlineData("POST", "/api/v1/albums/3/photos", false)]
    [InlineData("POST", "/api/v1/albums/3/photos/remove", false)]
    [InlineData("GET", "/api/v1/thumbs/0123456789abcdef0123456789abcdef_grid", true)]
    [InlineData("GET", "/api/v1/ingestion/events", true)]
    [InlineData("POST", "/api/v1/search", true)]
    [InlineData("POST", "/api/v1/map/groups", true)]
    [InlineData("GET", "/api/v1/map/groups", false)]
    [InlineData("GET", "/api/v1/search", false)]
    [InlineData("POST", "/api/v1/assets", false)]
    [InlineData("DELETE", "/api/v1/assets/12", false)]
    [InlineData("GET", "/api/v1/devices", false)]
    [InlineData("GET", "/api/v1/devices/12", false)]
    [InlineData("GET", "/api/v1/assetsandmore", false)]
    [InlineData("GET", "/API/V1/ASSETS", false)]
    [InlineData("HEAD", "/api/v1/assets", false)]
    public void What_a_device_may_call_is_a_list_and_everything_else_is_the_owners(string method, string path, bool allowed) =>
        Assert.Equal(allowed, TokenGate.DeviceMay(method, new PathString(path)));

    [Theory]
    [InlineData(null, "A device")]
    [InlineData("   ", "A device")]
    [InlineData("Pat's  phone", "Pat's phone")]
    [InlineData("line one\nline two", "line one line two")]
    [InlineData("tab\there\u2028and\u00a0there", "tab here and there")]
    [InlineData("\u001b[31mred\u0007", "[31mred")]
    [InlineData("\u0007\u0007", "A device")]
    public void A_device_name_is_made_fit_to_list_and_to_log(string? given, string expected) =>
        Assert.Equal(expected, DeviceEndpoints.TidyName(given));

    [Fact]
    public void A_long_device_name_is_shortened() =>
        Assert.Equal(DeviceEndpoints.MaxNameLength, DeviceEndpoints.TidyName(new string('x', 500)).Length);

    [Fact]
    public void The_address_on_a_network_with_a_way_out_comes_before_a_virtual_switchs()
    {
        var shown = LanOptions.InOrder(
        [
            (IPAddress.Parse("172.20.0.1"), false),       // a virtual machine's private switch
            (IPAddress.Parse("192.168.1.20"), true),      // the home network
            (IPAddress.Parse("192.168.1.20"), true),
            (IPAddress.Parse("10.0.0.4"), true),
            (IPAddress.Loopback, false),
            (IPAddress.Parse("169.254.10.10"), false),      // an adapter that got no address
            (IPAddress.Parse("fe80::1"), true),
        ]);

        Assert.Equal(["10.0.0.4", "192.168.1.20", "172.20.0.1"], shown);
    }
}
