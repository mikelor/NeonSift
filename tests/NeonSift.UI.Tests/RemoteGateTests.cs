using System.Net;
using System.Net.Http.Json;
using System.Security.Authentication;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI.Components;

namespace NeonSift.UI.Tests;

/// <summary>
/// The phone app's root (sprint 11): the library is shown only while the paired computer
/// answers, and otherwise the screen says where things stand and what to do.
/// </summary>
public sealed class RemoteGateTests : UiTestContext
{
    private static readonly string s_fingerprint = new('C', 64);

    private readonly Computer _computer = new(s_fingerprint);
    private readonly Store _store = new();
    private bool _allowed = true;
    private readonly RemoteConnection _connection;

    public RemoteGateTests()
    {
        _connection = new RemoteConnection(
            _store,
            pin =>
            {
                _computer.Pin = pin;
                return _computer;
            },
            _ => Task.FromResult(_allowed));
        Services.AddSingleton(_connection);
    }

    protected override void Dispose(bool disposing)
    {
        _connection.Dispose();
        base.Dispose(disposing);
    }

    private static CancellationToken Token => Xunit.TestContext.Current.CancellationToken;

    private IRenderedComponent<RemoteGate> RenderGate(Func<string, int, CancellationToken, Task<string?>>? read = null) =>
        Render<RemoteGate>(parameters =>
        {
            parameters.Add(p => p.DeviceName, "Test phone").AddChildContent("<p id=\"library\">The library</p>");
            if (read is not null)
            {
                parameters.Add(p => p.ReadFingerprint, read);
            }
        });

    [Fact]
    public void Until_the_computer_has_been_asked_the_gate_shows_the_pulsing_mark_beside_its_words()
    {
        AlreadyPaired();

        var gate = RenderGate();

        Assert.Equal("Looking for your computer…", gate.Find("main.ns-gate h1").TextContent);
        Assert.Single(gate.FindAll("main.ns-gate svg.ns-pulse-mark"));
        Assert.Empty(gate.FindAll("#library"));
    }

    private static string Link(string code = "123456", string? fingerprint = null) =>
        new PairingLink(["192.168.4.20", "192.168.4.21"], 7311, code, fingerprint ?? s_fingerprint).ToUriString();

    private void AlreadyPaired() => _store.Saved = new SavedConnection(["192.168.4.20"], 7311, s_fingerprint, "token-of-this-phone", "Test phone");

    [Fact]
    public async Task A_phone_that_was_never_paired_is_told_how_to_pair_and_sees_no_library()
    {
        await _connection.StartAsync(Token);
        var gate = RenderGate();

        Assert.Contains("Pair this phone with your computer", gate.Markup, StringComparison.Ordinal);
        Assert.Contains("Point this phone's camera at the square", gate.Markup, StringComparison.Ordinal);
        Assert.Empty(gate.FindAll("#library"));
        Assert.Empty(_computer.Requests);
    }

    [Fact]
    public async Task A_link_that_opened_the_app_pairs_only_when_the_person_agrees()
    {
        await _connection.StartAsync(Token);
        var gate = RenderGate();

        Assert.True(_connection.Offer(Link()));
        gate.WaitForAssertion(() => Assert.Contains("Pair with this computer?", gate.Markup, StringComparison.Ordinal));
        Assert.Contains("192.168.4.20, 192.168.4.21", gate.Markup, StringComparison.Ordinal);

        // Any app or page can open such a link: until Pair is pressed nothing has been sent anywhere.
        Assert.Empty(_computer.Requests);
        Assert.Equal("Test phone", gate.Find("#ns-device-name").GetAttribute("value"));

        gate.Find("button.ns-button-primary").Click();
        gate.WaitForElement("#library");
        Assert.Equal("123456 as Test phone", Assert.Single(_computer.Claims));
        Assert.Equal("the-new-token", _store.Saved?.Token);
        Assert.Equal(s_fingerprint, _store.Saved?.CertificateSha256);
    }

    [Fact]
    public async Task A_phone_that_cannot_save_its_pairing_says_so_and_is_not_left_half_paired()
    {
        await _connection.StartAsync(Token);
        var gate = RenderGate();
        _store.SaveFails = true;
        string? logged = null;
        _connection.AddressFailed += (_, ex) => logged = ex.Message;

        Assert.True(_connection.Offer(Link()));
        gate.WaitForAssertion(() => Assert.Contains("Pair with this computer?", gate.Markup, StringComparison.Ordinal));
        gate.Find("button.ns-button-primary").Click();

        // The computer did list the phone, so the person is told to remove it there.
        gate.WaitForAssertion(() => Assert.Contains("could not save the connection", gate.Find(".ns-error").TextContent, StringComparison.Ordinal));
        Assert.Contains("remove this phone under Settings, Devices", gate.Markup, StringComparison.Ordinal);
        Assert.Single(_computer.Claims);
        Assert.Empty(gate.FindAll("#library"));
        Assert.IsNotType<RemoteState.Connected>(_connection.State);
        Assert.Null(_store.Saved);
        Assert.Equal("the keystore is locked", logged);

        // Nothing is held to the new certificate: with no pairing there is no pin.
        Assert.Null(_computer.Pin?.Invoke());
    }

    [Fact]
    public async Task The_engine_page_on_a_paired_phone_offers_to_forget_the_computer_and_asks_first()
    {
        AlreadyPaired();
        await _connection.StartAsync(Token);
        var page = Render<NeonSift.UI.Pages.Engine>();

        Assert.Contains("This phone", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Paired with the computer at 192.168.4.20, which lists it as “Test phone”.", page.Markup, StringComparison.Ordinal);

        // The first press only asks; Keep changes nothing.
        page.Find("#ns-paired-heading ~ p button").Click();
        Assert.Contains("The computer goes on listing the phone until you remove it there", page.Markup, StringComparison.Ordinal);
        page.FindAll("button").Single(button => button.TextContent == "Keep").Click();
        Assert.NotNull(_store.Saved);
        Assert.IsType<RemoteState.Connected>(_connection.State);

        page.FindAll("button").Single(button => button.TextContent == "Forget this computer").Click();
        page.Find("button.ns-button-danger").Click();

        page.WaitForAssertion(() => Assert.IsType<RemoteState.Unpaired>(_connection.State));
        Assert.Null(_store.Saved);
        Assert.DoesNotContain("This phone", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Declining_a_link_sends_nothing_and_keeps_what_was_there()
    {
        AlreadyPaired();
        await _connection.StartAsync(Token);
        var gate = RenderGate();
        gate.WaitForElement("#library");
        var before = _computer.Requests.Count;
        Assert.True(_connection.ShowsLibrary);

        _connection.Offer(Link());
        gate.WaitForAssertion(() => Assert.Contains("Pairing replaces that.", gate.Markup, StringComparison.Ordinal));
        Assert.False(_connection.ShowsLibrary);
        gate.FindAll("button").Single(button => button.TextContent == "Not now").Click();

        gate.WaitForElement("#library");
        Assert.True(_connection.ShowsLibrary);
        Assert.Equal(before, _computer.Requests.Count);
        Assert.Equal("token-of-this-phone", _store.Saved?.Token);
    }

    [Fact]
    public async Task A_refused_code_is_said_in_words_and_the_phone_stays_unpaired()
    {
        _computer.Code = "999999";
        await _connection.StartAsync(Token);
        var gate = RenderGate();
        _connection.Offer(Link());
        gate.WaitForElement("#ns-device-name");

        gate.Find("button.ns-button-primary").Click();

        gate.WaitForAssertion(() => Assert.Contains("did not accept that code", gate.Find(".ns-error").TextContent, StringComparison.Ordinal));
        Assert.Null(_store.Saved);

        // A wrong guess counts against the code, so it was tried at one address only.
        Assert.Single(_computer.Claims);
    }

    [Fact]
    public async Task A_computer_with_another_certificate_is_not_given_the_code()
    {
        await _connection.StartAsync(Token);
        var gate = RenderGate();
        _connection.Offer(Link(fingerprint: new string('D', 64)));
        gate.WaitForElement("#ns-device-name");

        gate.Find("button.ns-button-primary").Click();

        gate.WaitForAssertion(() => Assert.Contains("its certificate is different", gate.Find(".ns-error").TextContent, StringComparison.Ordinal));
        Assert.Empty(_computer.Claims);
        Assert.Null(_store.Saved);
    }

    [Fact]
    public async Task Typed_by_hand_the_fingerprint_is_shown_to_compare_before_the_code_is_sent()
    {
        await _connection.StartAsync(Token);
        var asked = new List<string>();
        var gate = RenderGate((host, port, _) =>
        {
            asked.Add($"{host}:{port}");
            return Task.FromResult<string?>(s_fingerprint);
        });

        gate.Find("#ns-pair-address").Change("192.168.4.20");
        gate.Find("#ns-pair-code").Change("123 456");
        gate.Find("form").Submit();

        gate.WaitForAssertion(() => Assert.Equal(string.Join(':', Enumerable.Repeat("CC", 32)), gate.Find(".ns-fingerprint code").TextContent));
        Assert.Equal("192.168.4.20:7311", Assert.Single(asked));
        Assert.Empty(_computer.Claims);

        gate.Find("button.ns-button-primary").Click();
        gate.WaitForElement("#library");
        Assert.Equal("123456 as Test phone", Assert.Single(_computer.Claims));
    }

    [Theory]
    [InlineData("my-computer", "7311", "123456", "Type the computer's address")]
    [InlineData("192.168.4.20", "http", "123456", "The port is a number")]
    [InlineData("192.168.4.20", "7311", "12", "Type the pairing code")]
    public async Task What_is_typed_is_checked_before_anything_is_asked_of_the_network(string address, string port, string code, string expected)
    {
        await _connection.StartAsync(Token);
        var gate = RenderGate((_, _, _) => throw new InvalidOperationException("The network was asked."));

        gate.Find("#ns-pair-address").Change(address);
        gate.Find("#ns-pair-port").Change(port);
        gate.Find("#ns-pair-code").Change(code);
        gate.Find("form").Submit();

        gate.WaitForAssertion(() => Assert.Contains(expected, gate.Find(".ns-error").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Nothing_at_the_typed_address_is_said_so()
    {
        await _connection.StartAsync(Token);
        var gate = RenderGate((_, _, _) => Task.FromResult<string?>(null));

        gate.Find("#ns-pair-address").Change("192.168.4.20");
        gate.Find("#ns-pair-code").Change("123456");
        gate.Find("form").Submit();

        gate.WaitForAssertion(() => Assert.Contains("Nothing answered at that address", gate.Find(".ns-error").TextContent, StringComparison.Ordinal));
        Assert.Empty(gate.FindAll(".ns-fingerprint"));
    }

    [Fact]
    public async Task A_paired_phone_goes_straight_to_the_library()
    {
        AlreadyPaired();
        await _connection.StartAsync(Token);

        var gate = RenderGate();

        gate.WaitForElement("#library");
        Assert.Equal("GET https://192.168.4.20:7311/api/v1/devices/me Bearer token-of-this-phone", Assert.Single(_computer.Requests));
    }

    [Fact]
    public async Task The_screens_requests_go_to_the_computer_with_the_phones_token()
    {
        AlreadyPaired();
        await _connection.StartAsync(Token);
        _computer.Requests.Clear();

        using var response = await _connection.Client.GetAsync(new Uri("api/v1/assets?skip=0&take=5", UriKind.Relative), Token);

        Assert.Equal("GET https://192.168.4.20:7311/api/v1/assets?skip=0&take=5 Bearer token-of-this-phone", Assert.Single(_computer.Requests));
    }

    [Fact]
    public async Task A_phone_removed_at_the_computer_is_told_and_can_pair_again()
    {
        AlreadyPaired();
        await _connection.StartAsync(Token);
        var gate = RenderGate();
        gate.WaitForElement("#library");

        // Removed while the library is open: the next request any screen makes is refused.
        _computer.Knows = false;
        using (await _connection.Client.GetAsync(new Uri("api/v1/assets", UriKind.Relative), Token))
        {
        }

        gate.WaitForAssertion(() => Assert.Contains("This phone was removed", gate.Markup, StringComparison.Ordinal));
        Assert.Empty(gate.FindAll("#library"));

        gate.Find("button.ns-button-primary").Click();
        gate.WaitForAssertion(() => Assert.Contains("Pair this phone with your computer", gate.Markup, StringComparison.Ordinal));
        Assert.Null(_store.Saved);
    }

    [Fact]
    public async Task A_computer_that_stops_answering_is_said_so_and_the_library_returns_when_it_does()
    {
        AlreadyPaired();
        await _connection.StartAsync(Token);
        var gate = RenderGate();
        gate.WaitForElement("#library");

        _computer.Up = false;
        await Assert.ThrowsAsync<HttpRequestException>(() => _connection.Client.GetAsync(new Uri("api/v1/assets", UriKind.Relative), Token));
        gate.WaitForAssertion(() => Assert.Contains("Your computer is not answering", gate.Markup, StringComparison.Ordinal));

        // Still not there: the same screen, not a flash of something else.
        gate.Find("button.ns-button-primary").Click();
        gate.WaitForAssertion(() => Assert.Contains("Your computer is not answering", gate.Markup, StringComparison.Ordinal));

        _computer.Up = true;
        gate.Find("button.ns-button-primary").Click();
        gate.WaitForElement("#library");
        Assert.Equal("token-of-this-phone", _store.Saved?.Token);
    }

    [Fact]
    public async Task A_computer_that_goes_silent_is_not_answering_just_as_one_that_refuses_is()
    {
        AlreadyPaired();
        await _connection.StartAsync(Token);
        var gate = RenderGate();
        gate.WaitForElement("#library");

        // Switched off, or gone from the network: connecting runs out of time and nothing refuses.
        _computer.Silent = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _connection.Client.GetAsync(new Uri("api/v1/assets", UriKind.Relative), Token));
        gate.WaitForAssertion(() => Assert.Contains("Your computer is not answering", gate.Markup, StringComparison.Ordinal));
        Assert.Contains("Forget this computer", gate.Markup, StringComparison.Ordinal);

        _computer.Silent = false;
        gate.Find("button.ns-button-primary").Click();
        gate.WaitForElement("#library");
    }

    [Fact]
    public async Task A_request_the_screen_gave_up_itself_says_nothing_about_the_computer()
    {
        AlreadyPaired();
        await _connection.StartAsync(Token);
        var gate = RenderGate();
        gate.WaitForElement("#library");

        using var left = new CancellationTokenSource();
        await left.CancelAsync();
        _computer.Silent = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _connection.Client.GetAsync(new Uri("api/v1/assets", UriKind.Relative), left.Token));

        Assert.IsType<RemoteState.Connected>(_connection.State);
        Assert.NotEmpty(gate.FindAll("#library"));
    }

    [Fact]
    public async Task A_phone_that_has_not_let_the_app_onto_the_network_is_told_and_nothing_is_tried()
    {
        AlreadyPaired();
        _allowed = false;
        await _connection.StartAsync(Token);
        var gate = RenderGate();

        Assert.Contains("NeonSift is not allowed onto your network", gate.Markup, StringComparison.Ordinal);
        Assert.Empty(_computer.Requests);

        // Allowed afterwards (the person answered the phone's question): Try again is enough.
        _allowed = true;
        gate.Find("button.ns-button-primary").Click();
        gate.WaitForElement("#library");
    }

    [Fact]
    public async Task Pairing_without_the_networks_permission_says_so_and_sends_nothing()
    {
        _allowed = false;
        await _connection.StartAsync(Token);
        var gate = RenderGate((_, _, _) => throw new InvalidOperationException("The network was asked."));
        _connection.Offer(Link());
        gate.WaitForElement("#ns-device-name");

        gate.Find("button.ns-button-primary").Click();
        gate.WaitForAssertion(() => Assert.Contains("has not let NeonSift reach devices", gate.Find(".ns-error").TextContent, StringComparison.Ordinal));
        Assert.Empty(_computer.Requests);

        // The same when typed by hand: not even the certificate is read.
        _connection.DeclineOffer();
        gate.WaitForElement("#ns-pair-address").Change("192.168.4.20");
        gate.Find("#ns-pair-code").Change("123456");
        gate.Find("form").Submit();
        gate.WaitForAssertion(() => Assert.Contains("has not let NeonSift reach devices", gate.Find(".ns-error").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Another_certificate_at_the_computers_address_is_named_and_gets_no_token()
    {
        AlreadyPaired();
        _computer.Fingerprint = new string('E', 64);
        await _connection.StartAsync(Token);

        var gate = RenderGate();

        Assert.Contains("This is not the computer you paired with", gate.Markup, StringComparison.Ordinal);
        Assert.Empty(_computer.Requests);
    }

    [Fact]
    public async Task An_address_that_does_not_answer_is_passed_over_for_one_that_does()
    {
        _store.Saved = new SavedConnection(["192.168.4.99", "192.168.4.20"], 7311, s_fingerprint, "token-of-this-phone", "Test phone");
        _computer.Deaf.Add("192.168.4.99");

        await _connection.StartAsync(Token);

        Assert.Equal(new RemoteState.Connected("192.168.4.20", "Test phone"), _connection.State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"Hosts":[],"Port":7311,"CertificateSha256":"CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC","Token":"t","DeviceName":"n"}""")]
    [InlineData("""{"Hosts":["evil.example"],"Port":7311,"CertificateSha256":"CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC","Token":"t","DeviceName":"n"}""")]
    [InlineData("""{"Hosts":["192.168.4.20"],"Port":0,"CertificateSha256":"CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC","Token":"t","DeviceName":"n"}""")]
    [InlineData("""{"Hosts":["192.168.4.20"],"Port":7311,"CertificateSha256":"short","Token":"t","DeviceName":"n"}""")]
    [InlineData("""{"Hosts":["192.168.4.20"],"Port":7311,"CertificateSha256":"CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC","Token":"","DeviceName":"n"}""")]
    public void A_saved_connection_that_is_not_whole_means_not_paired(string? saved) =>
        Assert.Null(SavedConnection.TryParse(saved));

    [Fact]
    public void A_saved_connection_reads_back_as_it_was_written_and_does_not_print_its_token()
    {
        var saved = new SavedConnection(["192.168.4.20", "fd00::20"], 7311, s_fingerprint, "token-of-this-phone", "Test phone");

        var back = SavedConnection.TryParse(saved.ToJson());

        Assert.NotNull(back);
        Assert.Equal(saved.Hosts, back.Hosts);
        Assert.Equal((saved.Port, saved.CertificateSha256, saved.Token, saved.DeviceName), (back.Port, back.CertificateSha256, back.Token, back.DeviceName));
        Assert.DoesNotContain("token-of-this-phone", saved.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The computer, as the phone's transport sees it.</summary>
    private sealed class Computer(string fingerprint) : HttpMessageHandler
    {
        public string Fingerprint { get; set; } = fingerprint;

        public Func<string?> Pin { get; set; } = () => null;

        public bool Up { get; set; } = true;

        /// <summary>Connecting runs out of time, as the real handler's connect timeout does.</summary>
        public bool Silent { get; set; }

        public bool Knows { get; set; } = true;

        public string Code { get; set; } = "123456";

        public HashSet<string> Deaf { get; } = [];

        public List<string> Requests { get; } = [];

        public List<string> Claims { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Silent)
            {
                throw new TaskCanceledException("The connection attempt timed out.", new TimeoutException());
            }

            if (!Up || Deaf.Contains(request.RequestUri!.Host))
            {
                throw new HttpRequestException("Nothing answered.");
            }

            // What the real handler does when the certificate is not the pinned one: no request is sent.
            if (Pin() != Fingerprint)
            {
                throw new HttpRequestException("The SSL connection could not be established.", new AuthenticationException("The remote certificate was rejected."));
            }

            Requests.Add($"{request.Method} {request.RequestUri} {request.Headers.Authorization}".TrimEnd());
            switch (request.RequestUri.AbsolutePath)
            {
                case "/api/v1/pairing/claim":
                    var claim = await request.Content!.ReadFromJsonAsync(NeonSiftJsonContext.Default.ClaimPairingRequest, cancellationToken);
                    Claims.Add($"{claim!.Code} as {claim.DeviceName}");
                    return claim.Code == Code
                        ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new PairedDevice(7, claim.DeviceName ?? "", "the-new-token"), NeonSiftJsonContext.Default.PairedDevice) }
                        : new HttpResponseMessage(HttpStatusCode.Forbidden);
                default:
                    return new HttpResponseMessage(Knows ? HttpStatusCode.OK : HttpStatusCode.Unauthorized) { Content = new StringContent("{}") };
            }
        }
    }

    private sealed class Store : IConnectionStore
    {
        public SavedConnection? Saved { get; set; }

        public Task<SavedConnection?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Saved);

        public bool SaveFails { get; set; }

        public Task SaveAsync(SavedConnection connection, CancellationToken cancellationToken = default)
        {
            if (SaveFails)
            {
                // Android's store throws exceptions of its own kinds; any kind must be handled.
                return Task.FromException(new NotSupportedException("the keystore is locked"));
            }

            Saved = connection;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Saved = null;
            return Task.CompletedTask;
        }
    }
}
