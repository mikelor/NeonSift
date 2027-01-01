using BenchmarkDotNet.Running;

// Make the synthetic test library (design 5.2) with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- make-library <folder> [--count 100000] [--seed 1] [--width 1280]
if (args is ["make-library", .. var rest])
{
    return OperatingSystem.IsWindowsVersionAtLeast(10)
        ? NeonSift.Benchmarks.TestLibrary.Run(rest)
        : throw new PlatformNotSupportedException();
}

// Measure how well search finds photos (design 11.1) with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-recall <folder> [--labels labels.tsv] [--backend cpu|npu] [--limit photos] [--shared] [--names]
if (args is ["measure-recall", .. var set])
{
    return OperatingSystem.IsWindowsVersionAtLeast(10)
        ? await NeonSift.Benchmarks.SearchQuality.RunAsync(set)
        : throw new PlatformNotSupportedException();
}

// Time a page of the filtered library (design 5.2) with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-filters [--count 100000]
if (args is ["measure-filters", .. var asked])
{
    return await NeonSift.Benchmarks.FilterPages.RunAsync(asked);
}

// Time the map's groups and the grid within an area (F2.4), with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-map [--count 100000]
if (args is ["measure-map", .. var mapped])
{
    return await NeonSift.Benchmarks.MapTimes.RunAsync(mapped);
}

// Time albums in the engine (F2.12): durable writes, many photos at once, the list, an album as a filter, with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-albums [--count 100000]
if (args is ["measure-albums", .. var albums])
{
    return await NeonSift.Benchmarks.AlbumTimes.RunAsync(albums);
}

// Time what selecting from one photo to another asks of the engine (#169) with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-selection [--count 100000]
if (args is ["measure-selection", .. var stretches])
{
    return await NeonSift.Benchmarks.SelectionStretches.RunAsync(stretches);
}

// Time a page of the groups of identical files (F2.11) with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-duplicates [--count 100000]
if (args is ["measure-duplicates", .. var wanted])
{
    return await NeonSift.Benchmarks.DuplicatePages.RunAsync(wanted);
}

// Time the index of names (F2.1): its size, building it, what it adds to a scan, a search by name, with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-names [--count 100000]
if (args is ["measure-names", .. var named])
{
    return await NeonSift.Benchmarks.NameTimes.RunAsync(named);
}

// Time tags in the engine (F2.13): putting one on many photos, the list, the tags of a selection, a tag as a filter, with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-tags [--count 100000]
if (args is ["measure-tags", .. var tagged])
{
    return await NeonSift.Benchmarks.TagTimes.RunAsync(tagged);
}

// Time the file of albums and tags (F2.14): writing it and reading it back in, with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-keep [--count 100000]
if (args is ["measure-keep", .. var kept])
{
    return await NeonSift.Benchmarks.KeepTimes.RunAsync(kept);
}

// Time finding album photos again after their rows are lost (design 8.5), many at once, with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-reattach [--count 100000] [--every 5]
if (args is ["measure-reattach", .. var lost])
{
    return await NeonSift.Benchmarks.ReattachTimes.RunAsync(lost);
}

// Time RAW+JPEG pairs (F2.2): finding them, and the grid, filters, albums and tags with them, with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-pairs [--count 100000]
if (args is ["measure-pairs", .. var pairs])
{
    return await NeonSift.Benchmarks.PairTimes.RunAsync(pairs);
}

// Time keeping a folder up to date (F2.15): the watch on a library, idle, and how soon a change is reported, with:
//   dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-watch <folder>
if (args is ["measure-watch", .. var watch] && OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600))
{
    return await NeonSift.Benchmarks.WatchTimes.RunAsync(watch);
}

// Run with: dotnet run -c Release --project tests/NeonSift.Benchmarks -- --filter * --inProcess
// (--inProcess because BenchmarkDotNet 0.15.8 cannot yet generate a project for .NET 11.)
BenchmarkSwitcher.FromAssembly(typeof(NeonSift.Benchmarks.VectorScanBenchmarks).Assembly).Run(args);
return 0;
