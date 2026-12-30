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

    /// <summary>With <c>--fail-every n</c>, every nth page or picture fails, to see that the grid recovers.</summary>
    private static readonly int s_failEvery = int.TryParse(Argument("--fail-every"), out var every) ? every : 0;

    private static readonly CancellationTokenSource s_closing = new();

    /// <summary>Canceled when the window closes: nothing is loaded, or tried again, after that.</summary>
    public static CancellationToken Closing => s_closing.Token;

    public static void StopLoading() => s_closing.Cancel();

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

        Http = new HttpClient(new EngineConnectionHandler(supervisor, TimeSpan.FromSeconds(60)) { InnerHandler = new Failing(s_failEvery) { InnerHandler = new SocketsHttpHandler() } })
        {
            BaseAddress = EngineConnectionHandler.Placeholder,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        Client = new NeonSiftHttpClient(Http);
        supervisor.Start();
        return supervisor;
    }

    /// <summary>What a request that may well work the next time ends in: the engine restarting, or an answer cut off.</summary>
    public static bool IsPassing(Exception ex) => ex is HttpRequestException or IOException or System.Text.Json.JsonException;

    /// <summary>How long to wait before the next try: a second, then twice as long each time, up to 15.</summary>
    public static TimeSpan PauseAfter(int failures) => TimeSpan.FromSeconds(Math.Min(15, Math.Pow(2, Math.Min(failures, 5) - 1)));

    public static void Note(string line)
    {
        if (Data is { } data)
        {
            File.AppendAllText(Path.Combine(data, "trial.log"), $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
    }

    private sealed class Failing(int every) : DelegatingHandler
    {
        private int _asked;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Not the first page: without that there is no grid to look at.
            var path = request.RequestUri!.PathAndQuery;
            var counts = every > 0 && (path.Contains("/thumbs/", StringComparison.Ordinal) || (path.Contains("skip=", StringComparison.Ordinal) && !path.Contains("skip=0&", StringComparison.Ordinal)));
            return counts && Interlocked.Increment(ref _asked) % every == 0
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Failed on purpose."))
                : base.SendAsync(request, cancellationToken);
        }
    }

    private static string? Argument(string name) =>
        Array.IndexOf(s_args, name) is >= 0 and var at && at + 1 < s_args.Length ? s_args[at + 1] : null;
}
