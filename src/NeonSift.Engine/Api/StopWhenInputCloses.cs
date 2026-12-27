namespace NeonSift.Engine.Api;

/// <summary>
/// For an engine started by the app. The app holds the other end of the engine's standard
/// input and never writes to it; the pipe closing means the app wants the engine to stop,
/// or has gone. Either way the engine shuts down in an orderly way, finishing its writes,
/// instead of running on with nobody to talk to. Off unless asked for
/// (<c>Engine:StopWhenInputCloses</c>): an engine started from a terminal or by Aspire has
/// no such pipe.
/// </summary>
internal sealed partial class StopWhenInputCloses(
    IConfiguration configuration, IHostApplicationLifetime lifetime, ILogger<StopWhenInputCloses> logger) : BackgroundService
{
    public const string Key = "Engine:StopWhenInputCloses";

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!string.Equals(configuration[Key], "true", StringComparison.OrdinalIgnoreCase))
        {
            return Task.CompletedTask;
        }

        // A blocking read with no way to cancel it, so it gets a thread of its own that
        // ends with the process.
        var reader = new Thread(() =>
        {
            try
            {
                using var input = Console.OpenStandardInput();
                var buffer = new byte[64];
                while (input.Read(buffer, 0, buffer.Length) > 0)
                {
                    // Nothing is expected; whatever arrives is ignored.
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // A broken pipe is a closed pipe.
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                LogStopping();
                lifetime.StopApplication();
            }
        })
        {
            IsBackground = true,
            Name = "Engine input watch",
        };
        reader.Start();
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The app that started the engine has closed its end; the engine is stopping")]
    private partial void LogStopping();
}
