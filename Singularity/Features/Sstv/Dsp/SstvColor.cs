namespace Singularity.Features.Sstv.Dsp;

/// <summary>Full-range (JPEG, ITU-R BT.601) YCbCr, as used by PIL.</summary>
internal static class SstvColor
{
    public static void RgbToYCbCr(byte r, byte g, byte b, out byte y, out byte cb, out byte cr)
    {
        y = Clamp(0.299 * r + 0.587 * g + 0.114 * b);
        cb = Clamp(128 - 0.168736 * r - 0.331264 * g + 0.5 * b);
        cr = Clamp(128 + 0.5 * r - 0.418688 * g - 0.081312 * b);
    }

    public static void YCbCrToRgb(byte y, byte cb, byte cr, out byte r, out byte g, out byte b)
    {
        double u = cb - 128, v = cr - 128;
        r = Clamp(y + 1.402 * v);
        g = Clamp(y - 0.344136 * u - 0.714136 * v);
        b = Clamp(y + 1.772 * u);
    }

    private static byte Clamp(double v) => (byte)Math.Clamp(Math.Round(v, MidpointRounding.AwayFromZero), 0, 255);
}
