using System.Net.Http.Headers;

namespace NeonSift.EngineHost;

/// <summary>
/// Sends each request to wherever the engine is now, with its current token. The engine's
/// address and token change every time it is started, so nothing above this holds either:
/// the client is given a placeholder address and this replaces it. A request made while the
/// engine is starting or restarting waits for it, up to <paramref name="patience"/>.
/// </summary>
public sealed class EngineConnectionHandler(EngineSupervisor supervisor, TimeSpan patience) : DelegatingHandler
{
    /// <summary>The address to give an <see cref="HttpClient"/> that uses this handler. It is never contacted.</summary>
    public static Uri Placeholder { get; } = new("http://engine.invalid/");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        EngineConnection connection;
        try
        {
            connection = await supervisor.ConnectionAsync(patience, cancellationToken).ConfigureAwait(false);
        }
        catch (EngineUnavailableException ex)
        {
            // What the client and the screens already treat as "the engine is not answering".
            throw new HttpRequestException(ex.Message, ex);
        }

        if (request.RequestUri is not { } asked || asked.Host != Placeholder.Host)
        {
            // The token goes to the engine and nowhere else.
            throw new InvalidOperationException("This client only talks to the engine.");
        }

        request.RequestUri = new Uri(connection.Address, asked.PathAndQuery);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Token);
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
