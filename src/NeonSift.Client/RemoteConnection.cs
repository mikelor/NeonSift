using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Authentication;
using NeonSift.Contracts;

namespace NeonSift.Client;

/// <summary>Where a device stands with the engine it pairs with.</summary>
public abstract record RemoteState
{
    private RemoteState()
    {
    }

    /// <summary>Nothing has been read from the store yet.</summary>
    public sealed record Starting : RemoteState;

    /// <summary>This device is not paired with any computer.</summary>
    public sealed record Unpaired : RemoteState;

    /// <summary>Paired, and looking for the computer.</summary>
    public sealed record Connecting : RemoteState;

    /// <summary>The computer answered and knows this device.</summary>
    public sealed record Connected(string Host, string DeviceName) : RemoteState;

    /// <summary>
    /// The device's own system has not let the app reach the local network (Android 17 asks
    /// the person, and they said no or have not answered). Nothing was tried.
    /// </summary>
    public sealed record NotAllowed : RemoteState;

    /// <summary>The computer answered that it no longer knows this device: it was removed there.</summary>
    public sealed record Removed : RemoteState;

    /// <summary>The computer did not answer at any of its addresses.</summary>
    /// <param name="CertificateChanged">
    /// Something answered, with a certificate that is not the paired computer's. Either the
    /// computer's certificate was replaced, or it is another machine.
    /// </param>
    public sealed record Unreachable(bool CertificateChanged) : RemoteState;
}

/// <summary>
/// A paired device's connection to its engine, over the engine's network listener
/// (design 6.3). It pairs (a code for a token), remembers the result in the host's store for
/// secrets, finds the computer again at whichever of its addresses answers, and notices when
/// the device has been removed or the computer cannot be reached. Every connection is held
/// to the certificate fingerprint given at pairing (<see cref="ServerPin"/>).
/// </summary>
public sealed class RemoteConnection : IDisposable
{
    /// <summary>The address requests are written to; each is sent to the computer's real address (never to this one).</summary>
    public static readonly Uri Placeholder = new("https://engine.neonsift.invalid/");

    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(8);

    private readonly IConnectionStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _direct;
    private volatile SavedConnection? _saved;
    private volatile string? _pin;
    private volatile string? _host;
    private volatile RemoteState _state = new RemoteState.Starting();
    private readonly Func<CancellationToken, Task<bool>>? _mayUseNetwork;

    /// <param name="store">Where the connection is kept between runs.</param>
    /// <param name="transport">
    /// Makes the handler that reaches the network, given the fingerprint to hold it to.
    /// <see cref="ServerPin.Handler"/> unless a test replaces it.
    /// </param>
    /// <param name="mayUseNetwork">
    /// Asks the device's system whether the app may reach the local network, putting the
    /// question to the person where the system has one. Without it nothing is asked.
    /// </param>
    public RemoteConnection(
        IConnectionStore store,
        Func<Func<string?>, HttpMessageHandler>? transport = null,
        Func<CancellationToken, Task<bool>>? mayUseNetwork = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _mayUseNetwork = mayUseNetwork;
        var handler = (transport ?? ServerPin.Handler)(() => _pin);
        _direct = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        Client = new HttpClient(new Router(this, handler), disposeHandler: false)
        {
            BaseAddress = Placeholder,

            // The event stream stays open for as long as the app does.
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>
    /// The client the app's screens use. Requests go to the paired computer with this
    /// device's token; neither is known to anything that holds only this client.
    /// </summary>
    public HttpClient Client { get; }

    public RemoteState State => _state;

    /// <summary>Raised when <see cref="State"/> or <see cref="Offered"/> changes. May be raised on any thread.</summary>
    public event Action? Changed;

    /// <summary>
    /// Raised with each address that could not be reached and why, for the host's log. The
    /// state says only that the computer did not answer; this is how to find out what did.
    /// </summary>
    public event Action<string, Exception>? AddressFailed;

    /// <summary>A pairing link the app was opened with and the person has not yet answered.</summary>
    public PairingLink? Offered { get; private set; }

    /// <summary>
    /// Whether the library's screens are up: the computer is answering and no pairing link
    /// waits for an answer. Otherwise the person is on a pairing or waiting screen, which
    /// the app draws on its Night ground.
    /// </summary>
    public bool ShowsLibrary => _state is RemoteState.Connected && Offered is null;

    /// <summary>
    /// Takes a link the app was opened with. Nothing is done with it until the person agrees
    /// (<see cref="PairAsync"/>): any app or page can open such a link.
    /// </summary>
    /// <returns>False when the text is not a pairing link.</returns>
    public bool Offer(string? link)
    {
        if (PairingLink.TryParse(link) is not { } parsed)
        {
            return false;
        }

        Offered = parsed;
        Changed?.Invoke();
        return true;
    }

    public void DeclineOffer()
    {
        Offered = null;
        Changed?.Invoke();
    }

    /// <summary>What <see cref="PairAsync"/> answers, and the screen says, when the system has not let the app onto the network.</summary>
    public const string NotAllowedMessage =
        "This phone has not let NeonSift reach devices on your network, so it cannot reach your computer. Allow it when the phone asks, or in the phone's settings for NeonSift under permissions.";

    /// <summary>
    /// Whether the app may reach the local network, asking the person if the system needs
    /// them to say. True where there is nothing to ask.
    /// </summary>
    public Task<bool> MayUseNetworkAsync(CancellationToken cancellationToken = default) =>
        _mayUseNetwork is null ? Task.FromResult(true) : _mayUseNetwork(cancellationToken);

    /// <summary>Reads what was saved, and looks for the computer when there is one. Call once, as the app starts.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _saved = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            _pin = _saved?.CertificateSha256;
            await FindAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Looks for the computer again. Does nothing while connected.</summary>
    public async Task ReconnectAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_state is not (RemoteState.Connected or RemoteState.Starting))
            {
                await FindAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Pairs with the computer a link names: its code for a token of this device's own.
    /// </summary>
    /// <returns>Null when paired; otherwise what went wrong, in words for the person.</returns>
    public async Task<string?> PairAsync(PairingLink link, string? deviceName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (PairingLink.NormalizeFingerprint(link.CertificateSha256) is not { } fingerprint || link.Hosts.Count == 0)
        {
            return "That is not a complete pairing link.";
        }

        if (!await MayUseNetworkAsync(cancellationToken).ConfigureAwait(false))
        {
            return NotAllowedMessage;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var before = _pin;
            _pin = fingerprint;
            var result = await ClaimAsync(link, fingerprint, deviceName, cancellationToken).ConfigureAwait(false);
            if (result is not null)
            {
                _pin = before;
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Forgets the computer: the saved connection and token are deleted from this device.
    /// The computer still lists the device until it is removed there.
    /// </summary>
    public async Task ForgetAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.ClearAsync(cancellationToken).ConfigureAwait(false);
            _saved = null;
            _pin = null;
            _host = null;
            Set(new RemoteState.Unpaired());
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        Client.Dispose();
        _direct.Dispose();
        _gate.Dispose();
    }

    private async Task<string?> ClaimAsync(PairingLink link, string fingerprint, string? deviceName, CancellationToken cancellationToken)
    {
        var differentCertificate = false;
        foreach (var host in link.Hosts)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(s_patience);
            try
            {
                using var response = await _direct.PostAsJsonAsync(
                    new Uri(At(host, link.Port), "api/v1/pairing/claim"),
                    new ClaimPairingRequest(link.Code, deviceName),
                    NeonSiftJsonContext.Default.ClaimPairingRequest,
                    patience.Token).ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    // A wrong guess counts against the code, so it is not tried at another address.
                    return "The computer did not accept that code. A code works once, for five minutes: show a new one on the computer and try again.";
                }

                if (!response.IsSuccessStatusCode)
                {
                    return $"The computer answered with an error ({(int)response.StatusCode}). Try again with a new code.";
                }

                var paired = await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.PairedDevice, patience.Token).ConfigureAwait(false);
                if (paired is not { Token.Length: > 0 })
                {
                    return "The computer's answer could not be read. Try again with a new code.";
                }

                // The address that answered goes first: it is tried first next time.
                var saved = new SavedConnection([host, .. link.Hosts.Where(other => other != host)], link.Port, fingerprint, paired.Token, paired.Name);
                try
                {
                    await _store.SaveAsync(saved, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The device's store for secrets failed in whatever way it fails (each
                    // system has its own). The computer has already listed this device, with
                    // a token that is now held nowhere, so the person is told to remove it.
                    AddressFailed?.Invoke(host, ex);
                    return "The computer paired this phone, but the phone could not save the connection. On the computer, remove this phone under Settings, Devices, then try again with a new code.";
                }

                _saved = saved;
                _host = host;
                Offered = null;
                Set(new RemoteState.Connected(host, saved.DeviceName));
                return null;
            }
            catch (HttpRequestException ex)
            {
                differentCertificate |= IsCertificate(ex);
                AddressFailed?.Invoke(host, ex);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // This address did not answer in time; the next one may.
                AddressFailed?.Invoke(host, ex);
            }
        }

        return differentCertificate
            ? "A computer answered, but it is not the one that showed this code: its certificate is different. Nothing was sent to it. Show a new code on your computer and try again."
            : "The computer did not answer. Check that this phone is on the same network as the computer, and that access from other devices is on there.";
    }

    private async Task FindAsync(CancellationToken cancellationToken)
    {
        if (_saved is not { } saved)
        {
            Set(new RemoteState.Unpaired());
            return;
        }

        if (!await MayUseNetworkAsync(cancellationToken).ConfigureAwait(false))
        {
            Set(new RemoteState.NotAllowed());
            return;
        }

        Set(new RemoteState.Connecting());
        var differentCertificate = false;
        foreach (var host in saved.Hosts)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(s_patience);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(At(host, saved.Port), "api/v1/devices/me"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", saved.Token);
                using var response = await _direct.SendAsync(request, patience.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    Set(new RemoteState.Removed());
                    return;
                }

                if (response.IsSuccessStatusCode)
                {
                    _host = host;
                    Set(new RemoteState.Connected(host, saved.DeviceName));
                    return;
                }
            }
            catch (HttpRequestException ex)
            {
                differentCertificate |= IsCertificate(ex);
                AddressFailed?.Invoke(host, ex);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // This address did not answer in time; the next one may.
                AddressFailed?.Invoke(host, ex);
            }
        }

        Set(new RemoteState.Unreachable(differentCertificate));
    }

    private void Set(RemoteState state)
    {
        _state = state;
        Changed?.Invoke();
    }

    /// <summary>A request the screens made got no answer, or was refused: the state says so, once.</summary>
    private void Lost(SavedConnection during, RemoteState now)
    {
        // Only for the connection the request was made on: a late failure from before a new
        // pairing, or one that arrives after the state has already moved, changes nothing.
        if (ReferenceEquals(_saved, during) && _state is RemoteState.Connected)
        {
            Set(now);
        }
    }

    private static Uri At(string host, int port) => new UriBuilder(Uri.UriSchemeHttps, host, port).Uri;

    private static bool IsCertificate(HttpRequestException exception) => exception.InnerException is AuthenticationException;

    /// <summary>Sends the screens' requests to the computer's real address with the device's token, and watches how they end.</summary>
    private sealed class Router(RemoteConnection owner, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (owner._saved is not { } saved || owner._host is not { } host || request.RequestUri is not { } asked || asked.Host != Placeholder.Host)
            {
                throw new HttpRequestException("This device is not connected to a computer.");
            }

            request.RequestUri = new Uri(At(host, saved.Port), asked.PathAndQuery);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", saved.Token);

            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                owner.AddressFailed?.Invoke(host, ex);
                owner.Lost(saved, new RemoteState.Unreachable(IsCertificate(ex)));
                throw;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Nobody gave this request up, so the connection attempt ran out of time: a
                // computer that is off or has left the network does not refuse, it says
                // nothing. That is not answering, the same as a refusal.
                owner.AddressFailed?.Invoke(host, ex);
                owner.Lost(saved, new RemoteState.Unreachable(CertificateChanged: false));
                throw;
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                owner.Lost(saved, new RemoteState.Removed());
            }

            return response;
        }
    }
}
