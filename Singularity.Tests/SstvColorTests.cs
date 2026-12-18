using Singularity.Features.Sstv.Dsp;

namespace Singularity.Tests;

public class SstvColorTests
{
    [Theory]
    [InlineData(255, 255, 255, 255, 128, 128)]
    [InlineData(0, 0, 0, 0, 128, 128)]
    [InlineData(255, 0, 0, 76, 85, 255)]
    [InlineData(0, 0, 255, 29, 255, 107)]
    public void RGB_converts_to_full_range_BT601_YCbCr(int r, int g, int b, int y, int cb, int cr)
    {
        SstvColor.RgbToYCbCr((byte)r, (byte)g, (byte)b, out var yy, out var cc, out var rr);
        Assert.Equal((y, cb, cr), ((int)yy, (int)cc, (int)rr));
    }

    [Fact]
    public void YCbCr_converts_back_to_within_two_levels()
    {
        for (int r = 0; r < 256; r += 51)
            for (int g = 0; g < 256; g += 51)
                for (int b = 0; b < 256; b += 51)
                {
                    SstvColor.RgbToYCbCr((byte)r, (byte)g, (byte)b, out var y, out var cb, out var cr);
                    SstvColor.YCbCrToRgb(y, cb, cr, out var r2, out var g2, out var b2);
                    Assert.InRange(Math.Abs(r - r2), 0, 2);
                    Assert.InRange(Math.Abs(g - g2), 0, 2);
                    Assert.InRange(Math.Abs(b - b2), 0, 2);
                }
    }

    [Fact]
    public void Out_of_gamut_YCbCr_is_clamped()
    {
        SstvColor.YCbCrToRgb(255, 128, 255, out var high, out _, out _);
        SstvColor.YCbCrToRgb(0, 128, 0, out var low, out _, out _);
        Assert.Equal(255, high);
        Assert.Equal(0, low);
    }
}
