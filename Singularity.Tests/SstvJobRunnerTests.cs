using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Singularity.Features.Sstv;
using Singularity.Features.Sstv.Dsp;
using Singularity.Infrastructure;
using Singularity.Observability;

namespace Singularity.Tests;

/// <summary>What the person who ran /sstv sees, for each way a run can go. Uses the real service and ffmpeg.</summary>
public sealed class SstvJobRunnerTests : IDisposable
{
    private const ulong User = 20;
    private static readonly SstvRequest Robot36 = new(SstvModeKind.Robot36, SstvSignal.Radio, SstvNoise.Normal);
    private static readonly SstvImage Png = new("https://cdn.example/cat.png", "image/png", 1000);

    private readonly string _tempRoot = Directory.CreateTempSubdirectory("sstv-runner-tests-").FullName;
    private readonly CommandCooldown _cooldown = new();
    private Replies _replies = new();

    public void Dispose() => Directory.Delete(_tempRoot, recursive: true);

    private (SstvJobRunner Runner, SstvService Service) Make(HttpMessageHandler handler, SstvOptions? options = null, long? maxUpload = null)
    {
        options ??= new SstvOptions();
        var metrics = new BotMetrics();
        var service = new SstvService(options, new Factory(handler), NullLogger<SstvService>.Instance) { TempRoot = _tempRoot };
        var runner = new SstvJobRunner(service, _cooldown, options, metrics, new ErrorReporter(metrics, NullLogger<ErrorReporter>.Instance))
        {
            MaxUploadBytes = maxUpload ?? 10 * 1024 * 1024
        };
        return (runner, service);
    }

    [Fact]
    public async Task A_message_without_an_image_is_refused_privately()
    {
        var (runner, _) = Make(new Body([]));

        await runner.RunAsync(User, null, Robot36, _replies, CancellationToken.None);

        Assert.Equal([("refuse", "That message has no image attached.")], _replies.Calls);
    }

    [Fact]
    public async Task A_file_that_is_not_an_image_is_refused_privately_before_download()
    {
        var handler = new Body([]);
        var (runner, _) = Make(handler);

        await runner.RunAsync(User, Png with { ContentType = "application/zip" }, Robot36, _replies, CancellationToken.None);

        Assert.Equal("refuse", Assert.Single(_replies.Calls).Kind);
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task When_busy_the_user_is_refused_and_not_charged_a_cooldown()
    {
        var (runner, service) = Make(new Body("not an image"u8.ToArray()), new SstvOptions { MaxConcurrent = 1 });
        var held = service.TryReserve();

        await runner.RunAsync(User, Png, Robot36, _replies, CancellationToken.None);
        held!.Dispose();

        Assert.Equal(("refuse", "I'm already transmitting as much as I can. Try again in a moment."), Assert.Single(_replies.Calls));
        Assert.True(_cooldown.TryAcquire("sstv", User, TimeSpan.FromMinutes(1), out _), "no cooldown should have been recorded");
    }

    [Fact]
    public async Task A_second_run_inside_the_cooldown_is_refused_and_frees_its_slot()
    {
        var (runner, service) = Make(new Body("not an image"u8.ToArray()), new SstvOptions { MaxConcurrent = 1 });

        await runner.RunAsync(User, Png, Robot36, _replies, CancellationToken.None);
        _replies.Calls.Clear();
        await runner.RunAsync(User, Png, Robot36, _replies, CancellationToken.None);

        var (kind, text) = Assert.Single(_replies.Calls);
        Assert.Equal("refuse", kind);
        Assert.StartsWith("Slow down!", text);
        using var slot = service.TryReserve();
        Assert.NotNull(slot);
    }

    [Fact]
    public async Task An_unreadable_image_fails_privately_after_the_placeholder()
    {
        var (runner, _) = Make(new Body("not an image"u8.ToArray()));

        await runner.RunAsync(User, Png, Robot36, _replies, CancellationToken.None);

        Assert.Equal([("ack", ""), ("fail", "I couldn't read that image.")], _replies.Calls);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempRoot));
    }

    [Fact]
    public async Task A_download_over_the_limit_fails_privately()
    {
        var (runner, _) = Make(new Body(new byte[5000]), new SstvOptions { MaxImageBytes = 2000 });

        await runner.RunAsync(User, Png, Robot36, _replies, CancellationToken.None);

        Assert.Equal("ack", _replies.Calls[0].Kind);
        Assert.Equal("fail", _replies.Calls[1].Kind);
        Assert.Contains("too big", _replies.Calls[1].Text);
    }

    [Fact]
    public async Task A_stalled_download_hits_the_deadline_and_frees_the_slot()
    {
        var (runner, service) = Make(new Stalled(), new SstvOptions { MaxConcurrent = 1, JobTimeout = TimeSpan.FromMilliseconds(300) });
        var started = Stopwatch.GetTimestamp();

        await runner.RunAsync(User, Png, Robot36, _replies, CancellationToken.None);

        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10));
        Assert.Equal([("ack", ""), ("fail", "That transmission took too long. Try again, or use Robot36.")], _replies.Calls);
        using var slot = service.TryReserve();
        Assert.NotNull(slot);
    }

    [Fact]
    public async Task Shutting_down_cuts_the_run_off_with_a_private_message()
    {
        var (runner, _) = Make(new Stalled());
        using var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await runner.RunAsync(User, Png, Robot36, _replies, stopping.Token);

        Assert.Equal("fail", _replies.Calls[^1].Kind);
        Assert.StartsWith("I'm restarting", _replies.Calls[^1].Text);
    }

    [Fact]
    public async Task A_finished_video_is_posted_with_a_caption()
    {
        var (runner, _) = Make(new Body(await TestPng()));

        await runner.RunAsync(User, Png, Robot36, _replies, CancellationToken.None);

        Assert.Equal(["ack", "video"], _replies.Calls.Select(c => c.Kind));
        Assert.Equal("Robot 36 over shortwave radio", _replies.Calls[1].Text);
        Assert.True(_replies.Video!.Length > 10_000);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempRoot));
    }

    [Fact]
    public async Task A_stuck_acknowledgement_gives_up_at_the_deadline_and_frees_the_slot()
    {
        _replies = new Replies { AcknowledgementHangs = true };
        var (runner, service) = Make(new Body([]), new SstvOptions { MaxConcurrent = 1, JobTimeout = TimeSpan.FromMilliseconds(200) });

        var run = runner.RunAsync(User, Png, Robot36, _replies, CancellationToken.None);

        Assert.Same(run, await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Equal([("ack", "")], _replies.Calls);
        using var slot = service.TryReserve();
        Assert.NotNull(slot);
    }

    [Fact]
    public async Task A_rejected_upload_is_explained_privately()
    {
        _replies = new Replies { UploadFails = true };
        var (runner, _) = Make(new Body(await TestPng()));

        await runner.RunAsync(User, Png, Robot36, _replies, CancellationToken.None);

        Assert.Equal(["ack", "video", "fail"], _replies.Calls.Select(c => c.Kind));
        Assert.Equal("Discord wouldn't take the video. Try again in a moment.", _replies.Calls[2].Text);
    }

    [Fact]
    public async Task A_video_over_the_upload_limit_fails_privately()
    {
        var (runner, _) = Make(new Body(await TestPng()), maxUpload: 1000);

        await runner.RunAsync(User, Png, Robot36, _replies, CancellationToken.None);

        Assert.Equal([("ack", ""), ("fail", "The video came out too big for Discord. Try Robot36.")], _replies.Calls);
    }

    [Fact]
    public void Command_choices_map_onto_the_dsp_enums_by_name()
    {
        // SstvCommands casts between these, so their order has to match.
        Assert.Equal(Enum.GetNames<SstvModeKind>(), Enum.GetNames<SstvModeChoice>());
        Assert.Equal(Enum.GetNames<SstvSignal>(), Enum.GetNames<SstvSignalChoice>());
        Assert.Equal(Enum.GetNames<SstvNoise>(), Enum.GetNames<SstvNoiseChoice>());
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public async Task The_reason_is_only_sent_once_the_public_placeholder_is_settled(bool editWorks, bool deleteWorks, bool sendsReason)
    {
        List<string> steps = [];
        Func<Task> Step(string name, bool works) => () =>
        {
            steps.Add(name);
            return works ? Task.CompletedTask : Task.FromException(new HttpRequestException(name + " failed"));
        };

        var run = SstvCommands.FailPrivatelyAsync(Step("edit", editWorks), Step("delete", deleteWorks), Step("followup", true));

        if (sendsReason)
        {
            await run;
            Assert.Equal(["edit", "delete", "followup"], steps);
        }
        else
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => run);
            Assert.Equal(["edit", "delete"], steps);
        }
    }

    private async Task<byte[]> TestPng()
    {
        var path = Path.Combine(_tempRoot, "source.png");
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true };
        foreach (var arg in new[] { "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc=size=160x120", "-frames:v", "1", path })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        var png = await File.ReadAllBytesAsync(path);
        File.Delete(path);
        return png;
    }

    private sealed class Replies : ISstvReplies
    {
        public List<(string Kind, string Text)> Calls { get; } = [];
        public byte[]? Video { get; private set; }
        public bool AcknowledgementHangs { get; init; }
        public bool UploadFails { get; init; }

        public Task RefuseAsync(string message) => Add("refuse", message);
        public Task FailAsync(string message) => Add("fail", message);

        public async Task AcknowledgeAsync(CancellationToken cancellationToken)
        {
            await Add("ack", "");
            if (AcknowledgementHangs) await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public async Task SendVideoAsync(string caption, byte[] video)
        {
            await Add("video", caption);
            if (UploadFails) throw new HttpRequestException("413 Request Entity Too Large");
            Video = video;
        }

        private Task Add(string kind, string text)
        {
            Calls.Add((kind, text));
            return Task.CompletedTask;
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Body(byte[] body) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    /// <summary>Sends headers, then never sends the body.</summary>
    private sealed class Stalled : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NeverEnding()) });
    }

    private sealed class NeverEnding : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
