using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Inference.Backends;
using NeonSift.Engine.Inference.Npu;
using NeonSift.Engine.Media;
using NeonSift.Engine.Media.Wic;
using NeonSift.Engine.Search;

namespace NeonSift.Benchmarks;

/// <summary>
/// How well search finds photos (design 5.2 and 11.1): every description in a labeled set is
/// searched for, and what counts is whether the photo it was written for is among the first
/// results. Photos go through what the engine does to them: a 1600 pixel JPEG preview, the
/// model's own resize, the image encoder, and the engine's vector scan.
/// <para>
/// Run with: <c>dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-recall
/// &lt;folder&gt; [--labels labels.tsv] [--backend cpu|npu] [--limit n] [--shared]</c>, with <c>NEONSIFT_MODELS</c>
/// set to the models folder. Say which hardware any number taken from here came from.
/// </para>
/// <para>
/// The labels file is text, one description a line: the photo's path within the folder, a tab,
/// the description. A photo may have several lines. Another photo that fits a description as
/// well still counts as a miss, so the figures are lower than what a person would report, and
/// they depend on how many photos are in the set: compare only runs over the same set.
/// </para>
/// <para>
/// With <c>--shared</c> a description is one that fits many photos ("dog"), and every photo with
/// that line is right. What is reported then is how many of the right photos, and how many
/// wrong ones, each lowest score would keep.
/// </para>
/// </summary>
[SupportedOSPlatform("windows10.0")]
internal static class SearchQuality
{
    private const string Cpu = "cpu";
    private const string Npu = "npu";

    /// <summary>How many results are looked at: the first screen, and all the app shows.</summary>
    private static readonly int[] s_depths = [1, 10, 120];

    public static async Task<int> RunAsync(string[] args)
    {
        string labelsName = "labels.tsv", backend = Cpu;
        var limit = int.MaxValue;
        var shared = args.Contains("--shared");
        args = [.. args.Where(arg => arg != "--shared")];
        var usable = args.Length % 2 == 1 && !args[0].StartsWith('-');
        for (var i = 1; usable && i < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--labels": labelsName = args[i + 1]; break;
                case "--backend" when args[i + 1] is Cpu or Npu: backend = args[i + 1]; break;
                case "--limit" when int.TryParse(args[i + 1], CultureInfo.InvariantCulture, out limit) && limit > 0: break;
                default: usable = false; break;
            }
        }

        if (!usable)
        {
            Console.Error.WriteLine("Usage: measure-recall <folder> [--labels labels.tsv] [--backend cpu|npu] [--limit photos] [--shared]");
            return 2;
        }

        var folder = Path.GetFullPath(args[0]);
        var labels = ReadLabels(Path.Combine(folder, labelsName));
        var photos = labels.Select(label => label.File).Distinct(StringComparer.OrdinalIgnoreCase).Take(limit).ToList();

        var data = Directory.CreateTempSubdirectory("neonsift-recall-");
        try
        {
            await using var embedder = CreateEmbedder(data.FullName, backend);
            await MeasureAsync(embedder, folder, photos, labels, Path.Combine(data.FullName, "preview.jpg"), shared);
            return 0;
        }
        finally
        {
            data.Delete(recursive: true);
        }
    }

    private static async Task MeasureAsync(Embedder embedder, string folder, List<string> photos, List<(string File, string Text)> labels, string previewPath, bool shared)
    {
        var model = embedder.Model!;
        Console.WriteLine($"Model {model.Id} {model.Version} on {embedder.BackendId}; {photos.Count} photos");

        using var codec = new WicImageCodec();
        var vectors = new VectorBlock(embedder.Dimensions);
        var rows = new List<IndexRow>();
        var rowOf = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var vector = new float[embedder.Dimensions];
        var clock = Stopwatch.StartNew();
        foreach (var photo in photos)
        {
            var path = Path.Combine(folder, photo);
            var mediaType = Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "png" : "jpeg";
            var edge = ThumbnailSize.Preview.LongEdge();
            await File.WriteAllBytesAsync(previewPath, codec.EncodeJpeg(codec.Decode(path, mediaType, edge).Pixels, edge));
            await embedder.EmbedImageAsync(codec.Decode(previewPath, "jpeg", edge).Pixels, vector, CancellationToken.None);

            vector.CopyTo(vectors.Append(out var slot));
            rowOf.Add(photo, rows.Count + 1);
            rows.Add(new IndexRow(rows.Count + 1, slot, 0, IndexRow.NoDay));
            if (rows.Count % 500 == 0)
            {
                Console.WriteLine($"  {rows.Count} photos, {clock.Elapsed.TotalSeconds:F0} s");
            }
        }

        var index = new IndexSnapshot(embedder.Dimensions, vectors.Chunks, [.. rows], [Guid.Empty], 1, model.Id);
        if (shared)
        {
            await ReportSharedAsync(embedder, index, labels.Where(label => rowOf.ContainsKey(label.File)).ToLookup(label => label.Text, label => rowOf[label.File]));
            return;
        }

        var searches = new List<RecallFigures.Search>();
        foreach (var (file, text) in labels)
        {
            if (rowOf.TryGetValue(file, out var wanted))        // not when left out by --limit
            {
                searches.Add(RecallFigures.ForOne(await SearchAsync(embedder, index, text), wanted, model.DefaultSimilarityThreshold));
            }
        }

        Report(searches, rows.Count, model.DefaultSimilarityThreshold);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Took {clock.Elapsed.TotalSeconds:F0} s."));
    }

    /// <summary>Every photo, best first.</summary>
    private static async Task<List<(long Photo, float Score)>> SearchAsync(Embedder embedder, IndexSnapshot index, string text)
    {
        var results = index.Scan(await embedder.EmbedTextAsync(text, CancellationToken.None), index.Rows.Count, ScanFilter.None);
        return [.. results.Select(result => (result.AssetId, result.Score))];
    }

    private static void Report(List<RecallFigures.Search> searches, int photos, float threshold)
    {
        Console.WriteLine($"{searches.Count} descriptions, each written for one photo:");
        foreach (var depth in s_depths)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  recall@{depth,-4} {RecallFigures.Recall(searches, depth),7:P1}   with the lowest score kept: {RecallFigures.Recall(searches, depth, threshold),7:P1}{(depth >= photos ? "   (the whole set)" : "")}"));
        }

        var scores = searches.Select(search => search.Score).ToList();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Score of the right photo: 1st percentile {RecallFigures.Percentile(scores, 0.01):F3}, 5th {RecallFigures.Percentile(scores, 0.05):F3}, median {RecallFigures.Percentile(scores, 0.5):F3}."));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Lowest score kept, {threshold:F3}: hides the right photo in {1 - RecallFigures.Recall(searches, int.MaxValue, threshold):P1} of searches, and keeps {RecallFigures.Percentile(searches.Select(search => search.Kept), 0.5)} of {photos} photos in the median one."));
    }

    private static async Task ReportSharedAsync(Embedder embedder, IndexSnapshot index, ILookup<string, long> photosOf)
    {
        float[] lowest = [0.02f, 0.03f, 0.04f, 0.05f, 0.06f, 0.07f, 0.08f];
        var cuts = lowest.Select(_ => new List<RecallFigures.Cut>()).ToArray();
        var firstTen = new List<double>();
        foreach (var description in photosOf)
        {
            var right = description.ToHashSet();
            var results = await SearchAsync(embedder, index, description.Key);
            firstTen.Add(RecallFigures.FirstOnes(results, right, 10));
            for (var i = 0; i < lowest.Length; i++)
            {
                cuts[i].Add(RecallFigures.At(results, right, lowest[i]));
            }
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{photosOf.Count} descriptions that fit several photos, averaged. Right photos among the first 10: {firstTen.Average():P1} of those there could be."));
        Console.WriteLine("  lowest score   right photos kept   share of kept that is right   photos kept (median)   searches with none");
        foreach (var (score, at) in lowest.Zip(cuts))
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {score,12:F2}   {at.Average(cut => cut.RightKept),17:P1}   {at.Average(cut => cut.KeptRight),27:P1}   {RecallFigures.Percentile(at.Select(cut => cut.Kept), 0.5),20}   {at.Count(cut => cut.Kept == 0),18}"));
        }
    }

    private static List<(string File, string Text)> ReadLabels(string path)
    {
        var labels = new List<(string, string)>();
        foreach (var line in File.ReadLines(path).Where(line => !string.IsNullOrWhiteSpace(line)))
        {
            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            if (tab <= 0 || string.IsNullOrWhiteSpace(line[(tab + 1)..]))
            {
                throw new InvalidDataException($"Not a photo, a tab and a description: {line}");
            }

            labels.Add((line[..tab], line[(tab + 1)..].Trim()));
        }

        return labels.Count > 0 ? labels : throw new InvalidDataException($"{path} has no descriptions.");
    }

    private static Embedder CreateEmbedder(string data, string device)
    {
        var models = Environment.GetEnvironmentVariable("NEONSIFT_MODELS")
            ?? throw new InvalidOperationException("Set NEONSIFT_MODELS to the folder that holds the model.");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ModelStore.ModelsDirectoryKey] = models,
            [Embedder.BackendKey] = device == Npu ? QnnHtpBackend.BackendId : Cpu,
        }).Build();

        var catalog = new CatalogOptions(data);
        IEmbeddingBackend backend;
        if (device == Npu)
        {
            // Asking for the NPU by name is the yes: this is for a machine whose owner has set it up.
            var consent = new NpuConsent(catalog);
            consent.Accept(DateTimeOffset.UtcNow);
            backend = new QnnHtpBackend(configuration, catalog, new WindowsMlNpuProvider(), consent, NullLogger<QnnHtpBackend>.Instance);
        }
        else
        {
            backend = new CpuBackend(configuration);
        }

        var embedder = new Embedder(
            new ModelStore(catalog, configuration, NullLogger<ModelStore>.Instance), [backend], configuration, NullLogger<Embedder>.Instance);
        return embedder.IsReady ? embedder : throw new InvalidOperationException(embedder.Problem);
    }
}
