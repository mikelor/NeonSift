using System.Globalization;
using NeonSift.Contracts;
using Net.Codecrete.QrCodeGenerator;

namespace NeonSift.Presentation;

/// <summary>A dark stretch in one row of a QR code: where it starts and how many squares long it is.</summary>
public readonly record struct QrRun(int X, int Y, int Length);

/// <summary>The words and the picture a Devices screen shows; kept apart from any screen so they can be tested.</summary>
public static class PairingText
{
    /// <summary>"123456" as "123 456": easier to read across a room and to type.</summary>
    public static string Spaced(string code) =>
        code.Length == 6 ? string.Concat(code.AsSpan(0, 3), " ", code.AsSpan(3)) : code;

    /// <summary>How long a code is still good for, in words. Empty once it has run out.</summary>
    public static string TimeLeft(TimeSpan left) => left switch
    {
        { Ticks: <= 0 } => string.Empty,
        { TotalSeconds: <= 1 } => "1 second",
        { TotalSeconds: < 60 } => $"{Math.Ceiling(left.TotalSeconds):0} seconds",
        _ => $"{left.Minutes} min {left.Seconds:00} s",
    };

    /// <summary>Where a browser on another device goes: https, the address, the port.</summary>
    public static string BrowserAddress(string address, int port)
    {
        var host = address.Contains(':', StringComparison.Ordinal) ? $"[{address}]" : address;
        return string.Create(CultureInfo.InvariantCulture, $"https://{host}:{port}/");
    }

    /// <summary>
    /// What the QR code holds. The code rides after the #, which a browser keeps to itself:
    /// it is not sent to the web host in the request, and so is in no log.
    /// </summary>
    public static string PairingLink(string address, int port, string code) => $"{BrowserAddress(address, port)}pair#{code}";

    /// <summary>
    /// What the QR code for the NeonSift app holds; null when the engine has not said enough
    /// to make one (no address, no certificate).
    /// </summary>
    public static string? AppLink(LanStatus lan, string code) =>
        lan is { Port: { } port, Addresses.Count: > 0 } && Contracts.PairingLink.NormalizeFingerprint(lan.CertificateFingerprint) is { } fingerprint
            ? new Contracts.PairingLink(lan.Addresses, port, code, fingerprint).ToUriString()
            : null;

    /// <summary>A fingerprint as the Devices screen on the computer shows it: pairs of hex digits with colons.</summary>
    public static string Fingerprint(string hex) => string.Join(':', hex.Chunk(2).Select(pair => new string(pair)));

    /// <summary>When a device was last heard from, as a person would say it.</summary>
    public static string LastSeen(DateTimeOffset? seen, DateTimeOffset now)
    {
        if (seen is not { } when)
        {
            return "not used yet";
        }

        var ago = now - when;
        return ago switch
        {
            { TotalMinutes: < 2 } => "in use now",
            { TotalMinutes: < 60 } => $"last used {ago.TotalMinutes:0} minutes ago",
            { TotalHours: < 2 } => "last used an hour ago",
            { TotalHours: < 24 } => $"last used {ago.TotalHours:0} hours ago",
            _ => $"last used {when.ToLocalTime():d MMM yyyy}",
        };
    }

    /// <summary>
    /// A QR code as the dark stretches of each row, for a screen that draws rectangles, and
    /// the side of the square they are drawn in, quiet border included.
    /// </summary>
    public static (IReadOnlyList<QrRun> Runs, int Side) QrRuns(string text)
    {
        const int Border = 3;
        var code = QrCode.EncodeText(text, QrCode.Ecc.Medium);
        var runs = new List<QrRun>();
        for (var y = 0; y < code.Size; y++)
        {
            for (var x = 0; x < code.Size; x++)
            {
                if (!code.GetModule(x, y))
                {
                    continue;
                }

                var from = x;
                while (x + 1 < code.Size && code.GetModule(x + 1, y))
                {
                    x++;
                }

                runs.Add(new QrRun(from + Border, y + Border, x - from + 1));
            }
        }

        return (runs, code.Size + (2 * Border));
    }

    /// <summary>A QR code as one SVG path and the side of the square it is drawn in, quiet border included.</summary>
    public static (string Path, int Side) Qr(string text)
    {
        const int Border = 3;
        var code = QrCode.EncodeText(text, QrCode.Ecc.Medium);
        return (code.ToGraphicsPath(Border), code.Size + (2 * Border));
    }
}
