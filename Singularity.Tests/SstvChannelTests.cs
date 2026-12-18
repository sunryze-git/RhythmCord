using Singularity.Features.Sstv.Dsp;

namespace Singularity.Tests;

public class SstvChannelTests
{
    private static float[] Tone(int n)
    {
        var x = new float[n];
        for (int i = 0; i < n; i++)
            x[i] = 0.5f * MathF.Sin(2 * MathF.PI * 1700 * i / 44100f);
        return x;
    }

    [Theory]
    [InlineData(SstvSignal.Radio)]
    [InlineData(SstvSignal.Phone)]
    [InlineData(SstvSignal.Clean)]
    public void The_same_seed_gives_identical_output_and_another_seed_differs(SstvSignal signal)
    {
        var input = Tone(44100 * 2);
        var s = new SstvChannelSettings(signal, 10, 3);

        var a = SstvChannel.Apply(input, s, seed: 5);
        var b = SstvChannel.Apply(input, s, seed: 5);
        var c = SstvChannel.Apply(input, s, seed: 6);

        Assert.Equal(input.Length, a.Length);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Theory]
    [InlineData(SstvSignal.Radio)]
    [InlineData(SstvSignal.Phone)]
    [InlineData(SstvSignal.Clean)]
    public void Output_is_finite_and_within_full_scale(SstvSignal signal)
    {
        var output = SstvChannel.Apply(Tone(44100 * 2), new(signal, 10, 3), seed: 1);
        Assert.All(output, v => Assert.InRange(v, -1f, 1f));
        Assert.Contains(output, v => Math.Abs(v) > 0.05f);
    }

    [Fact]
    public void Input_is_not_modified()
    {
        var input = Tone(44100);
        var copy = (float[])input.Clone();
        SstvChannel.Apply(input, new(SstvSignal.Radio, 10, 3), seed: 1);
        Assert.Equal(copy, input);
    }

    [Fact]
    public void Positive_drift_shortens_the_audio_by_that_many_ppm()
    {
        var input = Tone(1_000_000);
        var output = SstvChannel.Apply(input, new(SstvSignal.Clean, 40, 0, DriftPpm: 5000), seed: 1);
        Assert.InRange(output.Length, 994_000, 995_100);
    }
}
