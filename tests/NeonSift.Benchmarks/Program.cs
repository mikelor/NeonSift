using BenchmarkDotNet.Running;

// Run with: dotnet run -c Release --project tests/NeonSift.Benchmarks -- --filter * --inProcess
// (--inProcess because BenchmarkDotNet 0.15.8 cannot yet generate a project for .NET 11.)
BenchmarkSwitcher.FromAssembly(typeof(NeonSift.Benchmarks.VectorScanBenchmarks).Assembly).Run(args);
