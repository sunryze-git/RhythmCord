namespace Singularity.Features.Sstv.Dsp;

/// <summary>In-place iterative radix-2 complex FFT on separate real and imaginary arrays.</summary>
internal static class Fft
{
    // Stages up to this block size run per block, so a block stays in cache.
    private const int LocalBlock = 1 << 12;
    private const int ParallelThreshold = 1 << 15;

    private static double[]? _cos;
    private static double[]? _sin;
    private static readonly object TableLock = new();

    public static int NextPowerOfTwo(int n)
    {
        int m = 1;
        while (m < n) m <<= 1;
        return m;
    }

    /// <summary>Forward is the usual e^-i transform; inverse is scaled by 1/n.</summary>
    public static void Transform(double[] re, double[] im, bool inverse)
    {
        int n = re.Length;
        if (im.Length != n || (n & (n - 1)) != 0)
            throw new ArgumentException("Length must be a power of two and equal for both arrays.");
        if (n == 1) return;

        // The inverse is the forward transform with the real and imaginary parts swapped.
        var (a, b) = inverse ? (im, re) : (re, im);
        Forward(a, b);
        if (inverse)
        {
            double scale = 1.0 / n;
            For(n, lo => { for (int i = lo.Start; i < lo.End; i++) { re[i] *= scale; im[i] *= scale; } });
        }
    }

    private static void Forward(double[] re, double[] im)
    {
        int n = re.Length;
        var (cos, sin) = Twiddles(n);
        BitReverse(re, im);

        int local = Math.Min(n, LocalBlock);
        if (n <= ParallelThreshold)
        {
            for (int start = 0; start < n; start += local)
                LocalStages(re, im, start, local, n, cos, sin);
        }
        else
        {
            Parallel.For(0, n / local, blk => LocalStages(re, im, blk * local, local, n, cos, sin));
        }

        for (int len = local << 1; len <= n; len <<= 1)
        {
            int half = len >> 1, stride = cos.Length * 2 / len;
            int l = len;
            For(n / 2, r =>
            {
                for (int b = r.Start; b < r.End; b++)
                {
                    int blockStart = b / half * l, j = b % half;
                    Butterfly(re, im, blockStart + j, blockStart + j + half, cos[j * stride], sin[j * stride]);
                }
            });
        }
    }

    private static void LocalStages(double[] re, double[] im, int start, int size, int n, double[] cos, double[] sin)
    {
        for (int len = 2; len <= size; len <<= 1)
        {
            int half = len >> 1, stride = cos.Length * 2 / len;
            for (int blockStart = start; blockStart < start + size; blockStart += len)
                for (int j = 0; j < half; j++)
                    Butterfly(re, im, blockStart + j, blockStart + j + half, cos[j * stride], sin[j * stride]);
        }
    }

    private static void Butterfly(double[] re, double[] im, int i, int k, double c, double s)
    {
        // Twiddle is e^-i*theta = c - i*s with c = cos, s = sin of the positive angle.
        double tr = re[k] * c + im[k] * s;
        double ti = im[k] * c - re[k] * s;
        re[k] = re[i] - tr;
        im[k] = im[i] - ti;
        re[i] += tr;
        im[i] += ti;
    }

    private static void BitReverse(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
    }

    private static (double[] Cos, double[] Sin) Twiddles(int n)
    {
        lock (TableLock)
        {
            // One table for the largest size seen serves every smaller size with a larger stride.
            if (_cos is null || _cos.Length * 2 < n)
            {
                int half = Math.Max(n / 2, 1);
                var c = new double[half];
                var s = new double[half];
                for (int k = 0; k < half; k++)
                {
                    double angle = 2 * Math.PI * k / n;
                    c[k] = Math.Cos(angle);
                    s[k] = Math.Sin(angle);
                }
                _cos = c;
                _sin = s;
            }
            return (_cos, _sin!);
        }
    }

    /// <summary>Runs <paramref name="body"/> over [0, count), in parallel chunks when large.</summary>
    internal static void For(int count, Action<(int Start, int End)> body)
    {
        if (count < ParallelThreshold)
        {
            body((0, count));
            return;
        }
        const int chunk = 1 << 14;
        Parallel.For(0, (count + chunk - 1) / chunk, c => body((c * chunk, Math.Min(count, (c + 1) * chunk))));
    }
}
