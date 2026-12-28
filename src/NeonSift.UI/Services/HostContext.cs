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
public sealed record HostContext(bool IsOnEngineMachine, IHostShell? Shell = null, int? BrowserPort = null)
{
    /// <summary>Used when the host supplies nothing.</summary>
    public static HostContext Unknown { get; } = new(IsOnEngineMachine: false);
}
