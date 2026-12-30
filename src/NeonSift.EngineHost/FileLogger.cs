using Microsoft.Extensions.Logging;

namespace NeonSift.EngineHost;

/// <summary>The app's own log lines in a <see cref="RollingLog"/>: an installed app has no console to write them to.</summary>
public sealed class FileLogger<T>(RollingLog log) : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel is >= LogLevel.Information and < LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        if (IsEnabled(logLevel))
        {
            log.Write($"{logLevel} {typeof(T).Name}: {formatter(state, exception)}{(exception is null ? "" : $" {exception}")}");
        }
    }
}
