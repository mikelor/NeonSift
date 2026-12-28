using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Microsoft.Extensions.Hosting;

/// <summary>
/// The certificate NeonSift's LAN listeners present. Self-signed, because nothing on a home
/// network can vouch for a machine there: what stands in for a certificate authority is the
/// person comparing its fingerprint at pairing, or a client pinning it then. It is made the
/// first time LAN access is turned on and kept, so the fingerprint a device was shown
/// stays the same.
/// </summary>
public static class LanCertificate
{
    private const string FileName = "lan-certificate.pfx";

    /// <summary>Loads the certificate from <paramref name="directory"/>, making it there first if there is none.</summary>
    /// <remarks>
    /// The file holds the private key and is kept in the data folder, under the person's own
    /// profile, with the rest of what is theirs. It is not encrypted beyond that: whoever
    /// can read the folder can read the catalog too.
    /// </remarks>
    public static X509Certificate2 GetOrCreate(string directory) => GetOrCreate(directory, out _);

    /// <param name="directory">The data folder.</param>
    /// <param name="replaced">
    /// Why a certificate that was there was not used, for the host to log: the fingerprint a
    /// person compared has changed, and that must not happen without a word. Null when the
    /// kept one was used or there was none yet.
    /// </param>
    public static X509Certificate2 GetOrCreate(string directory, out string? replaced)
    {
        // The engine and the web host start together and both come here. One at a time:
        // the second finds what the first made, and the two present the same certificate.
        Directory.CreateDirectory(directory);
        using (Alone(directory))
        {
            return GetOrCreateAlone(directory, out replaced);
        }
    }

    /// <summary>
    /// Holds the data folder's certificate for this process until disposed: a file no one
    /// else can open while it is open, gone when it is closed or the process dies.
    /// </summary>
    /// <exception cref="IOException">Another process held it for half a minute.</exception>
    private static FileStream Alone(string directory)
    {
        var path = Path.Combine(directory, FileName + ".lock");
        var giveUp = Environment.TickCount64 + 30_000;
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Environment.TickCount64 < giveUp)
            {
                // Held by the other host, or just being deleted by it. Making a key takes milliseconds.
                Thread.Sleep(25);
            }
        }
    }

    private static X509Certificate2 GetOrCreateAlone(string directory, out string? replaced)
    {
        replaced = null;
        var path = Path.Combine(directory, FileName);
        if (File.Exists(path))
        {
            try
            {
                var kept = X509CertificateLoader.LoadPkcs12FromFile(path, password: null);
                if (kept.HasPrivateKey && kept.NotAfter > DateTime.Now.AddDays(30))
                {
                    return kept;
                }

                replaced = kept.HasPrivateKey
                    ? string.Create(CultureInfo.InvariantCulture, $"the one kept in the data folder runs out on {kept.NotAfter:yyyy-MM-dd}")
                    : "the one kept in the data folder has no private key";
                kept.Dispose();
            }
            catch (CryptographicException)
            {
                // Damaged. A new one is made below; devices that pinned the old one pair again.
                replaced = "the one kept in the data folder could not be read";
            }
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=NeonSift on this network", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));   // server authentication
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Environment.MachineName);
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());

        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        var pfx = made.Export(X509ContentType.Pkcs12);

        // Written whole or not at all, so a crash cannot leave half a key that then fails every start.
        var temporary = path + ".new";
        File.WriteAllBytes(temporary, pfx);
        File.Move(temporary, path, overwrite: true);
        return X509CertificateLoader.LoadPkcs12(pfx, password: null);
    }

    /// <summary>SHA-256 of the certificate, as pairs of hex digits with colons: what a person compares.</summary>
    public static string Fingerprint(X509Certificate2 certificate) =>
        string.Join(':', Convert.ToHexString(SHA256.HashData(certificate.RawData)).Chunk(2).Select(pair => new string(pair)));

    /// <summary>The loopback addresses a host was told to listen on, restated when a LAN listener is added beside them.</summary>
    /// <exception cref="InvalidOperationException">An address is not loopback: the LAN listener is the only one allowed off this machine.</exception>
    public static IReadOnlyList<Uri> LoopbackUrls(string? configured, string fallback)
    {
        var urls = new List<Uri>();
        foreach (var text in (string.IsNullOrWhiteSpace(configured) ? fallback : configured).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || !url.IsLoopback)
            {
                throw new InvalidOperationException(
                    $"\"{text}\" is not a loopback address. With LAN access on, NeonSift listens on loopback and on its own LAN listener and nowhere else.");
            }

            urls.Add(url);
        }

        return urls;
    }
}
