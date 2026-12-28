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

    /// <summary>Whether the session is a paired device, not the owner.</summary>
    public bool IsDevice { get; private set; }

    /// <summary>
    /// Raised once, when the engine has refused this device's token: the device was removed
    /// while its page was open. The page is then sent to start again, which ends at pairing.
    /// Raised on whatever thread the refused call finished on.
    /// </summary>
    public event Action? DeviceRefused;

    /// <summary>Whether the engine has refused this device's token.</summary>
    public bool WasRefused => Volatile.Read(ref _refused) != 0;

    private int _refused;

    public void BecomeOwner(string? launchToken) => (IsKnown, IsDevice, Token) = (true, false, launchToken);

    public void BecomeDevice(string deviceToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceToken);
        (IsKnown, IsDevice, Token) = (true, true, deviceToken);
    }

    internal void NoteRefused()
    {
        if (IsDevice && Interlocked.Exchange(ref _refused, 1) == 0)
        {
            DeviceRefused?.Invoke();
        }
    }
}

/// <summary>Puts the session's token on each call to the engine, and stops the calls of a session that is nobody.</summary>
internal sealed class IdentityHandler(EngineIdentity identity) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!identity.IsKnown)
        {
            // Never sent: an engine started by hand with no token would answer it as the owner.
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { RequestMessage = request };
        }

        if (identity.Token is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Only a removed device's token is answered so. The screen that asked still gets
            // its answer; the session is told, and leaves for the pairing page.
            identity.NoteRefused();
        }

        return response;
    }
}
