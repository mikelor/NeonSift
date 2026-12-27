using NeonSift.Engine.Media;

namespace NeonSift.Engine.Inference;

/// <summary>
/// Turns decoded pixels into the image encoder's input: squashed to a square (no crop, as
/// SigLIP's reference preprocessing does), planar red-green-blue floats in 0..1. Lives above
/// the backends, so every backend is fed the same numbers.
/// <para>
/// The resize is the reference's: a triangle (bilinear) filter widened by the reduction
/// factor, rows then columns, rounding to a byte after each pass. That is what Pillow's
/// <c>Image.resize(..., BILINEAR)</c> does, which is what the model was trained behind; a
/// plain two-tap bilinear would alias when reducing by seven times.
/// </para>
/// </summary>
internal static class ImagePreprocessor
{
    /// <summary>Floats one image needs.</summary>
    public static int TensorLength(int size) => 3 * size * size;

    /// <summary>Fills <paramref name="destination"/> (<see cref="TensorLength"/> floats) from <paramref name="image"/>.</summary>
    public static void ToTensor(PixelBuffer image, int size, Span<float> destination)
    {
        if (image.Width <= 0 || image.Height <= 0 || image.Bgr.Length < image.Stride * image.Height)
        {
            throw new ArgumentException("The image has no pixels.", nameof(image));
        }

        if (destination.Length != TensorLength(size))
        {
            throw new ArgumentException("The destination does not match the tensor size.", nameof(destination));
        }

        // Rows first: width goes to `size`, height stays.
        var narrow = System.Buffers.ArrayPool<byte>.Shared.Rent(size * image.Height * 3);
        var square = System.Buffers.ArrayPool<byte>.Shared.Rent(size * size * 3);
        try
        {
            var across = Weights.For(image.Width, size);
            for (var y = 0; y < image.Height; y++)
            {
                var source = image.Bgr.AsSpan(y * image.Stride, image.Stride);
                var target = narrow.AsSpan(y * size * 3, size * 3);
                for (var x = 0; x < size; x++)
                {
                    var (first, count, offset) = across.Bounds[x];
                    float b = 0, g = 0, r = 0;
                    for (var k = 0; k < count; k++)
                    {
                        var weight = across.Values[offset + k];
                        var pixel = (first + k) * 3;
                        b += source[pixel] * weight;
                        g += source[pixel + 1] * weight;
                        r += source[pixel + 2] * weight;
                    }

                    target[x * 3] = ToByte(b);
                    target[(x * 3) + 1] = ToByte(g);
                    target[(x * 3) + 2] = ToByte(r);
                }
            }

            var down = Weights.For(image.Height, size);
            var rowLength = size * 3;
            Span<float> sums = rowLength <= 1024 ? stackalloc float[rowLength] : new float[rowLength];
            for (var y = 0; y < size; y++)
            {
                var (first, count, offset) = down.Bounds[y];
                sums.Clear();
                for (var k = 0; k < count; k++)
                {
                    var weight = down.Values[offset + k];
                    var source = narrow.AsSpan((first + k) * rowLength, rowLength);
                    for (var i = 0; i < rowLength; i++)
                    {
                        sums[i] += source[i] * weight;
                    }
                }

                var target = square.AsSpan(y * rowLength, rowLength);
                for (var i = 0; i < rowLength; i++)
                {
                    target[i] = ToByte(sums[i]);
                }
            }

            // Interleaved blue-green-red bytes to planar red, green, blue floats.
            var plane = size * size;
            var red = destination[..plane];
            var green = destination.Slice(plane, plane);
            var blue = destination.Slice(2 * plane, plane);
            for (var i = 0; i < plane; i++)
            {
                blue[i] = square[i * 3] / 255f;
                green[i] = square[(i * 3) + 1] / 255f;
                red[i] = square[(i * 3) + 2] / 255f;
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(narrow);
            System.Buffers.ArrayPool<byte>.Shared.Return(square);
        }
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)(value + 0.5f), 0, 255);

    /// <summary>For each output position: which input positions contribute, and how much.</summary>
    private readonly record struct Weights((int First, int Count, int Offset)[] Bounds, float[] Values)
    {
        public static Weights For(int from, int to)
        {
            var scale = (double)from / to;
            var filterScale = Math.Max(scale, 1.0);
            var support = filterScale;          // a triangle filter reaches one (scaled) pixel each way
            var perOutput = ((int)Math.Ceiling(support) * 2) + 1;

            var bounds = new (int, int, int)[to];
            var values = new float[to * perOutput];
            for (var i = 0; i < to; i++)
            {
                var centre = (i + 0.5) * scale;
                var first = Math.Max(0, (int)(centre - support + 0.5));
                var last = Math.Min(from, (int)(centre + support + 0.5));
                var count = last - first;

                double total = 0;
                var offset = i * perOutput;
                for (var k = 0; k < count; k++)
                {
                    var distance = Math.Abs((first + k - centre + 0.5) / filterScale);
                    var weight = distance < 1.0 ? 1.0 - distance : 0.0;
                    values[offset + k] = (float)weight;
                    total += weight;
                }

                for (var k = 0; k < count && total > 0; k++)
                {
                    values[offset + k] = (float)(values[offset + k] / total);
                }

                bounds[i] = (first, count, offset);
            }

            return new Weights(bounds, values);
        }
    }
}
