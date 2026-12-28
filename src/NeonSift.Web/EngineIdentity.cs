using System.Net;
using System.Net.Http.Headers;

namespace NeonSift.Web;

/// <summary>
/// Who this screen session is to the engine. A browser on the engine's machine is the
/// owner and its calls carry this launch's token. A paired browser elsewhere is a device
/// and its calls carry that device's own token, so what it may do, and whether it still
/// may, is decided by the engine and nowhere else. Until one or the other is known the
/// session is nobody, and nobody's calls are not sent at all.
/// </summary>
public sealed class EngineIdentity
{
    /// <summary>The token to send; null when the session is nobody, or the owner of an engine started without a token.</summary>
    public string? Token { get; private set; }

    public bool IsKnown { get; private set; }

    public void BecomeOwner(string? launchToken) => (IsKnown, Token) = (true, launchToken);

    public void BecomeDevice(string deviceToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceToken);
        (IsKnown, Token) = (true, deviceToken);
    }
}

/// <summary>Puts the session's token on each call to the engine, and stops the calls of a session that is nobody.</summary>
internal sealed class IdentityHandler(EngineIdentity identity) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!identity.IsKnown)
        {
            // Never sent: an engine started by hand with no token would answer it as the owner.
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { RequestMessage = request });
        }

        if (identity.Token is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
