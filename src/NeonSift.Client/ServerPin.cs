using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using NeonSift.Contracts;

namespace NeonSift.Client;

/// <summary>
/// How a device knows the engine it talks to over the network is the one it paired with.
/// The engine's certificate is made on its own machine and signed by nobody, so there is no
/// authority to ask: the device is given the certificate's SHA-256 fingerprint at pairing
/// (in the QR, or read aloud by the person) and accepts that certificate and no other.
/// Names and dates on the certificate are not looked at; the fingerprint is the identity.
/// </summary>
public static class ServerPin
{
    /// <summary>The fingerprint of <paramref name="certificate"/>: SHA-256 of the whole certificate, as 64 upper-case hex digits.</summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(8);

    public static string Of(X509Certificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
    }

    /// <summary>True only when there is a certificate, a well-formed expected fingerprint, and they are the same.</summary>
    public static bool Matches(X509Certificate? certificate, string? expected) =>
        certificate is not null
        && PairingLink.NormalizeFingerprint(expected) is { } wanted
        && string.Equals(Of(certificate), wanted, StringComparison.Ordinal);

    /// <summary>
    /// A handler that completes a connection only with the certificate <paramref name="pin"/>
    /// names at that moment. With no pin there is no connection at all.
    /// </summary>
    public static SocketsHttpHandler Handler(Func<string?> pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        return new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),

            // A connection is checked when it is made, so one made under an earlier pin can
            // be reused for up to two minutes after the pin changes.
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) => Matches(certificate, pin()),
            },
        };
    }

    /// <summary>
    /// The fingerprint of whatever answers at an address, for the person to compare with the
    /// one their computer shows. The connection is given up as soon as the certificate has
    /// been seen: nothing is sent over it. Null when nothing answered with a certificate.
    /// </summary>
    public static async Task<string?> ReadAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        // Something that accepts the connection and then says nothing must not keep the
        // person waiting: the same patience as a paired connection has.
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(s_patience);
        string? seen = null;
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, patience.Token).ConfigureAwait(false);
            using var tls = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, certificate, _, _) =>
            {
                seen = certificate is null ? null : Of(certificate);
                return false;
            });
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, patience.Token).ConfigureAwait(false);
        }
        catch (AuthenticationException)
        {
            // Expected: the certificate was refused on purpose, after it was read.
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // It did not answer in time, which is the same answer as nothing being there.
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            // Nothing there, or not TLS: there is no fingerprint to show, which is the answer.
        }

        return seen;
    }
}
