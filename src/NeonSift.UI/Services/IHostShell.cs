namespace NeonSift.UI.Services;

/// <summary>
/// The few things an app on the person's desktop can do that a page in a browser cannot.
/// The screens ask for them through this and know nothing of Windows or MAUI; in a browser
/// there is none, and the screens behave as they always have.
/// </summary>
public interface IHostShell
{
    /// <summary>Lets the person choose a folder. Null when they close the dialog without choosing.</summary>
    Task<string?> PickFolderAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens the folder that holds <paramref name="path"/> in the file manager, with the file
    /// selected. Returns null when it did, otherwise why not, in words for a person.
    /// </summary>
    Task<string?> RevealAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether access from other devices is switched on in this app, or null when this app
    /// has no such switch (it did not start the engine, so it is not its to restart).
    /// <para>
    /// The switch is here and not in the engine's API on purpose: it is something only the
    /// person at the machine does, and nothing a page or a paired device can reach.
    /// </para>
    /// </summary>
    bool? LanAccess => null;

    /// <summary>
    /// Switches access from other devices on or off and starts the engine again with the
    /// choice. Returns null when done, otherwise why not, in words for a person.
    /// </summary>
    Task<string?> SetLanAccessAsync(bool on, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>("This app cannot change that.");

    /// <summary>
    /// Whether this app started the engine and so can start it again. The engine chooses
    /// what it runs the model on when it starts, so setting the NPU up ends with this.
    /// </summary>
    bool CanRestartEngine => false;

    /// <summary>
    /// Starts the engine again; it is given time to finish its writes first. Returns null
    /// when asked, otherwise why not, in words for a person.
    /// </summary>
    Task<string?> RestartEngineAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>("This app did not start the engine, so it cannot start it again.");
}
