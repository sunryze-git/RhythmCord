namespace Singularity.Features.Sstv.Dsp;

public enum SstvModeKind { Robot36, Martin1 }

/// <summary>One piece of a line: a steady tone, or a scan of <see cref="Pixels"/> pixels of one colour component.</summary>
internal readonly record struct SstvSegment(double Frequency, double Seconds, int Component = -1, int Pixels = 0)
{
    public bool IsScan => Component >= 0;

    public static SstvSegment Tone(double hz, double seconds) => new(hz, seconds);

    public static SstvSegment Scan(int component, double seconds, int pixels) => new(0, seconds, component, pixels);
}

/// <summary>An SSTV mode: line layout, VIS code and the conversion between RGB and the transmitted components.</summary>
public abstract class SstvMode
{
    public abstract string Name { get; }
    public abstract int Width { get; }
    public abstract int Height { get; }
    internal abstract int VisCode { get; }

    internal abstract IReadOnlyList<SstvSegment> Line(int y);

    /// <summary>Lines whose scans must all be received before line <paramref name="y"/> can be shown.</summary>
    internal abstract int[] LinesNeeded(int y);

    /// <summary>Transmitted component planes (row-major Width x Height) for an RGB24 image.</summary>
    internal abstract double[][] Planes(ReadOnlySpan<byte> rgb);

    /// <summary>RGB24 image from decoded component planes holding 0..255 values.</summary>
    internal abstract byte[] ToRgb(double[][] planes);

    internal double SyncSeconds => Line(0)[0].Seconds;

    public static SstvMode Get(SstvModeKind kind) => kind switch
    {
        SstvModeKind.Robot36 => Robot36.Instance,
        SstvModeKind.Martin1 => Martin1.Instance,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private sealed class Martin1 : SstvMode
    {
        public static readonly Martin1 Instance = new();
        private const double Sync = 4.862e-3, Porch = 0.572e-3, Sep = 0.572e-3, Scan = 146.432e-3;
        // Components: 0 = R, 1 = G, 2 = B; the scans go G, B, R.
        private readonly SstvSegment[] _line =
        [
            SstvSegment.Tone(1200, Sync), SstvSegment.Tone(1500, Porch),
            SstvSegment.Scan(1, Scan, 320), SstvSegment.Tone(1500, Sep),
            SstvSegment.Scan(2, Scan, 320), SstvSegment.Tone(1500, Sep),
            SstvSegment.Scan(0, Scan, 320), SstvSegment.Tone(1500, Sep),
        ];

        public override string Name => "Martin M1";
        public override int Width => 320;
        public override int Height => 256;
        internal override int VisCode => 44;
        internal override IReadOnlyList<SstvSegment> Line(int y) => _line;
        internal override int[] LinesNeeded(int y) => [y];

        internal override double[][] Planes(ReadOnlySpan<byte> rgb)
        {
            var planes = new double[3][];
            for (int c = 0; c < 3; c++)
            {
                var p = planes[c] = new double[Width * Height];
                for (int i = 0; i < p.Length; i++) p[i] = rgb[i * 3 + c];
            }
            return planes;
        }

        internal override byte[] ToRgb(double[][] planes)
        {
            var rgb = new byte[Width * Height * 3];
            for (int c = 0; c < 3; c++)
                for (int i = 0; i < Width * Height; i++)
                    rgb[i * 3 + c] = (byte)planes[c][i];
            return rgb;
        }
    }

    /// <summary>Y on every line; even lines carry R-Y and odd lines B-Y for the line pair.</summary>
    private sealed class Robot36 : SstvMode
    {
        public static readonly Robot36 Instance = new();
        // Components: 0 = Y, 1 = Cb, 2 = Cr.
        private readonly SstvSegment[] _even = BuildLine(even: true), _odd = BuildLine(even: false);

        public override string Name => "Robot 36";
        public override int Width => 320;
        public override int Height => 240;
        internal override int VisCode => 8;
        internal override IReadOnlyList<SstvSegment> Line(int y) => (y & 1) == 0 ? _even : _odd;
        internal override int[] LinesNeeded(int y) => [y & ~1, y | 1];

        private static SstvSegment[] BuildLine(bool even) =>
        [
            SstvSegment.Tone(1200, 9e-3), SstvSegment.Tone(1500, 3e-3),
            SstvSegment.Scan(0, 88e-3, 320),
            SstvSegment.Tone(even ? 1500 : 2300, 4.5e-3), SstvSegment.Tone(1900, 1.5e-3),
            SstvSegment.Scan(even ? 2 : 1, 44e-3, 160),
        ];

        internal override double[][] Planes(ReadOnlySpan<byte> rgb)
        {
            int w = Width, h = Height;
            var y = new double[w * h];
            var cb = new double[w * h];
            var cr = new double[w * h];
            var ycc = new byte[w * h * 3];
            for (int i = 0; i < w * h; i++)
            {
                SstvColor.RgbToYCbCr(rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2], out var yy, out var b, out var r);
                y[i] = yy;
                ycc[i * 3 + 1] = b;
                ycc[i * 3 + 2] = r;
            }
            // Chroma: mean over each 2x2 block, sent at half width and repeated back to full size.
            for (int by = 0; by < h; by += 2)
                for (int bx = 0; bx < w; bx += 2)
                {
                    double sb = 0, sr = 0;
                    for (int dy = 0; dy < 2; dy++)
                        for (int dx = 0; dx < 2; dx++)
                        {
                            int i = (by + dy) * w + bx + dx;
                            sb += ycc[i * 3 + 1];
                            sr += ycc[i * 3 + 2];
                        }
                    for (int dy = 0; dy < 2; dy++)
                        for (int dx = 0; dx < 2; dx++)
                        {
                            int i = (by + dy) * w + bx + dx;
                            cb[i] = sb / 4;
                            cr[i] = sr / 4;
                        }
                }
            return [y, cb, cr];
        }

        internal override byte[] ToRgb(double[][] planes)
        {
            int w = Width, h = Height;
            var rgb = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int pair = y & ~1;
                    byte cr = (byte)planes[2][pair * w + x / 2];
                    byte cb = (byte)planes[1][(pair + 1) * w + x / 2];
                    SstvColor.YCbCrToRgb((byte)planes[0][y * w + x], cb, cr, out var r, out var g, out var b);
                    int i = (y * w + x) * 3;
                    rgb[i] = r;
                    rgb[i + 1] = g;
                    rgb[i + 2] = b;
                }
            return rgb;
        }
    }
}
