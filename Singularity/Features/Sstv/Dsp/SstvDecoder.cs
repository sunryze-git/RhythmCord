namespace Singularity.Features.Sstv.Dsp;

public static class SstvDecoder
{
    private const int Fs = SstvEncoder.SampleRate;

    /// <summary>Demodulates each scan; with <paramref name="trackSync"/> line timing follows the received sync pulses.</summary>
    public static byte[] Decode(SstvMode mode, SstvTransmission tx, float[] received, bool trackSync = true)
    {
        var freq = InstantaneousFrequency(received);
        var offsets = trackSync ? TrackSync(mode, freq, tx.LineStarts) : new double[mode.Height];

        var csum = new double[freq.Length + 1];
        for (int i = 0; i < freq.Length; i++) csum[i + 1] = csum[i] + freq[i];

        var planes = new double[3][];
        for (int c = 0; c < planes.Length; c++) planes[c] = new double[mode.Width * mode.Height];

        foreach (var scan in tx.Scans)
        {
            double t = scan.Start + offsets[scan.Line];
            var plane = planes[scan.Component];
            int prev = Bound(t * Fs, freq.Length);
            for (int x = 0; x < scan.Pixels; x++)
            {
                int next = Bound((t + (x + 1) * scan.Seconds / scan.Pixels) * Fs, freq.Length);
                double mean = (csum[next] - csum[prev]) / Math.Max(next - prev, 1);
                plane[scan.Line * mode.Width + x] = Math.Clamp((mean - 1500) / 800 * 255, 0, 255);
                prev = next;
            }
        }
        return mode.ToRgb(planes);
    }

    /// <summary>For each line, the time in seconds after which every scan it depends on has been received.</summary>
    public static double[] LineReadyTimes(SstvMode mode, SstvTransmission tx)
    {
        var scanEnd = new double[mode.Height];
        foreach (var s in tx.Scans)
            scanEnd[s.Line] = Math.Max(scanEnd[s.Line], s.Start + s.Seconds);
        var ready = new double[mode.Height];
        for (int y = 0; y < ready.Length; y++)
            ready[y] = mode.LinesNeeded(y).Max(l => scanEnd[l]);
        for (int y = 1; y < ready.Length; y++)
            ready[y] = Math.Max(ready[y], ready[y - 1]);
        return ready;
    }

    // Python's astype(int) truncates toward zero, then the result is clipped into [0, length].
    private static int Bound(double sample, int length) => (int)Math.Clamp(Math.Truncate(sample), 0, length);

    /// <summary>Instantaneous frequency (Hz) of the 1-2.5 kHz band via an FFT Hilbert transform.</summary>
    internal static double[] InstantaneousFrequency(float[] sig)
    {
        int n = sig.Length;
        var (re, im) = Spectral.AnalyticBand(sig, 1000, 2500);
        var freq = new double[n];
        for (int i = 0; i < n - 1; i++)
        {
            // angle(a[i+1] * conj(a[i]))
            double pr = re[i + 1] * re[i] + im[i + 1] * im[i];
            double pi = im[i + 1] * re[i] - re[i + 1] * im[i];
            freq[i] = Math.Atan2(pi, pr) * Fs / (2 * Math.PI);
        }
        if (n > 1) freq[n - 1] = freq[n - 2];
        return freq;
    }

    /// <summary>
    /// Per-line timing offsets from finding each 1200 Hz sync pulse near where it should be. Like a
    /// real receiver, noise can fool it and shift a line sideways.
    /// </summary>
    internal static double[] TrackSync(SstvMode mode, double[] freq, double[] lineStarts, double window = 4e-3)
    {
        int syncLen = (int)(mode.SyncSeconds * Fs);
        var sums = new int[freq.Length + 1];
        for (int i = 0; i < freq.Length; i++) sums[i + 1] = sums[i] + (Math.Abs(freq[i] - 1200) < 150 ? 1 : 0);
        int win = (int)(window * Fs);
        var offsets = new double[lineStarts.Length];
        int off = 0;
        for (int y = 0; y < lineStarts.Length; y++)
        {
            double t = lineStarts[y];
            int c = (int)(t * Fs) + off;
            int lo = Math.Max(c - win, 0), hi = Math.Min(c + win, freq.Length - syncLen);
            int best = -1, bestSum = -1;
            for (int cand = lo; cand < hi; cand++)
            {
                int sum = sums[cand + syncLen] - sums[cand];
                if (sum > bestSum) (best, bestSum) = (cand, sum);
            }
            if (best >= 0 && (double)bestSum / syncLen > 0.6)
                off = (int)(best - t * Fs);
            offsets[y] = off / (double)Fs;
        }
        return offsets;
    }
}
