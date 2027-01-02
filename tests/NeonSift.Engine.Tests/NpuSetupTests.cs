using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference.Npu;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>Accepting the license, and having Windows install the NPU's software (sprint 15).</summary>
public sealed class NpuSetupServiceTests : IDisposable
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 28, 9, 30, 0, TimeSpan.Zero);

    private readonly TempFolder _data = new("neonsift-npu-setup");
    private readonly FakeNpuProvider _provider = new();
    private readonly Lifetime _lifetime = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _lifetime.Dispose();
        _data.Dispose();
    }

    private NpuConsent Consent() => new(new CatalogOptions(_data.Path));

    private NpuSetupService Service() => new(_provider, Consent(), new At(s_now), _lifetime, NullLogger<NpuSetupService>.Instance);

    private static async Task<NpuSetup> SettledAsync(NpuSetupService service)
    {
        while (service.Status() is { State: NpuSetupState.Installing })
        {
            await Task.Delay(10, Token);
        }

        return service.Status();
    }

    [Fact]
    public void Until_someone_accepts_it_is_only_offered_and_windows_is_asked_for_nothing()
    {
        var status = Service().Status();

        Assert.Equal(new NpuSetup(NpuSetupState.Offered), status);
        Assert.Null(Consent().AcceptedAt());
        Assert.Equal((0, 0), (_provider.Installs, _provider.Registrations));
    }

    [Fact]
    public async Task Saying_not_now_is_remembered_until_a_yes_and_asks_windows_for_nothing()
    {
        var service = Service();

        var declined = service.Withdraw();

        Assert.Equal(new NpuSetup(NpuSetupState.Declined), declined);
        Assert.Equal(NpuSetupState.Declined, Service().Status().State);     // the next start remembers
        Assert.Equal((0, 0), (_provider.Installs, _provider.Registrations));

        service.Accept();
        await SettledAsync(service);
        Assert.False(Consent().Declined);
    }

    [Fact]
    public async Task Accepting_is_written_down_and_windows_installs_once_and_the_npu_is_for_the_next_start()
    {
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.Install = (progress, _) =>
        {
            progress.Report(0.4);
            reported.SetResult();
            return release.Task;
        };
        var service = Service();

        service.Accept();
        await reported.Task.WaitAsync(Token);
        var during = service.Accept();                  // a second press while it runs starts nothing

        Assert.Equal(new NpuSetup(NpuSetupState.Installing, Progress: 0.4, AcceptedAtUtc: s_now), during);
        Assert.Equal(s_now, Consent().AcceptedAt());
        Assert.Equal(NpuConsent.TermsShown, File.ReadAllLines(Path.Combine(_data.Path, "npu-licence-accepted.txt"))[1]);

        release.SetResult(null);
        var after = await SettledAsync(service);

        Assert.Equal(new NpuSetup(NpuSetupState.RestartNeeded, AcceptedAtUtc: s_now), after);
        Assert.Equal(1, _provider.Installs);
        Assert.Equal(0, _provider.Registrations);       // the backend was chosen when the engine started

        // The next start: the backend registered it, and there is nothing more to say.
        _provider.IsRegistered = true;
        Assert.Equal(new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: s_now), Service().Status());
    }

    [Fact]
    public async Task What_windows_says_when_it_cannot_install_is_shown_and_trying_again_asks_again()
    {
        _provider.Install = (_, _) => Task.FromResult<string?>("Windows could not reach its store.");
        var service = Service();

        service.Accept();
        var failed = await SettledAsync(service);

        Assert.Equal(NpuSetupState.Failed, failed.State);
        Assert.Equal("Windows could not reach its store.", failed.Detail);

        _provider.Install = (_, _) => Task.FromResult<string?>(null);
        service.Accept();

        Assert.Equal(NpuSetupState.RestartNeeded, (await SettledAsync(service)).State);
        Assert.Equal(2, _provider.Installs);
    }

    [Fact]
    public async Task An_install_that_throws_is_a_failure_on_the_screen_not_a_crash()
    {
        _provider.Install = (_, _) => throw new InvalidOperationException("0x80070005");
        var service = Service();

        service.Accept();
        var failed = await SettledAsync(service);

        Assert.Equal(NpuSetupState.Failed, failed.State);
        Assert.Contains("0x80070005", failed.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closing_the_engine_stops_the_wait_on_windows()
    {
        _provider.Install = async (_, cancel) =>
        {
            await Task.Delay(Timeout.Infinite, cancel);
            return null;
        };
        var service = Service();
        service.Accept();

        _lifetime.Stop();

        Assert.Equal(NpuSetupState.Failed, (await SettledAsync(service)).State);
    }

    [Fact]
    public async Task Taking_the_yes_back_removes_the_note_and_says_the_npu_stays_until_the_next_start()
    {
        var service = Service();
        service.Accept();
        await SettledAsync(service);
        _provider.IsRegistered = true;

        var withdrawn = service.Withdraw();

        Assert.Equal(NpuSetupState.Declined, withdrawn.State);
        Assert.Contains("until NeonSift is closed", withdrawn.Detail, StringComparison.Ordinal);
        Assert.Null(Consent().AcceptedAt());
        service.Withdraw();                             // twice is not an error
    }

    [Fact]
    public async Task Taking_the_yes_back_while_windows_works_stops_the_wait_and_its_outcome_changes_nothing()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.Install = (progress, cancel) =>
        {
            cancel.Register(() =>
            {
                progress.Report(0.9);               // a late report from the install that was called off
                stopped.SetResult();
            });
            started.SetResult();
            return release.Task;                    // Windows finishes anyway, as it may
        };
        var service = Service();
        service.Accept();
        await started.Task.WaitAsync(Token);

        var withdrawn = service.Withdraw();
        await stopped.Task.WaitAsync(Token);

        Assert.Equal(new NpuSetup(NpuSetupState.Declined), withdrawn);

        release.SetResult(null);
        await Task.Delay(50, Token);

        Assert.Equal(new NpuSetup(NpuSetupState.Declined), service.Status());
        Assert.Null(Consent().AcceptedAt());
    }

    [Fact]
    public void A_yes_that_cannot_be_written_down_is_a_failure_and_windows_is_asked_for_nothing()
    {
        // A folder where the note should be: it can be neither written nor read as a note.
        Directory.CreateDirectory(Path.Combine(_data.Path, "npu-licence-accepted.txt"));
        var service = Service();

        var status = service.Accept();

        Assert.Equal(NpuSetupState.Failed, status.State);
        Assert.Contains("could not write down that you accepted", status.Detail, StringComparison.Ordinal);
        Assert.Null(status.AcceptedAtUtc);
        Assert.Equal(0, _provider.Installs);

        var withdrawn = service.Withdraw();

        Assert.Equal(NpuSetupState.Failed, withdrawn.State);
        Assert.Contains("could not take your acceptance back", withdrawn.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_machine_that_cannot_have_the_npu_is_told_why_and_accepting_does_nothing()
    {
        _provider.WhyNotOffered = "the Hexagon NPU is only reachable from an ARM64 build.";

        var status = Service().Accept();

        Assert.Equal(new NpuSetup(NpuSetupState.Unavailable, "The Hexagon NPU is only reachable from an ARM64 build."), status);
        Assert.Null(Consent().AcceptedAt());
        Assert.Equal(0, _provider.Installs);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("2026-12-28T09:30:00.0000000+00:00")]                                    // a time, and nothing about what was shown
    [InlineData("2026-12-28T09:30:00.0000000+00:00\nsome-earlier-wording")]              // agreed to something the screen no longer says
    public void A_note_without_a_time_or_for_other_terms_than_the_ones_shown_now_is_not_a_yes(string note)
    {
        File.WriteAllText(Path.Combine(_data.Path, "npu-licence-accepted.txt"), note);

        Assert.Null(Consent().AcceptedAt());
        Assert.Equal(NpuSetupState.Offered, Service().Status().State);
    }

    private sealed class At(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Lifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void Stop() => _stopping.Cancel();

        public void StopApplication() => Stop();

        public void Dispose() => _stopping.Dispose();
    }
}

/// <summary>The same through the API: only the person at the computer may accept.</summary>
public sealed class NpuSetupEndpointTests : IAsyncDisposable
{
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

    [Fact]
    public async Task The_owner_accepts_through_the_client_and_can_take_it_back()
    {
        var owner = Owner();
        Assert.Equal(NpuSetupState.Offered, (await owner.GetNpuSetupAsync(Token)).State);

        var accepted = await owner.AcceptNpuLicenseAsync(Token);
        while (accepted.State == NpuSetupState.Installing)
        {
            await Task.Delay(10, Token);
            accepted = await owner.GetNpuSetupAsync(Token);
        }

        Assert.Equal(NpuSetupState.RestartNeeded, accepted.State);
        Assert.NotNull(accepted.AcceptedAtUtc);
        Assert.True(File.Exists(Path.Combine(_factory.DataDirectory, "npu-licence-accepted.txt")));
        Assert.Equal(1, _factory.Npu.Installs);

        Assert.Equal(NpuSetupState.Declined, (await owner.WithdrawNpuLicenseAsync(Token)).State);
        Assert.False(File.Exists(Path.Combine(_factory.DataDirectory, "npu-licence-accepted.txt")));
    }

    [Fact]
    public async Task Starting_the_engine_and_reading_the_state_ask_windows_for_nothing()
    {
        await Owner().GetSystemInfoAsync(Token);
        await Owner().GetNpuSetupAsync(Token);

        Assert.Equal((0, 0), (_factory.Npu.Installs, _factory.Npu.Registrations));
    }

    [Fact]
    public async Task The_engine_answers_while_the_NPU_is_still_starting_and_says_so()
    {
        new NpuConsent(new CatalogOptions(_factory.DataDirectory)).Accept(DateTimeOffset.UtcNow);
        using var held = new ManualResetEventSlim();
        _factory.Npu.RegisterHeld = held;
        _factory.Npu.RegisterProblem = "Windows would not";
        try
        {
            var owner = Owner();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            var info = await owner.GetSystemInfoAsync(timeout.Token);
            Assert.Equal((SystemInfo.BackendStarting, null, null), (info.Backend, info.ModelProblem, info.BackendNote));
            Assert.Equal(0, (await owner.GetAssetsAsync(cancellationToken: timeout.Token)).Total);

            held.Set();
            while ((info = await owner.GetSystemInfoAsync(timeout.Token)).Backend == SystemInfo.BackendStarting)
            {
                await Task.Delay(20, timeout.Token);
            }

            // No model is installed here, so nothing runs in the end either; that is said now, as it was before.
            Assert.Equal("none", info.Backend);
            Assert.NotNull(info.ModelProblem);
            Assert.Equal(1, _factory.Npu.Registrations);
        }
        finally
        {
            held.Set();
        }
    }

    [Fact]
    public async Task A_paired_device_can_neither_accept_nor_withdraw_nor_read_the_state()
    {
        var code = await Owner().CreatePairingCodeAsync(Token);
        var paired = Assert.IsType<PairedDevice>(await new NeonSiftHttpClient(Http(token: null)).ClaimPairingAsync(code.Code, "Phone", Token));
        var device = Http(paired.Token);

        using var read = await device.GetAsync("/api/v1/system/npu", Token);
        using var accept = await device.PostAsync("/api/v1/system/npu", content: null, Token);
        using var withdraw = await device.DeleteAsync("/api/v1/system/npu", Token);

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, accept.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, withdraw.StatusCode);
        Assert.Equal(0, _factory.Npu.Installs);
        Assert.False(File.Exists(Path.Combine(_factory.DataDirectory, "npu-licence-accepted.txt")));
    }

    [Theory]
    [InlineData("Origin", "https://example.com")]
    [InlineData("Origin", "null")]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "same-site")]
    public async Task A_web_page_in_the_owners_browser_cannot_accept_for_them_on_an_engine_with_no_token(string header, string value)
    {
        // An engine started by hand has no token, so anything on the machine is the owner;
        // a browser posting from some page names where it comes from.
        await using var open = new EngineFactory();
        var page = open.CreateClient();
        page.DefaultRequestHeaders.TryAddWithoutValidation(header, value);

        using var accept = await page.PostAsync("/api/v1/system/npu", content: null, Token);
        using var withdraw = await page.DeleteAsync("/api/v1/system/npu", Token);

        Assert.Equal(HttpStatusCode.Forbidden, accept.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, withdraw.StatusCode);
        Assert.Equal(0, open.Npu.Installs);
        Assert.False(File.Exists(Path.Combine(open.DataDirectory, "npu-licence-accepted.txt")));

        // The same engine, asked by a program: the app, the web host, a script.
        Assert.NotEqual(NpuSetupState.Offered, (await open.CreateNeonSiftClient().AcceptNpuLicenseAsync(Token)).State);
    }

    [Fact]
    public async Task Even_with_the_owners_token_it_is_refused_from_another_machine()
    {
        _factory.ArrivesFrom = IPAddress.Parse("192.168.4.20");
        var http = Http(s_launch);

        using var accept = await http.PostAsync("/api/v1/system/npu", content: null, Token);

        Assert.Equal(HttpStatusCode.Forbidden, accept.StatusCode);
        Assert.Equal("local_only", (await accept.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.ApiError, Token))!.Code);
        Assert.Equal(0, _factory.Npu.Installs);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => new NeonSiftHttpClient(http).AcceptNpuLicenseAsync(Token));
        Assert.Contains("machine the engine runs on", failure.Message, StringComparison.Ordinal);
    }
}
