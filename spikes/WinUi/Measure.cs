using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace NeonSift.WinUiTrial;

/// <summary>
/// The same three measurements <c>measure_today.py</c> takes of the MAUI app: launch to pictures, a jump
/// to pictures, and scrolling at a steady speed. "Pictures" means every cell in view has its own.
/// </summary>
internal sealed class Measure(MainWindow window)
{
    private static readonly ScrollingScrollOptions s_atOnce = new(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore);
    private readonly StringBuilder _result = new();

    public async Task RunAsync(string to)
    {
        await PicturesAsync();
        using (var self = Process.GetCurrentProcess())
        {
            Add($"launch {(DateTime.Now - self.StartTime).TotalMilliseconds:F0}");
        }

        await Task.Delay(1500);
        var view = window.Grid.ScrollView;
        Add($"view {view.ViewportWidth:F0}x{view.ViewportHeight:F0} height {view.ExtentHeight:F0} cells {PhotoCell.Live.Count}");

        // The same places in the same order as in the other app.
        var random = new Random(7);
        var jumps = new List<double>();
        for (var i = 0; i < 30; i++)
        {
            var place = random.NextDouble() * view.ScrollableHeight;
            var started = Stopwatch.GetTimestamp();
            view.ScrollTo(0, place, s_atOnce);
            await FrameAsync();
            await FrameAsync();
            await PicturesAsync();
            jumps.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            await Task.Delay(100);
        }

        jumps.Sort();
        Add($"jump median {jumps[15]:F0} p90 {jumps[26]:F0} worst {jumps[^1]:F0}");

        foreach (var speed in (int[])[1500, 6000, 20000])
        {
            view.ScrollTo(0, 100_000, s_atOnce);
            await FrameAsync();
            await PicturesAsync();
            await ScrollAsync(view, speed);
        }

        view.ScrollTo(0, 0, s_atOnce);
        await PicturesAsync();
        var stretch = Stopwatch.GetTimestamp();
        window.Grid.SelectAll();
        var selected = Stopwatch.GetElapsedTime(stretch).TotalMilliseconds;
        await FrameAsync();
        stretch = Stopwatch.GetTimestamp();
        var count = window.Grid.SelectedItems.Count;
        Add($"select all {selected:F0}, then reading what is selected {Stopwatch.GetElapsedTime(stretch).TotalMilliseconds:F0} for {count}");
        window.Grid.DeselectAll();
        await FrameAsync();
        stretch = Stopwatch.GetTimestamp();
        window.Grid.SelectAll();        // every PhotoItem exists by now, so this is the control's own time
        Add($"select all again {Stopwatch.GetElapsedTime(stretch).TotalMilliseconds:F0}");
        window.Grid.DeselectAll();

        // What a drag to Explorer hands over; the drag itself needs a person.
        stretch = Stopwatch.GetTimestamp();
        var files = await window.FilesAsync(Enumerable.Range(0, 50).Select(window.List!.At));
        Add($"files to drag {files.Count} of 50 in {Stopwatch.GetElapsedTime(stretch).TotalMilliseconds:F0}");
        await File.WriteAllTextAsync(to, _result.ToString());
    }

    private async Task ScrollAsync(ScrollView view, int speed)
    {
        var from = view.VerticalOffset;
        var full = Covered().Drawn;
        var frames = new List<double>();
        double blank = 0, seen = 0;
        var started = Stopwatch.GetTimestamp();
        var last = started;
        while (Stopwatch.GetElapsedTime(started) is var elapsed && elapsed < TimeSpan.FromSeconds(5))
        {
            view.ScrollTo(0, from + (elapsed.TotalSeconds * speed), s_atOnce);
            await FrameAsync();
            var now = Stopwatch.GetTimestamp();
            frames.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
            last = now;
            seen += full;
            blank += Math.Max(0, full - Covered().Drawn);
        }

        frames.Sort();
        Add($"scroll {speed} frames/s {frames.Count / 5.0:F0} median {frames[frames.Count / 2]:F1} p99 {frames[(int)(frames.Count * .99)]:F1} worst {frames[^1]:F1} blank {100 * blank / Math.Max(1, seen):F1}%");
    }

    /// <summary>Waits until every cell in view has its picture.</summary>
    private async Task PicturesAsync()
    {
        // Nearly all of it: the gaps between photos are not covered by anything.
        while (window.Grid.ScrollView is not { ViewportHeight: > 0 } view || Covered().Drawn < 0.93 * view.ViewportHeight * view.ViewportWidth)
        {
            await FrameAsync();
        }
    }

    /// <summary>How much of the view is covered by cells, and how much by cells with their picture, in square units.</summary>
    private (double All, double Drawn) Covered()
    {
        var view = window.Grid.ScrollView;
        if (view is null)
        {
            return (0, 0);
        }

        double all = 0, drawn = 0;
        foreach (var cell in PhotoCell.Live)
        {
            var top = cell.TransformToVisual(view).TransformPoint(new Point(0, 0)).Y;
            var height = Math.Min(top + cell.ActualHeight, view.ViewportHeight) - Math.Max(top, 0);
            if (cell.Item is not null && height > 0)
            {
                all += height * cell.ActualWidth;
                drawn += cell.IsDrawn ? height * cell.ActualWidth : 0;
            }
        }

        return (all, drawn);
    }

    private static Task FrameAsync()
    {
        var frame = new TaskCompletionSource();
        void Next(object? sender, object e)
        {
            CompositionTarget.Rendering -= Next;
            frame.SetResult();
        }

        CompositionTarget.Rendering += Next;
        return frame.Task;
    }

    private void Add(FormattableString line)
    {
        var text = line.ToString(CultureInfo.InvariantCulture);
        _result.AppendLine(text);
        Trial.Note(text);
    }
}
