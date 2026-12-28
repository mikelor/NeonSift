using BenchmarkDotNet.Running;

// Make the synthetic test library (design 5.2) with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- make-library <folder> [--count 100000] [--seed 1] [--width 1280]
if (args is ["make-library", .. var rest])
{
    return OperatingSystem.IsWindowsVersionAtLeast(10)
        ? NeonSift.Benchmarks.TestLibrary.Run(rest)
        : throw new PlatformNotSupportedException();
}

// Run with: dotnet run -c Release --project tests/NeonSift.Benchmarks -- --filter * --inProcess
// (--inProcess because BenchmarkDotNet 0.15.8 cannot yet generate a project for .NET 11.)
BenchmarkSwitcher.FromAssembly(typeof(NeonSift.Benchmarks.VectorScanBenchmarks).Assembly).Run(args);
return 0;
