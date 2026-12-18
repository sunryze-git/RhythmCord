using Singularity.Features.Sstv.Dsp;

namespace Singularity.Tests;

public class SstvTransmissionTests
{
    private const double VisSeconds = 0.3 + 0.01 + 0.3 + 0.03 + 9 * 0.03;

    [Theory]
    [InlineData(SstvModeKind.Robot36, 36.9)]
    [InlineData(SstvModeKind.Martin1, 115.2)]
    public void Audio_length_matches_the_mode_within_one_line(SstvModeKind kind, double seconds)
    {
        var mode = SstvMode.Get(kind);
        var tx = SstvEncoder.Encode(mode, SstvTestImages.Make(mode));
        double line = tx.LineStarts[1] - tx.LineStarts[0];

        Assert.Equal(44100, tx.SampleRate);
        Assert.InRange(Math.Abs(tx.Audio.Length / (double)tx.SampleRate - seconds), 0, line);
        Assert.Equal(mode.Height, tx.LineStarts.Length);
    }

    [Theory]
    [InlineData(SstvModeKind.Robot36)]
    [InlineData(SstvModeKind.Martin1)]
    public void Line_ready_times_are_monotonic_start_after_the_header_and_end_with_the_last_line(SstvModeKind kind)
    {
        var mode = SstvMode.Get(kind);
        var tx = SstvEncoder.Encode(mode, new byte[mode.Width * mode.Height * 3]);

        var ready = SstvDecoder.LineReadyTimes(mode, tx);

        Assert.Equal(mode.Height, ready.Length);
        Assert.True(ready[0] > VisSeconds);
        for (int y = 1; y < ready.Length; y++)
            Assert.True(ready[y] >= ready[y - 1], $"line {y}");
        Assert.InRange(Math.Abs(tx.Audio.Length / (double)tx.SampleRate - ready[^1]), 0, 0.001);
    }

    [Fact]
    public void Robot36_lines_in_a_pair_become_ready_together()
    {
        var mode = SstvMode.Get(SstvModeKind.Robot36);
        var tx = SstvEncoder.Encode(mode, new byte[mode.Width * mode.Height * 3]);
        var ready = SstvDecoder.LineReadyTimes(mode, tx);
        Assert.Equal(ready[0], ready[1]);
        Assert.True(ready[2] > ready[1]);
    }

    [Fact]
    public void Encoded_audio_stays_within_half_amplitude()
    {
        var mode = SstvMode.Get(SstvModeKind.Robot36);
        var tx = SstvEncoder.Encode(mode, SstvTestImages.Make(mode));
        Assert.InRange(tx.Audio.Max(), 0.49f, 0.5f);
        Assert.InRange(tx.Audio.Min(), -0.5f, -0.49f);
    }

    [Fact]
    public void Wrong_image_size_is_rejected()
    {
        var mode = SstvMode.Get(SstvModeKind.Robot36);
        Assert.Throws<ArgumentException>(() => SstvEncoder.Encode(mode, new byte[10]));
    }
}
