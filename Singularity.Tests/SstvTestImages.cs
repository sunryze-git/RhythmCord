using Singularity.Features.Sstv.Dsp;

namespace Singularity.Tests;

internal static class SstvTestImages
{
    /// <summary>Gradients, colour bars and a few sharp edges, RGB24 row-major.</summary>
    public static byte[] Make(SstvMode mode)
    {
        int w = mode.Width, h = mode.Height;
        var rgb = new byte[w * h * 3];
        (byte, byte, byte)[] bars =
        [
            (255, 255, 255), (255, 255, 0), (0, 255, 255), (0, 255, 0),
            (255, 0, 255), (255, 0, 0), (0, 0, 255), (0, 0, 0),
        ];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte r = (byte)(x * 255 / (w - 1));
                byte g = (byte)(y * 255 / (h - 1));
                byte b = (byte)(128 + 100 * Math.Sin(x / 25.0) * Math.Cos(y / 30.0));
                if (y >= h / 3 && y < h / 3 + 40)
                    (r, g, b) = bars[x * bars.Length / w];
                else if (y >= 2 * h / 3 && y < 2 * h / 3 + 30 && (x / 8) % 2 == 0)
                    (r, g, b) = (255, 255, 255);
                else if (x >= 40 && x < 100 && y >= 20 && y < 60)
                    (r, g, b) = (240, 20, 20);
                int i = (y * w + x) * 3;
                rgb[i] = r;
                rgb[i + 1] = g;
                rgb[i + 2] = b;
            }
        }
        return rgb;
    }

    public static double MeanAbsError(byte[] a, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        long sum = 0;
        for (int i = 0; i < a.Length; i++)
            sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }
}
