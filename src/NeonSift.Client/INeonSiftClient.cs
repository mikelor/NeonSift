using NeonSift.Contracts;

namespace NeonSift.Client;

/// <summary>
/// The only way UI code talks to the engine. Implementations decide whether the engine
/// is on this machine or across the network.
/// </summary>
public interface INeonSiftClient
{
    Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default);
}
