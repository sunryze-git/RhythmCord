namespace Singularity.Features.Sstv.Dsp;

/// <summary>FFT-based filters. Signals are zero-padded to a power of two and truncated back.</summary>
internal static class Spectral
{
    private const int Fs = SstvEncoder.SampleRate;

    /// <summary>Analytic signal of the part of <paramref name="sig"/> between <paramref name="lowHz"/> and <paramref name="highHz"/>.</summary>
    public static (double[] Re, double[] Im) AnalyticBand(float[] sig, double lowHz, double highHz)
    {
        int n = sig.Length, m = Fft.NextPowerOfTwo(n);
        var re = new double[m];
        var im = new double[m];
        for (int i = 0; i < n; i++) re[i] = sig[i];
        Fft.Transform(re, im, inverse: false);

        // Positive frequencies inside the band are doubled; everything else, including all negative bins, is dropped.
        int first = Math.Max((int)Math.Ceiling(lowHz * m / Fs), 0);
        int last = Math.Min((int)Math.Floor(highHz * m / Fs), m / 2 - 1);
        Array.Clear(re, 0, Math.Min(first, m));
        Array.Clear(im, 0, Math.Min(first, m));
        if (last + 1 < m)
        {
            Array.Clear(re, last + 1, m - last - 1);
            Array.Clear(im, last + 1, m - last - 1);
        }
        for (int k = first; k <= last; k++)
        {
            re[k] *= 2;
            im[k] *= 2;
        }
        Fft.Transform(re, im, inverse: true);
        return (Truncate(re, n), Truncate(im, n));
    }

    /// <summary>Full analytic signal (all positive frequencies).</summary>
    public static (double[] Re, double[] Im) Analytic(double[] sig)
    {
        int n = sig.Length, m = Fft.NextPowerOfTwo(n);
        var re = new double[m];
        var im = new double[m];
        Array.Copy(sig, re, n);
        Fft.Transform(re, im, inverse: false);
        for (int k = 0; k < m / 2; k++)
        {
            re[k] *= 2;
            im[k] *= 2;
        }
        Array.Clear(re, m / 2, m - m / 2);
        Array.Clear(im, m / 2, m - m / 2);
        Fft.Transform(re, im, inverse: true);
        return (Truncate(re, n), Truncate(im, n));
    }

    /// <summary>Keeps only frequencies from <paramref name="lowHz"/> to <paramref name="highHz"/>.</summary>
    public static double[] Bandpass(double[] sig, double lowHz, double highHz)
    {
        int n = sig.Length, m = Fft.NextPowerOfTwo(Math.Max(n, 2));
        var re = new double[m];
        var im = new double[m];
        Array.Copy(sig, re, n);
        Fft.Transform(re, im, inverse: false);
        for (int k = 0; k <= m / 2; k++)
        {
            double f = (double)k * Fs / m;
            if (f >= lowHz && f <= highHz) continue;
            re[k] = im[k] = 0;
            if (k > 0 && k < m / 2) re[m - k] = im[m - k] = 0;
        }
        Fft.Transform(re, im, inverse: true);
        return Truncate(re, n);
    }

    /// <summary>First <paramref name="n"/> samples of the linear convolution of x and h.</summary>
    public static double[] Convolve(double[] x, double[] h, int n)
    {
        int m = Fft.NextPowerOfTwo(x.Length + h.Length);
        // Two real inputs share one complex FFT: x in the real part, h in the imaginary part.
        var re = new double[m];
        var im = new double[m];
        Array.Copy(x, re, x.Length);
        Array.Copy(h, im, h.Length);
        Fft.Transform(re, im, inverse: false);
        for (int k = 0; k <= m / 2; k++)
        {
            int j = (m - k) & (m - 1);
            double zr = re[k], zi = im[k], wr = re[j], wi = im[j];
            // X[k] = (Z[k] + conj(Z[m-k])) / 2, H[k] = (Z[k] - conj(Z[m-k])) / 2i
            double xr = (zr + wr) / 2, xi = (zi - wi) / 2;
            double hr = (zi + wi) / 2, hi = (wr - zr) / 2;
            double yr = xr * hr - xi * hi, yi = xr * hi + xi * hr;
            re[k] = yr;
            im[k] = yi;
            re[j] = yr;
            im[j] = -yi;
        }
        Fft.Transform(re, im, inverse: true);
        return Truncate(re, n);
    }

    private static double[] Truncate(double[] a, int n) => a.Length == n ? a : a.AsSpan(0, n).ToArray();
}
