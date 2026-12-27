namespace NeonSift.Engine.Tests.Support;

/// <summary>
/// A clock that moves only when a test moves it, so nothing a test asserts depends on how
/// quick the machine is. <see cref="Step"/> is added at every reading, which lets a test say
/// "this piece of work took that long".
/// </summary>
internal sealed class ManualClock : TimeProvider
{
    private long _ticks;

    public TimeSpan Step { get; set; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Add(ref _ticks, Step.Ticks);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}
