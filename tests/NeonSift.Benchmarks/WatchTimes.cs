using System.Diagnostics;
using System.Runtime.Versioning;
using NeonSift.Engine.Ingestion;

namespace NeonSift.Benchmarks;

/// <summary>
/// What keeping a folder up to date costs (F2.15, #153): opening the watch on a library,
/// holding it while nothing changes, and how long after a file is written the engine is told.
/// Nothing is written to the library: the file that is written goes to a folder of its own
/// in the temporary folder, on whatever disk that is.
/// </summary>
[SupportedOSPlatform("windows5.1.2600")]
internal static class WatchTimes
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args is not [var library] || !Directory.Exists(library))
        {
            Console.Error.WriteLine("usage: measure-watch <folder>");
            return 1;
        }

        var files = Directory.EnumerateFiles(library, "*", SearchOption.AllDirectories).Count();
        var folders = Directory.EnumerateDirectories(library, "*", SearchOption.AllDirectories).Count();
        Console.WriteLine($"{files:N0} files in {folders:N0} folders under the watch");

        var watching = new WindowsFolderWatching(new NeonSift.Engine.Data.CatalogOptions(Path.GetTempPath()));
        using var process = Process.GetCurrentProcess();
        var idle = TimeSpan.FromSeconds(30);

        // The same wait with no watch, to take away what the process costs by itself.
        var (cpuWithout, _, _) = await HoldAsync(process, idle);

        var changes = 0;
        var memoryBefore = Private(process);
        var handlesBefore = Handles(process);
        var opening = Stopwatch.StartNew();
        using (watching.Watch(library, () => Interlocked.Increment(ref changes), () => Console.WriteLine("the watch was lost")))
        {
            Console.WriteLine($"opening the watch:                      {opening.Elapsed.TotalMilliseconds:F1} ms");
            var (cpu, memory, handles) = await HoldAsync(process, idle);
            Console.WriteLine($"held for {idle.TotalSeconds:F0} s with nothing changing:   {cpu.TotalMilliseconds:F0} ms of processor ({cpuWithout.TotalMilliseconds:F0} ms without a watch), {changes} change(s) reported");
            Console.WriteLine($"memory while held:                      {(memory - memoryBefore) / 1024.0:+0;-0} KB private, {handles - handlesBefore:+0;-0} handle(s)");
        }

        var scratch = Path.Combine(Path.GetTempPath(), $"neonsift-watch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            var told = new List<double>();
            for (var i = 0; i < 20; i++)
            {
                var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var watch = watching.Watch(scratch, () => reported.TrySetResult(), () => { });
                var written = Stopwatch.StartNew();
                await File.WriteAllBytesAsync(Path.Combine(scratch, $"{i}.jpg"), new byte[4096]);
                await reported.Task.WaitAsync(TimeSpan.FromSeconds(10));
                told.Add(written.Elapsed.TotalMilliseconds);
            }

            told.Sort();
            Console.WriteLine($"told of a new file, of 20:              {told[10]:F1} ms median, {told[^1]:F1} ms slowest");
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }

        Console.WriteLine($"then the engine waits {LiveFolders.Quiet.TotalSeconds:F0} s for more changes, looks once a second, and scans.");
        return 0;
    }

    private static async Task<(TimeSpan Cpu, long Memory, int Handles)> HoldAsync(Process process, TimeSpan time)
    {
        process.Refresh();
        var before = process.TotalProcessorTime;
        await Task.Delay(time);
        process.Refresh();
        return (process.TotalProcessorTime - before, process.PrivateMemorySize64, process.HandleCount);
    }

    private static long Private(Process process)
    {
        process.Refresh();
        return process.PrivateMemorySize64;
    }

    private static int Handles(Process process)
    {
        process.Refresh();
        return process.HandleCount;
    }
}
