using System.Globalization;
using System.Net;

namespace NeonSift.Contracts;

/// <summary>
/// What the QR code for the NeonSift app holds: where the engine answers on the network,
/// the pairing code, and the fingerprint of the certificate it will present, so the app
/// can refuse anything else from the first connection on (design 6.3).
/// </summary>
/// <param name="Hosts">The engine machine's addresses, the likeliest first. At least one.</param>
/// <param name="Port">The engine's LAN port.</param>
/// <param name="Code">The pairing code, digits only.</param>
/// <param name="CertificateSha256">SHA-256 of the engine's LAN certificate, 64 hex digits, upper case.</param>
public sealed record PairingLink(IReadOnlyList<string> Hosts, int Port, string Code, string CertificateSha256)
{
    public const string Scheme = "neonsift";
    private const string PairHost = "pair";
    private const string CodeKey = "code";

    /// <summary>Hides the code, which is a secret for as long as it lasts.</summary>
    public override string ToString() => $"PairingLink({string.Join(',', Hosts)}:{Port})";

    /// <summary>
    /// As a link a phone's camera offers to open in the app. The code goes after the
    /// <c>#</c>, as in the browser's link: the part of a link least often kept or passed on
    /// by whatever reads it.
    /// </summary>
    public string ToUriString() => string.Create(
        CultureInfo.InvariantCulture,
        $"{Scheme}://{PairHost}?host={string.Join(',', Hosts)}&port={Port}&cert={CertificateSha256}#{CodeKey}={Code}");

    /// <summary>
    /// A fingerprint as the Devices screen shows it (pairs of hex digits with colons), or as
    /// a browser shows one, made into the form compared here. Null when it is not one.
    /// </summary>
    public static string? NormalizeFingerprint(string? shown)
    {
        if (shown is null)
        {
            return null;
        }

        Span<char> hex = stackalloc char[64];
        var length = 0;
        foreach (var c in shown)
        {
            if (c is ':' or ' ' or '-')
            {
                continue;
            }

            if (!char.IsAsciiHexDigit(c) || length == hex.Length)
            {
                return null;
            }

            hex[length++] = char.ToUpperInvariant(c);
        }

        return length == hex.Length ? new string(hex) : null;
    }

    /// <summary>
    /// Reads a link someone scanned. Everything in it came from outside, so everything is
    /// checked: addresses must be literal IP addresses (a name could be made to mean
    /// another machine), and nothing unexpected is tolerated.
    /// </summary>
    public static PairingLink? TryParse(string? text)
    {
        if (text is null || text.Length > 512
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, PairHost, StringComparison.OrdinalIgnoreCase)
            || uri.Query.Length < 2
            || !uri.Fragment.StartsWith($"#{CodeKey}=", StringComparison.Ordinal))
        {
            return null;
        }

        var code = uri.Fragment[(CodeKey.Length + 2)..];
        string? hosts = null, port = null, cert = null;
        foreach (var pair in uri.Query[1..].Split('&'))
        {
            var at = pair.IndexOf('=', StringComparison.Ordinal);
            if (at <= 0)
            {
                return null;
            }

            var value = Uri.UnescapeDataString(pair[(at + 1)..]);
            switch (pair[..at])
            {
                case "host" when hosts is null: hosts = value; break;
                case "port" when port is null: port = value; break;
                case "cert" when cert is null: cert = value; break;
                default: return null;
            }
        }

        if (hosts is null
            || !int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 1 or > 65535
            || code.Length is < 4 or > 12 || !code.All(char.IsAsciiDigit)
            || NormalizeFingerprint(cert) is not { } fingerprint)
        {
            return null;
        }

        var addresses = hosts.Split(',');
        if (addresses.Length is 0 or > 8 || !addresses.All(IsAddress))
        {
            return null;
        }

        return new PairingLink(addresses, number, code, fingerprint);
    }

    /// <summary>Whether text is a plain IPv4 or IPv6 address, as the engine lists its own.</summary>
    public static bool IsAddress(string text) =>
        text.Length is > 0 and <= 45 && IPAddress.TryParse(text, out var address) && address.ToString() == text;
}
