namespace NeonSift.Engine.Media;

/// <summary>Turns stored pixels the way the EXIF orientation value says they should be seen.</summary>
internal static class Orientation
{
    /// <summary>True for the four values that swap width and height.</summary>
    public static bool SwapsAxes(int orientation) => orientation is >= 5 and <= 8;

    /// <summary>Returns upright pixels. Values outside 2..8 mean "as stored".</summary>
    public static PixelBuffer Apply(PixelBuffer stored, int orientation)
    {
        if (orientation is < 2 or > 8)
        {
            return stored;
        }

        int w = stored.Width, h = stored.Height;
        var swap = SwapsAxes(orientation);
        int outW = swap ? h : w, outH = swap ? w : h;
        var source = stored.Bgr;
        var result = new byte[outW * outH * 3];

        for (var y = 0; y < outH; y++)
        {
            for (var x = 0; x < outW; x++)
            {
                // Where in the stored image the upright pixel (x, y) comes from.
                var (sx, sy) = orientation switch
                {
                    2 => (w - 1 - x, y),             // mirrored left to right
                    3 => (w - 1 - x, h - 1 - y),     // upside down
                    4 => (x, h - 1 - y),             // mirrored top to bottom
                    5 => (y, x),                     // mirrored, then turned
                    6 => (y, h - 1 - x),             // camera turned: rotate a quarter turn clockwise
                    7 => (w - 1 - y, h - 1 - x),
                    _ => (w - 1 - y, x),             // 8: rotate a quarter turn counter-clockwise
                };

                var from = ((sy * w) + sx) * 3;
                var to = ((y * outW) + x) * 3;
                result[to] = source[from];
                result[to + 1] = source[from + 1];
                result[to + 2] = source[from + 2];
            }
        }

        return new PixelBuffer(outW, outH, result);
    }
}
