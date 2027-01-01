namespace NeonSift.UI.Services;

/// <summary>
/// What the host knows about where this screen is being shown. Supplied by the host as a
/// cascading value; when it is absent the cautious answer is assumed.
/// </summary>
/// <param name="IsOnEngineMachine">
/// True when the person is at the machine the engine runs on. Folders are named by a path on
/// that machine, so only then can one be added.
/// </param>
/// <param name="Shell">
/// What the host can do on the person's desktop, when it is an app there and not a browser;
/// null in a browser.
/// </param>
/// <param name="BrowserPort">
/// The port a browser on another device opens to reach the library, when this host serves
/// such browsers and access from other devices is on; otherwise null.
/// </param>
/// <param name="App">
/// The app these screens are in, when it is an app installed on a paired device and so has a
/// version of its own that can differ from the computer's; otherwise null.
/// </param>
public sealed record HostContext(bool IsOnEngineMachine, IHostShell? Shell = null, int? BrowserPort = null, PairedApp? App = null)
{
    /// <summary>Used when the host supplies nothing.</summary>
    public static HostContext Unknown { get; } = new(IsOnEngineMachine: false);
}

/// <summary>An app installed on a paired device.</summary>
/// <param name="Version">The app's own version.</param>
/// <param name="Choices">Where the app keeps what the person chose about being told of versions.</param>
public sealed record PairedApp(string Version, NeonSift.Presentation.IUpdateStore Choices);
