using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NeonSift.Contracts;

namespace NeonSift.Client;

/// <summary>Talks to the engine's HTTP API. The <see cref="HttpClient"/> supplies the base address.</summary>
public sealed class NeonSiftHttpClient(HttpClient http) : INeonSiftClient
{
    private static readonly TimeSpan s_firstRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_maxRetryDelay = TimeSpan.FromSeconds(15);

    public async Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/system", NeonSiftJsonContext.Default.SystemInfo, cancellationToken)
            .ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned an empty system description.");

    public async Task<IReadOnlyList<VolumeInfo>> GetVolumesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/volumes", NeonSiftJsonContext.Default.IReadOnlyListVolumeInfo, cancellationToken)
            .ConfigureAwait(false) ?? [];

    public async Task<IReadOnlyList<RootInfo>> GetRootsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/roots", NeonSiftJsonContext.Default.IReadOnlyListRootInfo, cancellationToken)
            .ConfigureAwait(false) ?? [];

    public async Task<RootInfo> AddRootAsync(string path, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/v1/roots", new AddRootRequest(path), NeonSiftJsonContext.Default.AddRootRequest, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            ApiError? error = null;
            try
            {
                error = await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.ApiError, cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                // Not an error body of ours (a proxy, an older engine): fall through to the status code.
            }

            if (error is not null)
            {
                throw new NeonSiftApiException(error);
            }

            response.EnsureSuccessStatusCode();
        }

        return await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.RootInfo, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The engine returned an empty root.");
    }

    public async Task<bool> RemoveRootAsync(long rootId, CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/roots/{rootId}"), cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public Task StartScanAsync(CancellationToken cancellationToken = default) => PostAsync("api/v1/ingestion/scan", cancellationToken);

    public Task CancelScanAsync(CancellationToken cancellationToken = default) => PostAsync("api/v1/ingestion/cancel", cancellationToken);

    public async Task<AssetPage> GetAssetsAsync(int skip = 0, int take = 100, CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/v1/assets?skip={skip}&take={take}"),
            NeonSiftJsonContext.Default.AssetPage,
            cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned an empty page.");

    public async Task<IngestionStatus> GetIngestionStatusAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/ingestion/status", NeonSiftJsonContext.Default.IngestionStatus, cancellationToken)
            .ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned an empty ingestion status.");

    public async IAsyncEnumerable<IngestionStatus> WatchIngestionAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var delay = s_firstRetryDelay;

        while (!cancellationToken.IsCancellationRequested)
        {
            var events = ReadEventsAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    try
                    {
                        if (!await events.MoveNextAsync().ConfigureAwait(false))
                        {
                            break;
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException && !cancellationToken.IsCancellationRequested)
                    {
                        // The engine is restarting or the network dropped. Connect again below.
                        break;
                    }

                    delay = s_firstRetryDelay;
                    yield return events.Current;
                }
            }
            finally
            {
                await events.DisposeAsync().ConfigureAwait(false);
            }

            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }

            delay = delay * 2 < s_maxRetryDelay ? delay * 2 : s_maxRetryDelay;
        }
    }

    /// <summary>One connection to the event stream, until the server closes it.</summary>
    private async IAsyncEnumerable<IngestionStatus> ReadEventsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/ingestion/events");
        request.Headers.Accept.ParseAdd("text/event-stream");

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var parser = SseParser.Create(
                stream,
                static (_, data) => JsonSerializer.Deserialize(data, NeonSiftJsonContext.Default.IngestionStatus));

            await foreach (var item in parser.EnumerateAsync(cancellationToken).ConfigureAwait(false))
            {
                if (item.Data is { } status)
                {
                    yield return status;
                }
            }
        }
    }

    private async Task PostAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync(path, content: null, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }
}
