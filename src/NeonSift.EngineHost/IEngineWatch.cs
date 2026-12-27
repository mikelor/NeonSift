namespace NeonSift.EngineHost;

/// <summary>What a screen needs to know about the engine behind it, whoever started that engine.</summary>
public interface IEngineWatch
{
    EngineState State { get; }

    /// <summary>Raised on every change of <see cref="State"/>, on whichever thread noticed it.</summary>
    event Action<EngineState>? Changed;

    /// <summary>Starts over after <see cref="EngineState.Failed"/>. Does nothing in any other state.</summary>
    void Retry();

    /// <summary>Where the engine's output is kept, to show when it will not start; null when this host keeps none.</summary>
    string? LogPath { get; }
}

/// <summary>
/// An engine somebody else started and looks after: the Aspire AppHost in development. It is
/// taken to be running; a request that fails says otherwise in the usual way.
/// </summary>
public sealed class ExternalEngine(Uri address, string token) : IEngineWatch
{
    public EngineState State { get; } = new EngineState.Running(new EngineConnection(address, token));

    public event Action<EngineState>? Changed
    {
        add { }
        remove { }
    }

    public void Retry()
    {
    }

    public string? LogPath => null;
}
