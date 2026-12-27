using System.Runtime.Versioning;
using BenchmarkDotNet.Attributes;
using NeonSift.Engine.Media;
using NeonSift.Engine.Media.Wic;

namespace NeonSift.Benchmarks;

/// <summary>
/// What the thumbnail stage does to one photo, on one core: decode the original once,
/// reduced to preview size, then encode the preview and the grid thumbnail. The stage runs
/// this on several workers, so ingestion speed is roughly workers divided by
/// <see cref="WholeStage"/>. The picture is synthetic (smooth colour with grain); real
/// photos of the same pixel count decode in similar time.
/// </summary>
[MemoryDiagnoser]
[SupportedOSPlatform("windows10.0")]
public class ThumbnailBenchmarks
{
    private readonly WicImageCodec _codec = new();
    private string _path = string.Empty;
    private PixelBuffer _preview = null!;

    /// <summary>A phone photo and a full-frame camera JPEG.</summary>
    [Params(12, 24)]
    public int Megapixels { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var (width, height) = Megapixels == 12 ? (4000, 3000) : (6000, 4000);
        var pixels = new byte[width * height * 3];
        var random = new Random(1);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 3;
                var grain = random.Next(-12, 13);
                pixels[i] = (byte)Math.Clamp((x * 255 / width) + grain, 0, 255);
                pixels[i + 1] = (byte)Math.Clamp((y * 255 / height) + grain, 0, 255);
                pixels[i + 2] = (byte)Math.Clamp(128 + (64 * Math.Sin(x / 300.0)) + grain, 0, 255);
            }
        }

        _path = Path.Combine(Path.GetTempPath(), $"neonsift-bench-{Guid.NewGuid():N}.jpg");
        File.WriteAllBytes(_path, _codec.EncodeJpeg(new PixelBuffer(width, height, pixels), int.MaxValue));
        _preview = _codec.Decode(_path, "jpeg", ThumbnailSize.Preview.LongEdge()).Pixels;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        File.Delete(_path);
        _codec.Dispose();
    }

    [Benchmark]
    public int DecodeToPreviewSize() => _codec.Decode(_path, "jpeg", ThumbnailSize.Preview.LongEdge()).Pixels.Width;

    [Benchmark]
    public int EncodeBothSizes() =>
        _codec.EncodeJpeg(_preview, ThumbnailSize.Preview.LongEdge()).Length + _codec.EncodeJpeg(_preview, ThumbnailSize.Grid.LongEdge()).Length;

    [Benchmark]
    public int WholeStage()
    {
        var image = _codec.Decode(_path, "jpeg", ThumbnailSize.Preview.LongEdge());
        return _codec.EncodeJpeg(image.Pixels, ThumbnailSize.Preview.LongEdge()).Length +
            _codec.EncodeJpeg(image.Pixels, ThumbnailSize.Grid.LongEdge()).Length;
    }
}
