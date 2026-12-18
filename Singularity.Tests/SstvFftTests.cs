using System.Numerics;
using Singularity.Features.Sstv.Dsp;

namespace Singularity.Tests;

public class SstvFftTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(16)]
    [InlineData(64)]
    public void Forward_transform_matches_the_naive_DFT(int n)
    {
        var rng = new Random(n);
        var re = new double[n];
        var im = new double[n];
        for (int i = 0; i < n; i++)
        {
            re[i] = rng.NextDouble() - 0.5;
            im[i] = rng.NextDouble() - 0.5;
        }
        var expected = new Complex[n];
        for (int k = 0; k < n; k++)
        {
            var sum = Complex.Zero;
            for (int j = 0; j < n; j++)
                sum += new Complex(re[j], im[j]) * Complex.Exp(new Complex(0, -2 * Math.PI * j * k / n));
            expected[k] = sum;
        }

        Fft.Transform(re, im, inverse: false);

        for (int k = 0; k < n; k++)
        {
            Assert.Equal(expected[k].Real, re[k], 9);
            Assert.Equal(expected[k].Imaginary, im[k], 9);
        }
    }

    [Fact]
    public void Inverse_undoes_forward_on_a_block_larger_than_the_local_stage_size()
    {
        const int n = 1 << 16;
        var rng = new Random(1);
        var re = new double[n];
        var im = new double[n];
        for (int i = 0; i < n; i++)
        {
            re[i] = rng.NextDouble();
            im[i] = rng.NextDouble();
        }
        var re0 = (double[])re.Clone();
        var im0 = (double[])im.Clone();

        Fft.Transform(re, im, inverse: false);
        Fft.Transform(re, im, inverse: true);

        for (int i = 0; i < n; i++)
        {
            Assert.Equal(re0[i], re[i], 9);
            Assert.Equal(im0[i], im[i], 9);
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 8)]
    [InlineData(1024, 1024)]
    [InlineData(1025, 2048)]
    public void NextPowerOfTwo_rounds_up(int n, int expected) => Assert.Equal(expected, Fft.NextPowerOfTwo(n));

    [Fact]
    public void Non_power_of_two_lengths_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => Fft.Transform(new double[6], new double[6], inverse: false));
    }
}
