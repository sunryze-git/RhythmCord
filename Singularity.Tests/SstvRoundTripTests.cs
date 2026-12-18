using Singularity.Features.Sstv.Dsp;
using Xunit.Abstractions;

namespace Singularity.Tests;

public class SstvRoundTripTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(SstvModeKind.Robot36)]
    [InlineData(SstvModeKind.Martin1)]
    public void Decoding_the_clean_audio_returns_the_image(SstvModeKind kind)
    {
        var mode = SstvMode.Get(kind);
        var rgb = SstvTestImages.Make(mode);
        var tx = SstvEncoder.Encode(mode, rgb);

        var decoded = SstvDecoder.Decode(mode, tx, tx.Audio);

        var error = SstvTestImages.MeanAbsError(rgb, decoded);
        output.WriteLine($"{kind} clean round-trip mean abs error {error:F2}");
        Assert.Equal(rgb.Length, decoded.Length);
        Assert.True(error < 8, $"error {error}");
    }

    [Theory]
    [InlineData(SstvModeKind.Robot36)]
    [InlineData(SstvModeKind.Martin1)]
    public void Every_signal_at_the_command_defaults_degrades_the_image_but_keeps_it_recognisable(SstvModeKind kind)
    {
        var mode = SstvMode.Get(kind);
        var rgb = SstvTestImages.Make(mode);
        var tx = SstvEncoder.Encode(mode, rgb);
        var noiseFree = SstvTestImages.MeanAbsError(rgb, SstvDecoder.Decode(mode, tx, tx.Audio));

        // The settings /sstv uses for its default "normal" noise (SstvService.Settings).
        double Error(SstvSignal signal) => SstvTestImages.MeanAbsError(rgb,
            SstvDecoder.Decode(mode, tx, SstvChannel.Apply(tx.Audio, new SstvChannelSettings(signal, SnrDb: 10, CracklePerSecond: 3), seed: 7)));

        var clean = Error(SstvSignal.Clean);
        var radio = Error(SstvSignal.Radio);
        var phone = Error(SstvSignal.Phone);
        output.WriteLine($"{kind}: noise-free {noiseFree:F2}, clean {clean:F2}, radio {radio:F2}, phone {phone:F2}");

        Assert.True(clean > noiseFree, $"clean {clean} vs noise-free {noiseFree}");
        Assert.True(radio > clean, $"radio {radio} vs clean {clean}");
        Assert.True(phone > clean, $"phone {phone} vs clean {clean}");
        Assert.True(radio < 40, $"radio {radio}");
        Assert.True(phone < 40, $"phone {phone}");
    }

    [Fact]
    public void Clock_drift_without_sync_tracking_shifts_lines_but_tracking_recovers_them()
    {
        var mode = SstvMode.Get(SstvModeKind.Robot36);
        var rgb = SstvTestImages.Make(mode);
        var tx = SstvEncoder.Encode(mode, rgb);
        var drifted = SstvChannel.Apply(tx.Audio, new(SstvSignal.Clean, 40, 0, DriftPpm: 1500), seed: 3);

        var fixedTiming = SstvTestImages.MeanAbsError(rgb, SstvDecoder.Decode(mode, tx, drifted, trackSync: false));
        var tracked = SstvTestImages.MeanAbsError(rgb, SstvDecoder.Decode(mode, tx, drifted, trackSync: true));
        output.WriteLine($"drift 1500 ppm: fixed timing {fixedTiming:F2}, tracked {tracked:F2}");

        Assert.True(tracked < fixedTiming);
        Assert.True(tracked < 15, $"tracked {tracked}");
    }
}
