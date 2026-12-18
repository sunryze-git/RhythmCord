namespace Singularity.Features.Sstv.Dsp;

/// <summary>Seeded random draws for the channel models.</summary>
internal sealed class SstvRandom(int seed)
{
    private readonly Random _rng = new(seed);
    private double? _spare;

    public double Uniform() => _rng.NextDouble();

    public double Uniform(double low, double high) => low + (high - low) * _rng.NextDouble();

    /// <summary>Integer in [low, high).</summary>
    public int Integer(int low, int high) => _rng.Next(low, high);

    public double Normal()
    {
        if (_spare is { } s)
        {
            _spare = null;
            return s;
        }
        double u1 = 1 - _rng.NextDouble(), u2 = _rng.NextDouble();
        double r = Math.Sqrt(-2 * Math.Log(u1));
        _spare = r * Math.Sin(2 * Math.PI * u2);
        return r * Math.Cos(2 * Math.PI * u2);
    }

    public double Normal(double mean, double sd) => mean + sd * Normal();

    public double Exponential(double scale) => -scale * Math.Log(1 - _rng.NextDouble());

    public int Poisson(double lambda)
    {
        // A sum of Poissons is Poisson, so split large rates into pieces Knuth's method handles.
        int total = 0;
        while (lambda > 0)
        {
            double piece = Math.Min(lambda, 30);
            lambda -= piece;
            double limit = Math.Exp(-piece), p = 1;
            int k = 0;
            do
            {
                k++;
                p *= _rng.NextDouble();
            } while (p > limit);
            total += k - 1;
        }
        return total;
    }

    public double[] Normals(int n)
    {
        var a = new double[n];
        for (int i = 0; i < n; i++) a[i] = Normal();
        return a;
    }
}
