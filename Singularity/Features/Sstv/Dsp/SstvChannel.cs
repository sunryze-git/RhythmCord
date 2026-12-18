namespace Singularity.Features.Sstv.Dsp;

/// <summary>Plain hiss, shortwave radio, or a phone recording a speaker.</summary>
public enum SstvSignal { Radio, Phone, Clean }

/// <param name="SnrDb">Noise level in dB; lower is noisier.</param>
/// <param name="CracklePerSecond">Static clicks per second.</param>
/// <param name="DriftPpm">Clock mismatch in parts per million; slants the image.</param>
public sealed record SstvChannelSettings(SstvSignal Signal, double SnrDb, double CracklePerSecond, double DriftPpm = 0);

public static class SstvChannel
{
    private const int Fs = SstvEncoder.SampleRate;

    /// <summary>Returns the received audio, clipped to -1..1. The same seed gives the same output.</summary>
    public static float[] Apply(float[] clean, SstvChannelSettings settings, int seed)
    {
        var rng = new SstvRandom(seed);
        var sig = Resample(clean, settings.DriftPpm);
        double[] outSig = settings.Signal switch
        {
            SstvSignal.Radio => Radio(sig, settings.SnrDb, settings.CracklePerSecond, rng),
            SstvSignal.Phone => Phone(sig, settings.SnrDb, settings.CracklePerSecond, rng),
            SstvSignal.Clean => Awgn(sig, settings.SnrDb, settings.CracklePerSecond, rng),
            _ => throw new ArgumentOutOfRangeException(nameof(settings)),
        };
        var result = new float[outSig.Length];
        for (int i = 0; i < result.Length; i++) result[i] = (float)Math.Clamp(outSig[i], -1, 1);
        return result;
    }

    private static double[] Resample(float[] clean, double driftPpm)
    {
        int n = clean.Length;
        if (driftPpm == 0)
        {
            var copy = new double[n];
            for (int i = 0; i < n; i++) copy[i] = clean[i];
            return copy;
        }
        double ratio = 1 + driftPpm * 1e-6;
        var sig = new double[(int)(n / ratio)];
        for (int i = 0; i < sig.Length; i++)
        {
            double src = i * ratio;
            int j = Math.Min((int)src, n - 1);
            int j2 = Math.Min(j + 1, n - 1);
            sig[i] = clean[j] + (clean[j2] - clean[j]) * (src - j);
        }
        return sig;
    }

    private static double Rms(double[] a)
    {
        double sum = 0;
        foreach (var v in a) sum += v * v;
        return Math.Sqrt(sum / a.Length);
    }

    /// <summary>Smooth random process with about rateHz changes per second, unit RMS (real or complex).</summary>
    private static (double[] Re, double[]? Im) Wander(int n, double rateHz, SstvRandom rng, bool complex = false)
    {
        int k = Math.Max((int)((double)n / Fs * rateHz) + 2, 2);
        var pr = rng.Normals(k);
        var pi = complex ? rng.Normals(k) : null;
        var re = new double[n];
        var im = complex ? new double[n] : null;
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            double x = n > 1 ? (double)i * (k - 1) / (n - 1) : 0;
            int j = Math.Min((int)x, k - 2);
            double f = x - j;
            re[i] = pr[j] + (pr[j + 1] - pr[j]) * f;
            sum += re[i] * re[i];
            if (im is not null)
            {
                im[i] = pi![j] + (pi[j + 1] - pi[j]) * f;
                sum += im[i] * im[i];
            }
        }
        double norm = 1 / Math.Sqrt(sum / n);
        for (int i = 0; i < n; i++)
        {
            re[i] *= norm;
            if (im is not null) im[i] *= norm;
        }
        return (re, im);
    }

    private static (double[] Re, double[] Im) Rician(int n, double kFactor, double dopplerHz, SstvRandom rng)
    {
        double los = Math.Sqrt(kFactor / (kFactor + 1)), scatter = Math.Sqrt(1 / (kFactor + 1));
        var (re, im) = Wander(n, dopplerHz, rng, complex: true);
        for (int i = 0; i < n; i++)
        {
            re[i] = los + scatter * re[i];
            im![i] *= scatter;
        }
        return (re, im!);
    }

    /// <summary>Peak-follower AGC: fast attack, slow release, so the hiss swells in fades.</summary>
    private static double[] Agc(double[] sig, double attack = 0.01, double release = 0.4, double target = 0.3)
    {
        int n = sig.Length, blk = (int)(Fs * 0.005), blocks = n / blk;
        if (blocks == 0) return sig;
        var peaks = new double[blocks];
        for (int b = 0; b < blocks; b++)
        {
            double peak = 0;
            for (int i = b * blk; i < (b + 1) * blk; i++) peak = Math.Max(peak, Math.Abs(sig[i]));
            peaks[b] = peak;
        }
        double level = 1e-6;
        for (int i = 0; i < Math.Min(20, blocks); i++) level += peaks[i] / Math.Min(20, blocks);
        double up = 1 - Math.Exp(-0.005 / attack), down = 1 - Math.Exp(-0.005 / release);
        var gains = new double[blocks];
        for (int b = 0; b < blocks; b++)
        {
            level += (peaks[b] - level) * (peaks[b] > level ? up : down);
            gains[b] = target / Math.Max(level, 1e-4);
        }
        // Linear interpolation between block centres, held constant beyond the first and last.
        var result = new double[n];
        for (int i = 0; i < n; i++)
        {
            double pos = (i - blk / 2.0) / blk;
            double gain;
            if (pos <= 0) gain = gains[0];
            else if (pos >= blocks - 1) gain = gains[^1];
            else
            {
                int j = (int)pos;
                gain = gains[j] + (gains[j + 1] - gains[j]) * (pos - j);
            }
            result[i] = sig[i] * gain;
        }
        return result;
    }

    /// <summary>Atmospheric noise: short clicks plus the odd long lightning crash.</summary>
    private static double[] StaticCrackle(int n, double rate, double level, SstvRandom rng)
    {
        var output = new double[n];
        int count = rng.Poisson(rate * n / Fs);
        for (int c = 0; c < count; c++)
        {
            bool isLong = rng.Uniform() < 0.08;
            int len = Math.Max((int)(Fs * (isLong ? rng.Uniform(0.05, 0.4) : rng.Uniform(0.0003, 0.006))), 1);
            int at = rng.Integer(0, Math.Max(n - len, 1));
            double gain = level * rng.Exponential(isLong ? 2 : 4);
            int end = Math.Min(at + len, n);
            for (int i = at; i < end; i++)
                output[i] += rng.Normal() * Math.Exp(-(i - at) / (len / 3.0)) * gain;
        }
        return output;
    }

    /// <summary>A neighbouring carrier that comes and goes, drifting slowly.</summary>
    private static double[] Heterodyne(int n, SstvRandom rng)
    {
        double centre = rng.Uniform(600, 2600);
        var drift = Wander(n, 0.1, rng).Re;
        var gate = Wander(n, 0.05, rng).Re;
        var output = new double[n];
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            phase += 2 * Math.PI * (centre + 80 * drift[i]) / Fs;
            output[i] = Math.Sin(phase) * Math.Clamp(gate[i] * 2 - 0.5, 0, 1);
        }
        return output;
    }

    private static double[] Awgn(double[] sig, double snrDb, double crackle, SstvRandom rng)
    {
        int n = sig.Length;
        double noiseRms = Rms(sig) / Math.Pow(10, snrDb / 20);
        var output = new double[n];
        for (int i = 0; i < n; i++) output[i] = sig[i] + rng.Normal(0, noiseRms);
        var clicks = StaticCrackle(n, crackle, noiseRms, rng);
        for (int i = 0; i < n; i++) output[i] += clicks[i];
        return output;
    }

    /// <summary>Shortwave SSB: mistuning, two-path fading, QRN, QRM, receiver AGC.</summary>
    private static double[] Radio(double[] sig, double snrDb, double crackle, SstvRandom rng)
    {
        int n = sig.Length;
        var (ar, ai) = Spectral.Analytic(sig);

        // Mistuning and VFO drift.
        var wobble = Wander(n, 0.03, rng).Re;
        double offset = rng.Uniform(-25, 25), phase = 0;
        for (int i = 0; i < n; i++)
        {
            phase += 2 * Math.PI * (offset + 6 * wobble[i]) / Fs;
            double c = Math.Cos(phase), s = Math.Sin(phase);
            (ar[i], ai[i]) = (ar[i] * c - ai[i] * s, ar[i] * s + ai[i] * c);
        }

        int delay = Math.Max((int)(Fs * rng.Uniform(0.3e-3, 1.5e-3)), 1);
        var (r1r, r1i) = Rician(n, 3, 0.3, rng);
        var (r2r, r2i) = Rician(n, 0.5, 0.6, rng);
        // rx = a * r1 + 0.25 * echo * r2, in place from the end so a[i - delay] is still the original.
        for (int i = n - 1; i >= 0; i--)
        {
            double xr = ar[i] * r1r[i] - ai[i] * r1i[i], xi = ar[i] * r1i[i] + ai[i] * r1r[i];
            if (i >= delay)
            {
                double er = ar[i - delay], ei = ai[i - delay];
                xr += 0.25 * (er * r2r[i] - ei * r2i[i]);
                xi += 0.25 * (er * r2i[i] + ei * r2r[i]);
            }
            ar[i] = xr;
            ai[i] = xi;
        }

        double noiseRms = Rms(sig) / Math.Pow(10, snrDb / 20);
        var hissDepth = Wander(n, 0.1, rng).Re;
        var clicks = StaticCrackle(n, crackle, noiseRms, rng);
        var output = ar; // the real part of the received signal carries on as the output
        for (int i = 0; i < n; i++)
            output[i] += rng.Normal(0, noiseRms) * (1 + 0.3 * hissDepth[i]) + clicks[i];
        var whistle = Heterodyne(n, rng);
        for (int i = 0; i < n; i++) output[i] += 0.25 * noiseRms * whistle[i];

        output = Spectral.Bandpass(output, 300, 2700);
        var levelled = Agc(output);
        for (int i = 0; i < n; i++) levelled[i] = Math.Tanh(1.5 * levelled[i]) / 1.5;
        return levelled;
    }

    /// <summary>Direct sound plus a decaying tail drrDb quieter (phone held near the speaker).</summary>
    private static double[] RoomImpulse(SstvRandom rng, double rt60 = 0.2, double drrDb = 22)
    {
        int len = (int)(Fs * rt60);
        var tail = new double[len];
        for (int i = 0; i < len; i++) tail[i] = rng.Normal() * Math.Exp(-6.9 * i / len);
        tail = Spectral.Bandpass(tail, 200, 5000);
        Array.Clear(tail, 0, Math.Min((int)(Fs * 0.003), len)); // first reflection arrives a few ms late
        double energy = 0;
        foreach (var v in tail) energy += v * v;
        double scale = Math.Pow(10, -drrDb / 20) / Math.Sqrt(energy);
        for (int i = 0; i < len; i++) tail[i] *= scale;
        tail[0] = 1;
        return tail;
    }

    /// <summary>Played from a small speaker and recorded on a phone across a room.</summary>
    private static double[] Phone(double[] sig, double snrDb, double crackle, SstvRandom rng)
    {
        int n = sig.Length;
        var spk = Spectral.Bandpass(sig, 450, 6000);
        var movement = Wander(n, 0.5, rng).Re; // hand and head moving
        for (int i = 0; i < n; i++) spk[i] = Math.Tanh(2.2 * spk[i]) / 2.2 * (1 + 0.15 * movement[i]);

        var rev = Spectral.Convolve(spk, RoomImpulse(rng), n);
        double noiseRms = Rms(rev) / Math.Pow(10, snrDb / 20);

        var room = new double[n]; // rumble-heavy room noise
        double walk = 0, mean = 0;
        for (int i = 0; i < n; i++) mean += room[i] = walk += rng.Normal();
        mean /= n;
        for (int i = 0; i < n; i++) room[i] -= mean;
        room = Spectral.Bandpass(room, 60, 8000);
        double roomScale = noiseRms / Rms(room);

        var clicks = StaticCrackle(n, crackle * 0.2, noiseRms, rng); // handling bumps
        var output = rev;
        for (int i = 0; i < n; i++)
            output[i] += room[i] * roomScale + rng.Normal(0, noiseRms * 0.3) + clicks[i];
        output = Spectral.Bandpass(output, 100, 8000);
        var levelled = Agc(output, attack: 0.05, release: 1.5, target: 0.4);
        for (int i = 0; i < n; i++) levelled[i] = Math.Clamp(levelled[i], -0.98, 0.98);
        return levelled;
    }
}
