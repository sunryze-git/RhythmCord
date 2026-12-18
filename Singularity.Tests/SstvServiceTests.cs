using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Singularity.Features.Sstv;
using Singularity.Features.Sstv.Dsp;

namespace Singularity.Tests;

// These run the real ffmpeg, which the bot itself requires.
public sealed class SstvServiceTests : IDisposable
{
    private readonly string _tempRoot = Directory.CreateTempSubdirectory("sstv-tests-").FullName;

    public void Dispose() => Directory.Delete(_tempRoot, recursive: true);

    private SstvService Service(SstvOptions? options = null, HttpMessageHandler? handler = null) =>
        new(options ?? new SstvOptions(), new FakeHttpClientFactory(handler ?? new StubHandler([])), NullLogger<SstvService>.Instance)
        {
            TempRoot = _tempRoot
        };

    [Fact]
    public async Task A_square_image_keeps_its_shape_with_borders_in_the_top_left_colour()
    {
        // White top-left pixel, black everywhere else.
        var png = await Png(100, 100, (x, y) => x == 0 && y == 0 ? (255, 255, 255, 255) : (0, 0, 0, 255));

        var rgb = await SstvRenderer.LoadImageAsync(png, SstvMode.Get(SstvModeKind.Robot36), CancellationToken.None);

        Assert.Equal(320 * 240 * 3, rgb.Length);
        Assert.True(Pixel(rgb, 320, 10, 120).R > 200, "the side border should take the top-left colour");
        Assert.True(Pixel(rgb, 320, 160, 120).R < 50, "the picture should stay in the middle");
        Assert.True(Pixel(rgb, 320, 310, 120).R > 200, "both borders should be filled");
    }

    [Fact]
    public async Task Transparency_is_flattened_onto_white()
    {
        var png = await Png(64, 48, (_, _) => (0, 0, 0, 0));

        var rgb = await SstvRenderer.LoadImageAsync(png, SstvMode.Get(SstvModeKind.Robot36), CancellationToken.None);

        Assert.All(rgb, b => Assert.Equal(255, b));
    }

    [Fact]
    public async Task A_transmission_becomes_an_mp4_with_video_and_sound_and_leaves_no_files()
    {
        var png = await Png(160, 120, (x, y) => (x * 255 / 159, y * 255 / 119, 128, 255));

        var video = await Service().TransmitAsync(png, new SstvRequest(SstvModeKind.Robot36, SstvSignal.Radio, SstvNoise.Normal),
            CancellationToken.None, seed: 1);

        var path = Path.Combine(_tempRoot, "probe.mp4");
        await File.WriteAllBytesAsync(path, video);
        var probe = await Probe(path);
        File.Delete(path);

        var streams = probe.GetProperty("streams").EnumerateArray().ToList();
        var v = Assert.Single(streams, s => s.GetProperty("codec_type").GetString() == "video");
        var a = Assert.Single(streams, s => s.GetProperty("codec_type").GetString() == "audio");
        Assert.Equal("h264", v.GetProperty("codec_name").GetString());
        Assert.Equal(640, v.GetProperty("width").GetInt32());
        Assert.Equal(480, v.GetProperty("height").GetInt32());
        Assert.Equal("aac", a.GetProperty("codec_name").GetString());
        var duration = double.Parse(probe.GetProperty("format").GetProperty("duration").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(duration, 36.9, 38.9); // the transmission plus a short hold on the finished picture
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempRoot));
    }

    [Fact]
    public async Task Cancelling_while_ffmpeg_writes_the_video_stops_it()
    {
        var mode = SstvMode.Get(SstvModeKind.Martin1);
        var decoded = new byte[mode.Width * mode.Height * 3];
        var ready = Enumerable.Range(0, mode.Height).Select(y => y * 0.45).ToArray();
        var audio = new float[115 * SstvEncoder.SampleRate];
        var output = Path.Combine(_tempRoot, "cancelled.mp4");
        using var cancel = new CancellationTokenSource();

        var render = SstvRenderer.WriteVideoAsync(mode, decoded, ready, audio, SstvEncoder.SampleRate, _tempRoot, output, cancel.Token);
        List<int> running = [];
        for (var i = 0; i < 500 && running.Count == 0 && !render.IsCompleted; i++)
        {
            await Task.Delay(10);
            running = FfmpegProcessesUsing(output);
        }

        Assert.NotEmpty(running); // ffmpeg really was writing when the job was cancelled
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => render);

        // Gone from /proc means killed and reaped: a zombie would still be listed.
        Assert.All(running, pid => Assert.False(Directory.Exists($"/proc/{pid}"), $"ffmpeg {pid} is still there"));
    }

    // ffmpeg processes whose command line mentions the path; other tests may run their own ffmpeg meanwhile.
    private static List<int> FfmpegProcessesUsing(string path) =>
        Directory.EnumerateDirectories("/proc")
            .Select(d => (Dir: d, Ok: int.TryParse(Path.GetFileName(d), out var pid), Pid: pid))
            .Where(p => p.Ok)
            .Where(p =>
            {
                try { return File.ReadAllText(Path.Combine(p.Dir, "cmdline")).Contains(path); }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            })
            .Select(p => p.Pid)
            .ToList();

    [Fact]
    public async Task A_file_that_is_not_an_image_gets_a_clear_message_and_leaves_no_files()
    {
        var ex = await Assert.ThrowsAsync<SstvInputException>(() =>
            Service().TransmitAsync("not an image"u8.ToArray(), new SstvRequest(SstvModeKind.Robot36, SstvSignal.Clean, SstvNoise.Light),
                CancellationToken.None));

        Assert.Equal("I couldn't read that image.", ex.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempRoot));
    }

    [Theory]
    [InlineData("video/mp4", 1000, "isn't an image")]
    [InlineData(null, 1000, "isn't an image")]
    [InlineData("image/png", 2 * 1024 * 1024, "too big")]
    public void Attachments_that_are_not_images_or_too_big_are_rejected_before_download(string? contentType, long size, string expected)
    {
        var service = Service(new SstvOptions { MaxImageBytes = 1024 * 1024 });

        var ex = Assert.Throws<SstvInputException>(() => service.CheckAttachment(contentType, size));

        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void A_small_image_attachment_is_accepted() =>
        Service().CheckAttachment("image/webp", 1000);

    [Fact]
    public async Task A_download_stops_once_it_passes_the_size_limit()
    {
        var service = Service(new SstvOptions { MaxImageBytes = 1000 }, new StubHandler(new byte[5000]));

        await Assert.ThrowsAsync<SstvInputException>(() => service.DownloadAsync("https://cdn.example/a.png", CancellationToken.None));
    }

    [Fact]
    public async Task A_download_within_the_limit_returns_the_bytes()
    {
        var service = Service(handler: new StubHandler([1, 2, 3]));

        Assert.Equal([1, 2, 3], await service.DownloadAsync("https://cdn.example/a.png", CancellationToken.None));
    }

    [Fact]
    public void Only_the_configured_number_of_jobs_run_at_once()
    {
        var service = Service(new SstvOptions { MaxConcurrent = 1 });

        var first = service.TryReserve();
        Assert.NotNull(first);
        Assert.Null(service.TryReserve());

        first.Dispose();
        first.Dispose(); // releasing twice must not free a second slot
        using var second = service.TryReserve();
        Assert.NotNull(second);
        Assert.Null(service.TryReserve());
    }

    [Fact]
    public void Options_bind_from_configuration()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sstv:Cooldown"] = "00:00:05",
            ["Sstv:MaxConcurrent"] = "4",
            ["Sstv:MaxImageBytes"] = "1048576",
            ["Sstv:JobTimeout"] = "00:02:00"
        }).Build();

        var o = config.GetSection("Sstv").Get<SstvOptions>()!;

        Assert.Equal(TimeSpan.FromSeconds(5), o.Cooldown);
        Assert.Equal(4, o.MaxConcurrent);
        Assert.Equal(1048576, o.MaxImageBytes);
        Assert.Equal(TimeSpan.FromMinutes(2), o.JobTimeout);
    }

    [Fact]
    public void Normal_noise_is_what_the_dsp_quality_tests_use() =>
        Assert.Equal(new SstvChannelSettings(SstvSignal.Phone, 10, 3),
            SstvService.Settings(new SstvRequest(SstvModeKind.Martin1, SstvSignal.Phone, SstvNoise.Normal)));

    [Fact]
    public void Heavier_noise_means_a_lower_snr_and_more_crackle()
    {
        var light = SstvService.Settings(new SstvRequest(SstvModeKind.Robot36, SstvSignal.Radio, SstvNoise.Light));
        var normal = SstvService.Settings(new SstvRequest(SstvModeKind.Robot36, SstvSignal.Radio, SstvNoise.Normal));
        var heavy = SstvService.Settings(new SstvRequest(SstvModeKind.Robot36, SstvSignal.Radio, SstvNoise.Heavy));

        Assert.True(light.SnrDb > normal.SnrDb && normal.SnrDb > heavy.SnrDb);
        Assert.True(light.CracklePerSecond < normal.CracklePerSecond && normal.CracklePerSecond < heavy.CracklePerSecond);
    }

    private static (byte R, byte G, byte B) Pixel(byte[] rgb, int width, int x, int y)
    {
        var i = (y * width + x) * 3;
        return (rgb[i], rgb[i + 1], rgb[i + 2]);
    }

    private async Task<byte[]> Png(int width, int height, Func<int, int, (int R, int G, int B, int A)> pixel)
    {
        var raw = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (r, g, b, a) = pixel(x, y);
                raw[(y * width + x) * 4] = (byte)r;
                raw[(y * width + x) * 4 + 1] = (byte)g;
                raw[(y * width + x) * 4 + 2] = (byte)b;
                raw[(y * width + x) * 4 + 3] = (byte)a;
            }

        var path = Path.Combine(_tempRoot, "input.png");
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardInput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgba", "-s", $"{width}x{height}", "-i", "pipe:0", path })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        await process.StandardInput.BaseStream.WriteAsync(raw);
        process.StandardInput.Close();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        var png = await File.ReadAllBytesAsync(path);
        File.Delete(path);
        return png;
    }

    private static async Task<JsonElement> Probe(string path)
    {
        var info = new ProcessStartInfo("ffprobe") { RedirectStandardOutput = true };
        foreach (var arg in new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", path })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var json = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }
}
