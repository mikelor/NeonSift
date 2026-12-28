namespace NeonSift.Contracts;

/// <summary>A short code that lets one device pair. Shown on the engine's machine, typed or scanned on the device.</summary>
/// <param name="Code">Six digits.</param>
/// <param name="ExpiresUtc">After this the code is refused.</param>
public sealed record PairingCode(string Code, DateTimeOffset ExpiresUtc);

/// <summary>A device asking to be paired.</summary>
/// <param name="Code">The code shown on the engine's machine.</param>
/// <param name="DeviceName">What to call the device in the list of devices; the engine tidies and shortens it.</param>
public sealed record ClaimPairingRequest(string Code, string? DeviceName);

/// <summary>The answer to a successful pairing. The only time the token is ever sent.</summary>
/// <param name="DeviceId">Identifier used to remove the device.</param>
/// <param name="Name">The name the engine kept.</param>
/// <param name="Token">The device's bearer token. The engine keeps a hash of it only.</param>
public sealed record PairedDevice(long DeviceId, string Name, string Token)
{
    /// <summary>The token is left out, so a logged or printed value does not carry it.</summary>
    public override string ToString() => $"PairedDevice {{ DeviceId = {DeviceId}, Name = {Name} }}";
}

/// <summary>A paired device, as listed.</summary>
/// <param name="DeviceId">Identifier used to remove the device.</param>
/// <param name="Name">The name given at pairing.</param>
/// <param name="PairedUtc">When it was paired.</param>
/// <param name="LastSeenUtc">When it last asked for anything; null if it never has. Kept to the minute.</param>
public sealed record DeviceInfo(long DeviceId, string Name, DateTimeOffset PairedUtc, DateTimeOffset? LastSeenUtc);

/// <summary>Whether the engine can be reached from other devices, and how.</summary>
/// <param name="Enabled">True when the engine was started with LAN access on. Off unless the person turned it on.</param>
/// <param name="Port">The port of the engine's LAN listener (HTTPS), when it is on.</param>
/// <param name="Addresses">This machine's addresses on its local networks, for showing to the person.</param>
/// <param name="CertificateFingerprint">SHA-256 of the engine's self-signed certificate, to compare or pin at pairing.</param>
public sealed record LanStatus(bool Enabled, int? Port, IReadOnlyList<string> Addresses, string? CertificateFingerprint);
