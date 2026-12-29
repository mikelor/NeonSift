using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Inference.Fetch;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>Downloading the search model: exactly the bytes the build names, or nothing (sprint 15).</summary>
public sealed class ModelFetcherTests : IDisposable
{
    private readonly TempFolder _models = new("neonsift-model-fetch");
    private readonly FakeModelHost _host = TinyModel.Host();
    private readonly ModelSource _source = TinyModel.Source();
    private readonly List<double> _progress = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _models.Dispose();

    private Task FetchAsync(ModelFetcher? fetcher = null) =>
        (fetcher ?? new ModelFetcher(_host)).FetchAsync(_source, _models.Path, new Sync(_progress), Token);

    private string Part(Uri url) => _models.Combine(Path.Combine(ModelFetcher.WorkFolder, Path.GetFileName(url.LocalPath) + ".part"));

    private void AssertInPlace()
    {
        Assert.Equal(TinyModel.Image, File.ReadAllBytes(_models.Combine("image.bin")));
        Assert.Equal(TinyModel.Text, File.ReadAllBytes(_models.Combine("text.bin")));
        Assert.Equal(TinyModel.TokenizerFile, File.ReadAllBytes(_models.Combine("tokenizer.bin")));
    }

    [Fact]
    public async Task Everything_arrives_is_checked_and_put_in_place_and_nothing_is_left_behind()
    {
        await FetchAsync();

        AssertInPlace();
        Assert.False(Directory.Exists(_models.Combine(ModelFetcher.WorkFolder)));
        Assert.False(File.Exists(_models.Combine("notes.json")));       // in the zip, and not asked for
        Assert.Equal(1, _progress[^1]);
        Assert.Equal(_progress.Order(), _progress);
    }

    [Fact]
    public async Task The_requests_say_what_is_wanted_and_nothing_else()
    {
        await FetchAsync();

        // The small file first: a server that says no says it before the big download, not after.
        Assert.Equal([TinyModel.Tokenizer, TinyModel.Archive], _host.Requests.Select(request => request.Url));
        Assert.All(_host.Requests, request =>
        {
            Assert.Equal("NeonSift", request.UserAgent);
            Assert.Equal(["User-Agent"], request.Headers);      // no cookie, no account, no range on a first try
        });
    }

    [Fact]
    public async Task A_download_that_broke_off_is_kept_and_the_next_try_carries_on_from_there()
    {
        _host.CloseAfter = 4;
        var first = await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        Assert.Contains("files.example closed the connection", first.Message, StringComparison.Ordinal);
        Assert.Equal(4, new FileInfo(Part(TinyModel.Tokenizer)).Length);
        Assert.False(File.Exists(_models.Combine("tokenizer.bin")));

        await FetchAsync();

        AssertInPlace();
        Assert.Equal([null, 4L, null], _host.Requests.Select(request => request.From));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_server_that_is_busy_when_asked_to_carry_on_costs_nothing_of_what_arrived(HttpStatusCode busy)
    {
        _host.CloseAfter = 4;
        await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        _host.Refuse = busy;
        var failure = await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        Assert.Contains($"answered {(int)busy}", failure.Message, StringComparison.Ordinal);
        Assert.Contains("What has arrived is kept", failure.Message, StringComparison.Ordinal);
        Assert.Equal(4, new FileInfo(Part(TinyModel.Tokenizer)).Length);

        _host.Refuse = null;
        await FetchAsync();

        AssertInPlace();
        Assert.Equal([null, 4L, 4L, null], _host.Requests.Select(request => request.From));
    }

    [Fact]
    public async Task A_server_that_says_the_range_cannot_be_had_has_the_download_start_again()
    {
        _host.CloseAfter = 4;
        await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        _host.Refuse = HttpStatusCode.RequestedRangeNotSatisfiable;
        await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        Assert.False(File.Exists(Part(TinyModel.Tokenizer)));
    }

    [Fact]
    public async Task With_no_connection_it_says_so_and_keeps_what_arrived()
    {
        _host.CloseAfter = 4;
        await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        _host.Offline = true;
        var failure = await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        Assert.Contains("files.example could not be reached", failure.Message, StringComparison.Ordinal);
        Assert.Equal(4, new FileInfo(Part(TinyModel.Tokenizer)).Length);
    }

    [Fact]
    public async Task An_archive_with_more_data_than_it_declares_is_stopped_at_the_declared_size_and_thrown_away()
    {
        // Five megabytes of data behind a directory that says five bytes, as a made-up archive could.
        var zip = TinyModel.Zip(text: new byte[5_000_000]);
        var name = "pack/text/text.bin"u8;
        var header = zip.AsSpan().LastIndexOf(name) - 46;                 // the entry in the central directory
        Assert.Equal(0x02014b50u, BitConverter.ToUInt32(zip, header));
        BitConverter.TryWriteBytes(zip.AsSpan(header + 24, 4), 5u);     // its declared size, unpacked
        _host.Files[TinyModel.Archive] = zip;
        var source = _source with { Archive = _source.Archive with { Bytes = zip.Length } };
        var seen = new List<double>();

        var failure = await Assert.ThrowsAsync<ModelFetchException>(
            () => new ModelFetcher(_host).FetchAsync(source, _models.Path, new Sync(seen), Token));

        // .NET reads no further than the size declared and then finds the data does not end there.
        Assert.IsType<InvalidDataException>(failure.InnerException);
        Assert.True(new FileInfo(_models.Combine("image.bin")).Length == 3, "The entry before it was fine and stays.");
        Assert.False(File.Exists(_models.Combine("text.bin")));
        Assert.False(File.Exists(_models.Combine("text.bin.part")));
        Assert.False(File.Exists(Part(TinyModel.Archive)));
    }

    [Fact]
    public async Task Stopping_while_a_file_is_being_unpacked_leaves_no_half_file_and_keeps_the_archive()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var unpacking = new Stopping(stop, after: 0.95);        // past the downloads, inside the unpack

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new ModelFetcher(_host).FetchAsync(_source, _models.Path, unpacking, stop.Token));

        Assert.Empty(Directory.EnumerateFiles(_models.Path, "*.part", SearchOption.TopDirectoryOnly));
        Assert.True(File.Exists(Part(TinyModel.Archive)));
    }

    [Fact]
    public async Task A_server_that_will_not_carry_on_sends_it_all_again_and_that_is_taken()
    {
        Directory.CreateDirectory(_models.Combine(ModelFetcher.WorkFolder));
        File.WriteAllBytes(Part(TinyModel.Tokenizer), [0, 0, 0]);       // and not even the right bytes
        _host.IgnoreRange = true;

        await FetchAsync();

        AssertInPlace();
    }

    [Fact]
    public async Task What_is_already_in_place_is_not_downloaded_again()
    {
        File.WriteAllBytes(_models.Combine("tokenizer.bin"), TinyModel.TokenizerFile);

        await FetchAsync();

        AssertInPlace();
        Assert.Equal([TinyModel.Archive], _host.Requests.Select(request => request.Url));
    }

    [Fact]
    public async Task A_file_that_is_not_the_one_expected_is_not_used_and_the_big_download_is_not_started()
    {
        _host.Files[TinyModel.Tokenizer] = [9, 10, 11, 12, 13, 14, 99];       // the right size, the wrong bytes

        var failure = await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        Assert.Contains("files.example sent is not the file NeonSift expects", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(_models.Combine("tokenizer.bin")));
        Assert.False(File.Exists(Part(TinyModel.Tokenizer)));
        Assert.DoesNotContain(TinyModel.Archive, _host.Requests.Select(request => request.Url));
    }

    [Fact]
    public async Task A_file_of_another_size_is_not_downloaded_at_all()
    {
        _host.Files[TinyModel.Tokenizer] = [1, 2, 3];

        var failure = await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        Assert.Contains("not the size NeonSift expects", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(_models.Combine("tokenizer.bin")));
    }

    [Fact]
    public async Task An_archive_with_a_changed_file_in_it_is_thrown_away_and_that_file_is_not_put_in_place()
    {
        var changed = TinyModel.Zip(image: [3, 2, 1]);
        Assert.Equal(_source.Archive.Bytes, changed.Length);        // only the hash can tell
        _host.Files[TinyModel.Archive] = changed;

        var failure = await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        Assert.Contains("models.example sent is not the file NeonSift expects", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(_models.Combine("image.bin")));
        Assert.False(File.Exists(_models.Combine("image.bin.part")));
        Assert.False(File.Exists(Part(TinyModel.Archive)));

        // Put right at the server, the next try succeeds.
        _host.Files[TinyModel.Archive] = TinyModel.Zip();
        await FetchAsync();
        AssertInPlace();
    }

    [Fact]
    public async Task Something_that_is_not_a_zip_is_thrown_away()
    {
        _host.Files[TinyModel.Archive] = new byte[_source.Archive.Bytes];

        await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        Assert.False(File.Exists(Part(TinyModel.Archive)));
        Assert.False(File.Exists(_models.Combine("image.bin")));
    }

    [Fact]
    public async Task A_server_that_says_no_is_named_with_what_it_said()
    {
        _host.Refuse = HttpStatusCode.Forbidden;

        var failure = await Assert.ThrowsAsync<ModelFetchException>(() => FetchAsync());

        Assert.Equal("files.example answered 403 (Refused) and sent no file.", failure.Message);
    }

    [Fact]
    public async Task A_server_that_goes_quiet_is_given_up_on_and_what_arrived_is_kept()
    {
        _host.PauseAfter = 2;

        var failure = await Assert.ThrowsAsync<ModelFetchException>(
            () => FetchAsync(new ModelFetcher(_host, stallAfter: TimeSpan.FromMilliseconds(200))));

        Assert.Contains("files.example sent nothing", failure.Message, StringComparison.Ordinal);
        Assert.Equal(2, new FileInfo(Part(TinyModel.Tokenizer)).Length);
    }

    [Fact]
    public async Task With_too_little_room_nothing_is_downloaded()
    {
        var failure = await Assert.ThrowsAsync<ModelFetchException>(
            () => FetchAsync(new ModelFetcher(_host) { FreeSpace = _ => 1_000_000 }));

        Assert.Contains("GB free", failure.Message, StringComparison.Ordinal);
        Assert.Empty(_host.Requests);
    }

    [Fact]
    public void The_model_this_build_downloads_is_the_one_its_manifest_describes()
    {
        using var data = new TempFolder("neonsift-built-in");
        var store = new ModelStore(new CatalogOptions(data.Path), new ConfigurationBuilder().Build(), NullLogger<ModelStore>.Instance);
        var source = ModelSource.BuiltIn;

        Assert.True(source.Covers(store.Manifest!));
        Assert.Equal(1_405_312_437, source.DownloadBytes);
        Assert.All(source.Files.Select(file => file.Url).Append(source.Archive.Url), url => Assert.Equal("https", url.Scheme));
        Assert.All(source.Files.Select(file => file.Sha256).Concat(source.Archive.Entries.Select(entry => entry.Sha256)),
            hash => Assert.Matches("^[0-9a-f]{64}$", hash));
    }

    /// <summary>Asks for a stop once progress has passed a point.</summary>
    private sealed class Stopping(CancellationTokenSource stop, double after) : IProgress<double>
    {
        public void Report(double value)
        {
            if (value >= after)
            {
                stop.Cancel();
            }
        }
    }

    /// <summary>Reports where it is called, so the list is in order.</summary>
    private sealed class Sync(List<double> seen) : IProgress<double>
    {
        public void Report(double value) => seen.Add(value);
    }
}

/// <summary>Asking for the model, saying not now, and what the screen is told meanwhile.</summary>
public sealed class ModelSetupServiceTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-model-setup");
    private readonly FakeModelHost _host = TinyModel.Host();
    private readonly Lifetime _lifetime = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ModelSetupServiceTests() => WriteManifest();

    public void Dispose()
    {
        _lifetime.Dispose();
        _data.Dispose();
    }

    private string Models => _data.Combine("models");

    private void WriteManifest(string version = "1")
    {
        Directory.CreateDirectory(Models);
        File.WriteAllText(Path.Combine(Models, ModelStore.ManifestFileName), FakeModel.Manifest(version));
    }

    private ModelSetupService Service()
    {
        var catalog = new CatalogOptions(_data.Path);
        return new(
            new ModelStore(catalog, new ConfigurationBuilder().Build(), NullLogger<ModelStore>.Instance),
            TinyModel.Source(), new ModelFetcher(_host), catalog, _lifetime, NullLogger<ModelSetupService>.Instance);
    }

    private static async Task<ModelSetup> SettledAsync(ModelSetupService service)
    {
        while (service.Status() is { State: ModelSetupState.Downloading })
        {
            await Task.Delay(10, Token);
        }

        return service.Status();
    }

    [Fact]
    public void Until_someone_asks_it_is_only_offered_and_no_server_hears_of_it()
    {
        var status = Service().Status();

        Assert.Equal(new ModelSetup(ModelSetupState.Offered, DownloadBytes: TinyModel.Source().DownloadBytes, Model: FakeModel.Id, License: "none"), status);
        Assert.Empty(_host.Requests);
    }

    [Fact]
    public async Task Asking_downloads_it_once_and_it_is_used_from_the_next_start()
    {
        _host.PauseAfter = 2;
        var service = Service();

        var started = service.Download();
        await _host.Paused.Task.WaitAsync(Token);
        service.Download();                                         // a second click changes nothing
        var during = service.Status();
        _host.Release.SetResult();
        var after = await SettledAsync(service);

        Assert.Equal(ModelSetupState.Downloading, started.State);
        Assert.Equal(ModelSetupState.Downloading, during.State);
        Assert.InRange(during.Progress!.Value, 0.001, 0.999);
        Assert.Equal(ModelSetupState.RestartNeeded, after.State);
        Assert.Equal(2, _host.Requests.Count);
        Assert.Equal(TinyModel.Image, File.ReadAllBytes(Path.Combine(Models, "image.bin")));

        Assert.Equal(ModelSetupState.Installed, Service().Status().State);      // the next start
    }

    [Fact]
    public async Task Not_now_is_remembered_until_a_yes_and_no_server_hears_of_it()
    {
        var declined = Service().Decline();

        Assert.Equal(ModelSetupState.Declined, declined.State);
        Assert.Equal(ModelSetupState.Declined, Service().Status().State);       // the next start remembers
        Assert.Empty(_host.Requests);

        var service = Service();
        service.Download();
        await SettledAsync(service);
        Assert.False(File.Exists(_data.Combine(ModelSetupService.DeclinedFileName)));
    }

    [Fact]
    public async Task Stopping_a_download_keeps_what_arrived_and_a_later_yes_carries_on()
    {
        _host.PauseAfter = 2;
        var service = Service();
        service.Download();
        await _host.Paused.Task.WaitAsync(Token);

        var stopped = service.Decline();

        Assert.Equal(ModelSetupState.Declined, stopped.State);
        Assert.False(File.Exists(Path.Combine(Models, "tokenizer.bin")));

        _host.PauseAfter = null;
        service.Download();                                         // waits for the stopped one to let go
        var after = await SettledAsync(service);

        Assert.Equal(ModelSetupState.RestartNeeded, after.State);
        Assert.Equal(2L, _host.Requests[1].From);
    }

    [Fact]
    public async Task What_went_wrong_is_said_and_trying_again_tries_again()
    {
        _host.Refuse = HttpStatusCode.ServiceUnavailable;
        var service = Service();

        service.Download();
        var failed = await SettledAsync(service);

        Assert.Equal(ModelSetupState.Failed, failed.State);
        Assert.Equal("files.example answered 503 (Refused) and sent no file.", failed.Detail);

        _host.Refuse = null;
        service.Download();
        Assert.Equal(ModelSetupState.RestartNeeded, (await SettledAsync(service)).State);
    }

    [Fact]
    public async Task Closing_the_engine_stops_the_download()
    {
        _host.PauseAfter = 2;
        var service = Service();
        service.Download();
        await _host.Paused.Task.WaitAsync(Token);

        _lifetime.Stop();
        var after = await SettledAsync(service);

        Assert.Equal(ModelSetupState.Failed, after.State);
        Assert.Contains("closed before the model had arrived", after.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_model_that_is_in_place_is_installed_and_asking_or_declining_changes_nothing()
    {
        FakeModel.Write(Models);
        var service = Service();

        Assert.Equal(ModelSetupState.Installed, service.Status().State);
        Assert.Equal(ModelSetupState.Installed, service.Download().State);
        Assert.Equal(ModelSetupState.Installed, service.Decline().State);
        Assert.Empty(_host.Requests);
        Assert.False(File.Exists(_data.Combine(ModelSetupService.DeclinedFileName)));
    }

    [Fact]
    public void A_models_folder_that_describes_another_model_is_not_offered_a_download()
    {
        WriteManifest(version: "2");
        var service = Service();

        var status = service.Download();

        Assert.Equal(ModelSetupState.Unavailable, status.State);
        Assert.Contains("does not know where to download fake-model (2) from", status.Detail, StringComparison.Ordinal);
        Assert.Equal(0, status.DownloadBytes);
        Assert.Empty(_host.Requests);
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

/// <summary>The same through the API: only the person at the computer may have the engine download anything.</summary>
public sealed class ModelSetupEndpointTests : IAsyncDisposable
{
    private static readonly string s_launch = EngineToken.Create();

    private readonly EngineFactory _factory = new() { Token = s_launch, TinyModel = true };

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
    public async Task The_owner_asks_through_the_client_and_the_model_arrives()
    {
        var owner = Owner();
        Assert.Equal(ModelSetupState.Offered, (await owner.GetModelSetupAsync(Token)).State);

        var setup = await owner.DownloadModelAsync(Token);
        while (setup.State == ModelSetupState.Downloading)
        {
            await Task.Delay(10, Token);
            setup = await owner.GetModelSetupAsync(Token);
        }

        Assert.Equal(ModelSetupState.RestartNeeded, setup.State);
        Assert.True(File.Exists(Path.Combine(_factory.DataDirectory, "models", "image.bin")));
    }

    [Fact]
    public async Task The_owner_can_say_not_now()
    {
        Assert.Equal(ModelSetupState.Declined, (await Owner().DeclineModelAsync(Token)).State);
        Assert.Empty(_factory.ModelHost.Requests);
    }

    [Fact]
    public async Task Starting_the_engine_and_reading_the_state_reach_no_server()
    {
        await using var real = new EngineFactory();     // the model this build names, which a test folder never has

        await real.CreateNeonSiftClient().GetSystemInfoAsync(Token);
        var setup = await real.CreateNeonSiftClient().GetModelSetupAsync(Token);

        Assert.Equal(ModelSetupState.Offered, setup.State);
        Assert.Equal("siglip2-base-patch16-224", setup.Model);
        Assert.Equal("Apache-2.0", setup.License);
        Assert.Empty(real.ModelHost.Requests);
    }

    [Fact]
    public async Task A_paired_device_can_neither_ask_nor_decline_nor_read_the_state()
    {
        var code = await Owner().CreatePairingCodeAsync(Token);
        var paired = Assert.IsType<PairedDevice>(await new NeonSiftHttpClient(Http(token: null)).ClaimPairingAsync(code.Code, "Phone", Token));
        var device = Http(paired.Token);

        using var read = await device.GetAsync("/api/v1/system/model", Token);
        using var ask = await device.PostAsync("/api/v1/system/model", content: null, Token);
        using var decline = await device.DeleteAsync("/api/v1/system/model", Token);

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, ask.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, decline.StatusCode);
        Assert.Empty(_factory.ModelHost.Requests);
        Assert.False(File.Exists(Path.Combine(_factory.DataDirectory, ModelSetupService.DeclinedFileName)));
    }

    [Theory]
    [InlineData("Origin", "https://example.com")]
    [InlineData("Origin", "null")]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "same-site")]
    public async Task A_web_page_in_the_owners_browser_cannot_start_a_download_on_an_engine_with_no_token(string header, string value)
    {
        await using var open = new EngineFactory { TinyModel = true };
        var page = open.CreateClient();
        page.DefaultRequestHeaders.TryAddWithoutValidation(header, value);

        using var ask = await page.PostAsync("/api/v1/system/model", content: null, Token);
        using var decline = await page.DeleteAsync("/api/v1/system/model", Token);

        Assert.Equal(HttpStatusCode.Forbidden, ask.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, decline.StatusCode);
        Assert.Empty(open.ModelHost.Requests);
        Assert.False(File.Exists(Path.Combine(open.DataDirectory, ModelSetupService.DeclinedFileName)));

        // The same engine, asked by a program: the app, the web host, a script.
        Assert.NotEqual(ModelSetupState.Offered, (await open.CreateNeonSiftClient().DownloadModelAsync(Token)).State);
    }

    [Fact]
    public async Task Even_with_the_owners_token_it_is_refused_from_another_machine()
    {
        _factory.ArrivesFrom = IPAddress.Parse("192.168.4.20");
        var http = Http(s_launch);

        using var ask = await http.PostAsync("/api/v1/system/model", content: null, Token);

        Assert.Equal(HttpStatusCode.Forbidden, ask.StatusCode);
        Assert.Equal("local_only", (await ask.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.ApiError, Token))!.Code);
        Assert.Empty(_factory.ModelHost.Requests);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => new NeonSiftHttpClient(http).DownloadModelAsync(Token));
        Assert.Contains("machine the engine runs on", failure.Message, StringComparison.Ordinal);
    }
}
