namespace NeonSift.EngineHost;

/// <summary>What one launch of the engine is given.</summary>
/// <param name="Token">This launch's secret (see <see cref="NeonSift.Contracts.EngineToken"/>).</param>
public sealed record EngineLaunch(string Token)
{
    public override string ToString() => "EngineLaunch";
}

/// <summary>Starts the engine. The real one starts a process; tests play one.</summary>
public interface IEngineLauncher
{
    /// <summary>Why the engine cannot be started at all (its file is not there), or null. Checked before every start.</summary>
    string? Problem { get; }

    /// <exception cref="EngineStartException">The engine could not be started.</exception>
    IEngineProcess Start(EngineLaunch launch);
}

/// <summary>One started engine.</summary>
public interface IEngineProcess : IAsyncDisposable
{
    /// <summary>Completes with the address the engine says it is listening on; faults if it exits first.</summary>
    Task<Uri> Listening { get; }

    /// <summary>Completes with the exit code when the engine has gone, however that came about.</summary>
    Task<int> Exited { get; }

    /// <summary>The last thing the engine wrote before it went, for the reason shown to the user; may be empty.</summary>
    string LastWords { get; }

    /// <summary>Asks the engine to finish what it is writing and exit. Returns at once; watch <see cref="Exited"/>.</summary>
    void RequestStop();

    /// <summary>Ends the engine now.</summary>
    void Kill();
}

/// <summary>The engine could not be started.</summary>
public sealed class EngineStartException(string message, Exception? inner = null) : Exception(message, inner);
