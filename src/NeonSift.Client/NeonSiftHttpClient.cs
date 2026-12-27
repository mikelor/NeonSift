using System.Net.Http.Json;
using NeonSift.Contracts;

namespace NeonSift.Client;

/// <summary>Talks to the engine's HTTP API. The <see cref="HttpClient"/> supplies the base address.</summary>
public sealed class NeonSiftHttpClient(HttpClient http) : INeonSiftClient
{
    public async Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync("api/v1/system", NeonSiftJsonContext.Default.SystemInfo, cancellationToken)
            .ConfigureAwait(false)
        ?? throw new InvalidOperationException("The engine returned an empty system description.");
}
