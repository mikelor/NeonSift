using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Client;
using NeonSift.EngineHost;

namespace NeonSift.WinUiTrial;

/// <summary>What the trial was started with, and its engine: started, watched and called exactly as the MAUI app does it.</summary>
internal static class Trial
{
    private static readonly string[] s_args = Environment.GetCommandLineArgs();

    /// <summary>
    /// The engine's data folder (<c>--data</c>). There is no default on purpose: the trial must never
    /// open, and so upgrade, the catalog of an installed NeonSift by accident.
    /// </summary>
    public static string? Data { get; } = Argument("--data");

    /// <summary>NeonSift.Engine.exe (<c>--engine</c>); otherwise in "engine" beside the trial.</summary>
    public static string EnginePath { get; } = Argument("--engine") ?? Path.Combine(AppContext.BaseDirectory, "engine", "NeonSift.Engine.exe");

    /// <summary>Where to write measurements (<c>--measure</c>); the window then scrolls by itself.</summary>
    public static string? MeasureTo { get; } = Argument("--measure");

    public static HttpClient Http { get; private set; } = new();

    public static NeonSiftHttpClient Client { get; private set; } = new(Http);

    public static EngineSupervisor StartEngine(string data)
    {
        var log = new RollingLog(Path.Combine(data, "logs", "engine.log"));
        var supervisor = new EngineSupervisor(
            new EngineProcessLauncher(EnginePath, data, log),
            new EngineHealth(new HttpClient()).IsHealthyAsync,
            TimeProvider.System,
            NullLogger<EngineSupervisor>.Instance,
            logPath: log.Path);

        Http = new HttpClient(new EngineConnectionHandler(supervisor, TimeSpan.FromSeconds(60)) { InnerHandler = new SocketsHttpHandler() })
        {
            BaseAddress = EngineConnectionHandler.Placeholder,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        Client = new NeonSiftHttpClient(Http);
        supervisor.Start();
        return supervisor;
    }

    public static void Note(string line)
    {
        if (Data is { } data)
        {
            File.AppendAllText(Path.Combine(data, "trial.log"), $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
    }

    private static string? Argument(string name) =>
        Array.IndexOf(s_args, name) is >= 0 and var at && at + 1 < s_args.Length ? s_args[at + 1] : null;
}
