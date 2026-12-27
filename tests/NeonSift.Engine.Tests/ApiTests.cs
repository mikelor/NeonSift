using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

public sealed class ApiTests : IAsyncDisposable
{
    private readonly EngineFactory _factory = new();
    private readonly TempFolder _photos = new("neonsift-photos");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        // Asynchronously: the catalog closes its writer before the scratch folder is deleted.
        await _factory.DisposeAsync();
        _photos.Dispose();
    }

    [Fact]
    public async Task A_folder_added_through_the_api_is_scanned_and_reported_over_the_event_stream()
    {
        for (var i = 0; i < 12; i++)
        {
            _photos.WriteFile($@"trip\{i:D2}.jpg", seed: i);
        }

        var client = _factory.CreateNeonSiftClient();
        Assert.Equal(new Idle(0, 0, 0), await client.GetIngestionStatusAsync(Token));

        var root = await client.AddRootAsync(_photos.Path, Token);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        IngestionStatus? last = null;
        await foreach (var status in client.WatchIngestionAsync(timeout.Token))
        {
            last = status;
            if (status is Idle { Assets: 12 })
            {
                break;
            }
        }

        Assert.Equal(new Idle(12, 0, 0), last);
        Assert.True(root.IsOnline);

        var roots = await client.GetRootsAsync(Token);
        Assert.Equal(root, Assert.Single(roots));

        var volume = Assert.Single(await client.GetVolumesAsync(Token));
        Assert.Equal(root.VolumeId, volume.VolumeId);
        Assert.True(volume.IsOnline);
        Assert.StartsWith(volume.MountPath!, _photos.Path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Adding_the_same_folder_twice_returns_the_same_root()
    {
        var http = _factory.CreateClient();

        var first = await http.PostAsJsonAsync("/api/v1/roots", new AddRootRequest(_photos.Path), NeonSiftJsonContext.Default.AddRootRequest, Token);
        var second = await http.PostAsJsonAsync("/api/v1/roots", new AddRootRequest(_photos.Path.ToUpperInvariant() + @"\"), NeonSiftJsonContext.Default.AddRootRequest, Token);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(
            await first.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.RootInfo, Token),
            await second.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.RootInfo, Token));
    }

    [Theory]
    [InlineData("relative\\folder")]
    [InlineData(@"\\?\C:\Windows")]
    [InlineData(@"C:\this-folder-does-not-exist-neonsift")]
    public async Task A_bad_folder_is_refused_with_a_reason(string path)
    {
        var client = _factory.CreateNeonSiftClient();

        var ex = await Assert.ThrowsAsync<NeonSiftApiException>(() => client.AddRootAsync(path, Token));

        Assert.Equal("invalid_path", ex.Error.Code);
        Assert.Empty(await client.GetRootsAsync(Token));
    }

    [Fact]
    public async Task A_root_can_be_removed_once()
    {
        var client = _factory.CreateNeonSiftClient();
        var root = await client.AddRootAsync(_photos.Path, Token);

        Assert.True(await client.RemoveRootAsync(root.RootId, Token));
        Assert.False(await client.RemoveRootAsync(root.RootId, Token));
        Assert.Empty(await client.GetRootsAsync(Token));
    }

    [Fact]
    public async Task Scan_and_cancel_are_accepted_when_nothing_is_watched()
    {
        var client = _factory.CreateNeonSiftClient();

        await client.StartScanAsync(Token);
        await client.CancelScanAsync(Token);

        Assert.IsType<Idle>(await client.GetIngestionStatusAsync(Token));
    }

    [Fact]
    public async Task Status_json_carries_a_kind_discriminator_in_camel_case()
    {
        var json = await _factory.CreateClient().GetStringAsync("/api/v1/ingestion/status", Token);

        using var document = JsonDocument.Parse(json);
        Assert.Equal("idle", document.RootElement.GetProperty("kind").GetString());
        Assert.Equal(0, document.RootElement.GetProperty("assets").GetInt64());
    }

    [Fact]
    public void Every_status_case_round_trips_through_the_source_generated_context()
    {
        IngestionStatus[] cases =
        [
            new Idle(3, 2, 1),
            new Scanning("Photos", 42),
            new Processing(5, 4, 3, 2, 1.5, "qnn-htp"),
            new Paused("battery"),
            new Faulted("hash", "IOException"),
        ];

        foreach (var status in cases)
        {
            var json = JsonSerializer.Serialize(status, NeonSiftJsonContext.Default.IngestionStatus);
            Assert.Contains("\"kind\":", json, StringComparison.Ordinal);
            Assert.Equal(status, JsonSerializer.Deserialize(json, NeonSiftJsonContext.Default.IngestionStatus));
        }
    }
}
