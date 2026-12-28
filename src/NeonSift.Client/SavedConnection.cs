using System.Text.Json;
using System.Text.Json.Serialization;
using NeonSift.Contracts;

namespace NeonSift.Client;

/// <summary>
/// What a paired device keeps so that it can reach its engine again: where it is, which
/// certificate it presents, and the device's own token. The token is a secret; where this
/// is kept is the host's business (<see cref="IConnectionStore"/>) and must be storage meant
/// for secrets.
/// </summary>
/// <param name="Hosts">The engine machine's addresses, the one that last answered first.</param>
/// <param name="Port">The engine's network port.</param>
/// <param name="CertificateSha256">The fingerprint the engine's certificate must have (<see cref="ServerPin"/>).</param>
/// <param name="Token">This device's token.</param>
/// <param name="DeviceName">The name the engine lists this device under.</param>
public sealed record SavedConnection(IReadOnlyList<string> Hosts, int Port, string CertificateSha256, string Token, string DeviceName)
{
    /// <summary>The token is left out, so a logged or printed value does not carry it.</summary>
    public override string ToString() => $"SavedConnection {{ Hosts = {string.Join(",", Hosts)}, Port = {Port}, DeviceName = {DeviceName} }}";

    /// <summary>The text an <see cref="IConnectionStore"/> keeps.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, SavedConnectionJson.Default.SavedConnection);

    /// <summary>
    /// Reads what <see cref="ToJson"/> wrote. Anything missing or out of shape gives null:
    /// the device is then simply not paired, which pairing again puts right.
    /// </summary>
    public static SavedConnection? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        SavedConnection? saved;
        try
        {
            saved = JsonSerializer.Deserialize(json, SavedConnectionJson.Default.SavedConnection);
        }
        catch (JsonException)
        {
            return null;
        }

        return saved is { Hosts.Count: > 0, Port: > 0 and <= 65535, Token.Length: > 0, DeviceName: not null }
            && saved.Hosts.All(PairingLink.IsAddress)
            && PairingLink.NormalizeFingerprint(saved.CertificateSha256) is { } fingerprint
            ? saved with { CertificateSha256 = fingerprint }
            : null;
    }
}

/// <summary>Where a device keeps its <see cref="SavedConnection"/>. On a phone, the platform's store for secrets.</summary>
public interface IConnectionStore
{
    /// <summary>What was saved, or null when the device is not paired.</summary>
    Task<SavedConnection?> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(SavedConnection connection, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

[JsonSerializable(typeof(SavedConnection))]
internal sealed partial class SavedConnectionJson : JsonSerializerContext;
