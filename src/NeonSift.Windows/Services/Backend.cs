using Microsoft.Extensions.Logging;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.EngineHost;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp.Services;

/// <summary>
/// Everything behind the window: the engine, the way to call it, the live view of the
/// library and the drive notices. Made once as the app starts and closed once as it ends.
/// </summary>
internal sealed partial class Backend
{
    /// <summary>How long a screen's request waits for an engine that is starting or being restarted.</summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long any one part is given as the app closes. More than the ten seconds the
    /// supervisor gives the engine to finish its writes before ending it.
    /// </summary>
    private static readonly TimeSpan s_closing = TimeSpan.FromSeconds(15);

    private readonly CancellationTokenSource _closing = new();
    private readonly RollingLog _appLog = new(Path.Combine(AppPaths.DataDirectory, "logs", "app.log"));
    private readonly RollingLog _engineLog = new(Path.Combine(AppPaths.DataDirectory, "logs", "engine.log"));
    private readonly ILogger _logger;
    private readonly EngineSupervisor? _supervisor;
    private readonly DriveNotifier _drives;
    private readonly HostSettings? _settings;

    // For the one request the app makes of anybody but its own engine (design 6.5). No cookie
    // is kept or sent back, so that a second look in one run carries nothing from the first.
    private readonly HttpClient _updatesHttp = new(new SocketsHttpHandler
    {
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        MaxAutomaticRedirections = 5,
    });

    private Task<UpdateFinding?>? _lookNow;     // the look the person asked for, while it is under way and until it is said
    private Task<UpdateFinding?>? _lookSaid;

    private Backend()
    {
        _logger = new FileLogger<Backend>(_appLog);

        HttpClient http;
        if (Environment.GetEnvironmentVariable("services__engine__http__0") is { Length: > 0 } address)
        {
            // Under the Aspire AppHost in development, which has started an engine and hands
            // over its address and token.
            var token = Environment.GetEnvironmentVariable("Engine__Token") ?? "";
            Engine = new ExternalEngine(new Uri(address), token);
            http = new HttpClient { BaseAddress = new Uri(address) };
            EngineToken.Apply(http, token);
        }
        else
        {
            // The app's own: on a port and with a token nobody else knows.
            var settings = _settings = new HostSettings(AppPaths.DataDirectory);
            _supervisor = new EngineSupervisor(
                new EngineProcessLauncher(AppPaths.EnginePath, AppPaths.DataDirectory, _engineLog, AppPaths.DevelopmentSettings, settingsNow: settings.ForEngine),
                new EngineHealth(new HttpClient()).IsHealthyAsync,
                TimeProvider.System,
                new FileLogger<EngineSupervisor>(_appLog),
                logPath: _engineLog.Path);
            Engine = _supervisor;
            HttpMessageHandler sockets = new SocketsHttpHandler();
#if DEBUG
            sockets = DebugHooks.Failing(sockets);
#endif
            http = new HttpClient(new EngineConnectionHandler(_supervisor, s_patience) { InnerHandler = sockets })
            {
                BaseAddress = EngineConnectionHandler.Placeholder,

                // The event stream stays open for as long as the window does.
                Timeout = Timeout.InfiniteTimeSpan,
            };
        }

        Client = new NeonSiftHttpClient(http);
        Pictures = new Pictures(new EnginePictures(http, Client));
        Library = new LibraryWatcher(Client, TimeProvider.System, new FileLogger<LibraryWatcher>(_appLog));
        _drives = new DriveNotifier(Client, TimeProvider.System, new FileLogger<DriveNotifier>(_appLog));

        // The app's own request, never the engine's, and made only once the person has said it may be.
        Updates = new UpdateChecker(
            LicenseInventory.Version,
            new UpdateSettingsFile(AppPaths.DataDirectory),
            token => UpdateFeed.FetchAsync(_updatesHttp, token),
            TimeProvider.System,
            new FileLogger<UpdateChecker>(_appLog));
    }

    /// <summary>Looking for a newer NeonSift: the person's choices about it, and the look itself.</summary>
    public UpdateChecker Updates { get; }

    /// <summary>
    /// The look the app makes by itself. Off the window's thread: the first request of a
    /// process works out the system's proxy before it waits for anything.
    /// </summary>
    public Task<UpdateFinding> LookByItselfAsync() => Task.Run(() => Updates.LookAsync(asked: false, Closing));

    /// <summary>
    /// "Look now". Kept here and not in the screen that asked: the About screen is made anew
    /// when the engine starts again, and the answer is owed to whichever one is there when it
    /// comes. A second press while a look is under way joins it. Never throws; null when the
    /// window is closing. Called on the window's thread only.
    /// </summary>
    public Task<UpdateFinding?> LookNowAsync() =>
        _lookNow is { IsCompleted: false } ? _lookNow : _lookNow = Task.Run(LookWhenAskedAsync);

    /// <summary>The asked-for look that is under way, or that ended and has not been said yet; null when there is none.</summary>
    public Task<UpdateFinding?>? LookOwed => ReferenceEquals(_lookNow, _lookSaid) ? null : _lookNow;

    /// <summary>Whether this screen is the one to say what the look found: true once for each look.</summary>
    public bool TakeAnswer(Task<UpdateFinding?> look)
    {
        if (ReferenceEquals(look, _lookSaid) || !ReferenceEquals(look, _lookNow))
        {
            return false;
        }

        _lookSaid = look;
        return true;
    }

    private async Task<UpdateFinding?> LookWhenAskedAsync()
    {
        try
        {
            return await Updates.LookAsync(asked: true, Closing).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
#pragma warning disable CA1031 // The screens wait on this: whatever went wrong is in the log, and they say that it could not look.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogTrouble("Looking for a newer version failed", ex);
            return new UpdateFinding.CouldNotLook();
        }
    }

    public IEngineWatch Engine { get; }

    public INeonSiftClient Client { get; }

    public Pictures Pictures { get; }

    public LibraryWatcher Library { get; }

    /// <summary>Canceled as the window closes: nothing is loaded, or tried again, after that.</summary>
    public CancellationToken Closing => _closing.Token;

    public static Backend Start()
    {
        var backend = new Backend();
        backend._supervisor?.Start();
        backend._drives.Start();

        // Off the window's thread: a few hundred megabytes of small files take a moment.
        _ = Task.Run(backend.RemoveOldProfile);
        return backend;
    }

    // What the web view of v0.1 left in the data folder, removed once (design 11.14).
    private void RemoveOldProfile()
    {
        try
        {
            if (OldWebViewProfile.Remove(AppPaths.DataDirectory))
            {
                LogOldProfileRemoved(Path.Combine(AppPaths.DataDirectory, OldWebViewProfile.FolderName));
            }
        }
#pragma warning disable CA1031 // Housekeeping that must never end the app: whatever went wrong is in the log, and the next start tries again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Note("The folder the earlier NeonSift's web view left could not be removed", ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed the web view profile an earlier NeonSift left: {Folder}")]
    private partial void LogOldProfileRemoved(string folder);

    /// <summary>Whether this app started the engine, and so can start it again. An engine the AppHost started is the AppHost's.</summary>
    public bool CanRestartEngine => _supervisor is not null;

    /// <summary>Starts the engine again, for a screen that set up something the engine reads only as it starts. Says why not when it cannot.</summary>
    public string? RestartEngine()
    {
        if (_supervisor is null)
        {
            return "NeonSift was started by another program here, and that program starts the engine.";
        }

        _supervisor.Restart();
        return null;
    }

    /// <summary>
    /// Whether access from other devices is on, as the app last set it; null where this app
    /// did not start the engine and so does not decide it.
    /// </summary>
    public bool? LanAccess => _supervisor is not null ? _settings?.LanAccess : null;

    /// <summary>
    /// Turns access from other devices on or off. The app's own switch, written to its settings
    /// and read by the engine as it starts: never a call to the engine. Says why not when it cannot.
    /// </summary>
    public string? SetLanAccess(bool on)
    {
        if (_supervisor is null || _settings is null)
        {
            return "NeonSift was started by another program here, and that program decides this.";
        }

        try
        {
            if (_settings.LanAccess != on)
            {
                _settings.SetLanAccess(on);
                LogLanAccess(on);
                _supervisor.Restart();
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogTrouble("The setting for access from other devices could not be saved", ex);
            return $"The setting could not be saved. {SeeLog}";
        }
        catch (Exception ex)
        {
            // Saved, and the engine could not be started again to read it: said, not left to end
            // the app from the button's handler. The engine reads the setting at its next start.
            LogTrouble("Access from other devices was saved, and the engine could not be started again to use it", ex);
            return $"The setting is saved, but the engine could not be started again to use it. Close NeonSift and open it again. {SeeLog}";
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Access from other devices set to {On}; the engine is being started again")]
    private partial void LogLanAccess(bool on);

    /// <summary>What a screen says after something went wrong that it cannot put in plain words: the log has it.</summary>
    public static string SeeLog => $"What went wrong is in the log: {Path.Combine(AppPaths.DataDirectory, "logs", "app.log")}";

    /// <summary>Puts an error nobody else will hear of in the app's log.</summary>
    public void Report(string what, Exception ex) => LogTrouble(what, ex);

    /// <summary>
    /// Stops everything, the engine last so that it can finish its writes. Never throws and
    /// always comes back, so the app can end whatever went wrong.
    /// </summary>
    public async Task CloseAsync()
    {
        await ClosingSteps.RunAsync(
            s_closing,
            (name, ex) => LogTrouble($"While closing, {name}", ex),
            ("canceling what was loading", _closing.CancelAsync),
            ("closing the live view", async () => await Library.DisposeAsync().ConfigureAwait(false)),
            ("closing the drive notices", () =>
            {
                _drives.Dispose();
                return Task.CompletedTask;
            }),
            ("stopping the engine", async () =>
            {
                if (_supervisor is not null)
                {
                    await _supervisor.DisposeAsync().ConfigureAwait(false);
                }
            }),

            // Steps like the others: closing a log waits for a write that may be stuck.
            ("closing the engine's log", () =>
            {
                _engineLog.Dispose();
                return Task.CompletedTask;
            }),
            ("closing the app's log", () =>
            {
                _appLog.Dispose();
                return Task.CompletedTask;
            })).ConfigureAwait(false);
    }

    /// <summary>Puts in the log what went wrong and is being tried again.</summary>
    public void Note(string what, Exception ex) => LogPassing(what, ex.Message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{What}: {Why}")]
    private partial void LogPassing(string what, string why);

    [LoggerMessage(Level = LogLevel.Error, Message = "{What}")]
    private partial void LogTrouble(string what, Exception exception);
}
