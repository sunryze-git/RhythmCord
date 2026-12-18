namespace Singularity.Features.Sstv.Dsp;

/// <summary>One scan on the transmission timeline.</summary>
public sealed record SstvScan(int Line, int Component, double Start, double Seconds, int Pixels);

/// <param name="Audio">Mono samples in -0.5..0.5.</param>
/// <param name="Scans">Every scan, in transmission order.</param>
/// <param name="LineStarts">Start time (seconds) of each line's sync pulse.</param>
public sealed record SstvTransmission(float[] Audio, int SampleRate, IReadOnlyList<SstvScan> Scans, double[] LineStarts)
{
    public double Seconds => Audio.Length / (double)SampleRate;
}

public static class SstvEncoder
{
    public const int SampleRate = 44100;
    private const double Amplitude = 0.5;

    /// <param name="rgb">RGB24, row-major, exactly Width x Height x 3 bytes.</param>
    public static SstvTransmission Encode(SstvMode mode, ReadOnlySpan<byte> rgb)
    {
        if (rgb.Length != mode.Width * mode.Height * 3)
            throw new ArgumentException($"Expected {mode.Width * mode.Height * 3} bytes of RGB24.", nameof(rgb));

        var planes = mode.Planes(rgb);
        var tones = new List<(double Hz, double Seconds)>();
        double t = 0;
        foreach (var (hz, seconds) in VisHeader(mode.VisCode))
        {
            tones.Add((hz, seconds));
            t += seconds;
        }

        var scans = new List<SstvScan>();
        var lineStarts = new double[mode.Height];
        for (int y = 0; y < mode.Height; y++)
        {
            lineStarts[y] = t;
            foreach (var seg in mode.Line(y))
            {
                if (!seg.IsScan)
                {
                    tones.Add((seg.Frequency, seg.Seconds));
                    t += seg.Seconds;
                    continue;
                }
                scans.Add(new SstvScan(y, seg.Component, t, seg.Seconds, seg.Pixels));
                int step = mode.Width / seg.Pixels;
                double per = seg.Seconds / seg.Pixels;
                for (int x = 0; x < seg.Pixels; x++)
                    tones.Add((1500 + 800 * planes[seg.Component][y * mode.Width + x * step] / 255, per));
                t += seg.Seconds;
            }
        }

        // Place each tone on the exact sample grid (cumulative time rounded) so timing never drifts.
        double clock = 0;
        foreach (var (_, seconds) in tones) clock += seconds;
        var audio = new float[(int)Math.Round(clock * SampleRate, MidpointRounding.ToEven)];
        clock = 0;
        int start = 0;
        double phase = 0;
        foreach (var (hz, seconds) in tones)
        {
            clock += seconds;
            int end = Math.Min((int)Math.Round(clock * SampleRate, MidpointRounding.ToEven), audio.Length);
            double step = 2 * Math.PI * hz / SampleRate;
            for (int i = start; i < end; i++)
            {
                phase += step;
                audio[i] = (float)(Amplitude * Math.Sin(phase));
            }
            start = end;
            if (phase > 1e6) phase %= 2 * Math.PI;
        }
        return new SstvTransmission(audio, SampleRate, scans, lineStarts);
    }

    private static IEnumerable<(double Hz, double Seconds)> VisHeader(int code)
    {
        yield return (1900, 0.3);
        yield return (1200, 0.01);
        yield return (1900, 0.3);
        yield return (1200, 0.03);
        int parity = 0;
        for (int i = 0; i < 7; i++) parity += (code >> i) & 1;
        for (int i = 0; i < 7; i++) yield return (((code >> i) & 1) != 0 ? 1100 : 1300, 0.03);
        yield return (parity % 2 != 0 ? 1100 : 1300, 0.03);
        yield return (1200, 0.03);
    }
}
