namespace NeonSift.EngineHost;

/// <summary>Where a running engine is and what it answers to. Held by the host only; never shown, logged or sent to a page.</summary>
public sealed record EngineConnection(Uri Address, string Token)
{
    // A record prints its members; this one must not.
    public override string ToString() => $"EngineConnection {{ Address = {Address} }}";
}

/// <summary>What the supervised engine is doing, for the screen that waits on it.</summary>
public abstract record EngineState
{
    private EngineState()
    {
    }

    /// <summary>Nothing has been started yet, or the supervisor has been closed.</summary>
    public sealed record Stopped : EngineState;

    /// <summary>The engine process has been started and is not answering yet.</summary>
    /// <param name="Attempt">1 for the first start; higher after the engine stopped and is being started again.</param>
    public sealed record Starting(int Attempt) : EngineState;

    /// <summary>The engine is answering.</summary>
    public sealed record Running(EngineConnection Connection) : EngineState;

    /// <summary>The engine stopped or would not start, and another start follows after a pause.</summary>
    /// <param name="Reason">What happened, in words for a person.</param>
    /// <param name="RetryIn">How long until the next start.</param>
    public sealed record Waiting(string Reason, TimeSpan RetryIn) : EngineState;

    /// <summary>The supervisor has given up. <see cref="EngineSupervisor.Retry"/> starts over.</summary>
    /// <param name="Reason">What happened, in words for a person.</param>
    public sealed record Failed(string Reason) : EngineState;
}
