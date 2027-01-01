using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml.Media;

namespace MapSpike.App;

/// <summary>Moves the map by itself and writes down how the frames came and how much of the view had a picture.</summary>
internal sealed class Measure(MapView map)
{
    private readonly StringBuilder _result = new();

    public async Task RunAsync(string to)
    {
        using var self = Process.GetCurrentProcess();
        await WholeAsync();
        Add($"launch to whole map and markers {(DateTime.Now - self.StartTime).TotalMilliseconds:F0} ms");
        await Task.Delay(1000);
        Memory("after launch");

        var start = map.View with { Center = WorldPoint.From(47.61, -122.33), Zoom = 11 };
        await FlyAsync("slow drag, 300 units a second, zoom 11", 5, start, (view, _, passed) => view.Dragged(-300 * passed, 0));
        await FlyAsync("quick drag, 2000 units a second, zoom 11", 5, start, (view, _, passed) => view.Dragged(-2000 * passed, -300 * passed));
        await FlyAsync("the whole world, 352 markers, 600 units a second", 5, start with { Center = WorldPoint.From(20, 0), Zoom = 2.6 }, (view, _, passed) => view.Dragged(-600 * passed, 0));
        await FlyAsync("zoom from the world to streets in 5 s", 5, start with { Zoom = 3 }, (view, at, _) => view.ZoomedAt(view.Width / 2, view.Height / 2, 3 + 12 * at / 5));
        await FlyAsync("and back", 5, start with { Zoom = 15 }, (view, at, _) => view.ZoomedAt(view.Width / 2, view.Height / 2, 15 - 12 * at / 5));

        List<double> jumps = [];
        var random = new Random(7);
        for (var i = 0; i < 20; i++)
        {
            var began = Stopwatch.GetTimestamp();
            map.View = (map.View with { Center = WorldPoint.From(120 * random.NextDouble() - 60, 360 * random.NextDouble() - 180), Zoom = 3 + random.Next(9) }).Held();
            await WholeAsync();
            jumps.Add(Stopwatch.GetElapsedTime(began).TotalMilliseconds);
        }

        jumps.Sort();
        Add($"jump anywhere until whole: median {jumps[10]:F0} ms, worst {jumps[^1]:F0} ms");
        Memory("at the end");

        // Still: nothing may be using the processor.
        await Task.Delay(1000);
        self.Refresh();
        var before = self.TotalProcessorTime;
        await Task.Delay(4000);
        self.Refresh();
        Add($"still for 4 s: {(self.TotalProcessorTime - before).TotalMilliseconds:F0} ms of processor time");
        await File.WriteAllTextAsync(to, _result.ToString());
    }

    private async Task FlyAsync(string name, double seconds, Viewport from, Func<Viewport, double, double, Viewport> step)
    {
        map.View = from.Held();
        await WholeAsync();
        List<double> frames = [];
        var (sharp, any) = (0.0, 0.0);
        var began = Stopwatch.GetTimestamp();
        var last = began;
        while (Stopwatch.GetElapsedTime(began).TotalSeconds is var at && at < seconds)
        {
            await FrameAsync();
            var passed = Stopwatch.GetElapsedTime(last).TotalMilliseconds;
            last = Stopwatch.GetTimestamp();
            frames.Add(passed);
            map.View = step(map.View, at, passed / 1000);
            var covered = map.Covered();
            sharp += covered.Sharp;
            any += covered.Any;
        }

        frames.Sort();
        Add($"{name}: {frames.Count / seconds:F0} frames a second, slowest 1% {frames[(int)(frames.Count * 0.99)]:F0} ms, worst {frames[^1]:F0} ms; no picture at all {100 * (1 - any / frames.Count):F1}%, not yet sharp {100 * (1 - sharp / frames.Count):F1}%; {map.MarkersShown} markers");
    }

    private async Task WholeAsync()
    {
        for (var i = 0; i < 1000 && (map.Covered().Sharp < 1 || map.Page is null); i++)
        {
            await FrameAsync();
        }
    }

    private static Task FrameAsync()
    {
        var frame = new TaskCompletionSource();
        EventHandler<object> handler = null!;
        handler = (_, _) =>
        {
            CompositionTarget.Rendering -= handler;
            frame.SetResult();
        };
        CompositionTarget.Rendering += handler;
        return frame.Task;
    }

    private void Memory(string when)
    {
        using var self = Process.GetCurrentProcess();
        Add($"{when}: {self.PrivateMemorySize64 / 1048576} MB private, {self.WorkingSet64 / 1048576} MB working set");
    }

    private void Add(FormattableString line) => _result.AppendLine(line.ToString(CultureInfo.InvariantCulture));
}
