namespace NeonSift.Maui.Services;

/// <summary>
/// The app's one HTTP client for the engine. Everything that talks to the engine shares it,
/// so the address and token are added in one place (the handler it was built with) and are
/// held by nothing else.
/// </summary>
internal sealed class EngineHttp(HttpClient client) : IDisposable
{
    public HttpClient Client { get; } = client;

    public void Dispose() => Client.Dispose();
}
