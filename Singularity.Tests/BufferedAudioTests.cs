using Singularity.Features.Music;
using Singularity.Features.Music.Resolvers;

namespace Singularity.Tests;

public class BufferedAudioTests
{
    [Fact]
    public async Task Readers_can_start_before_completion_and_have_independent_positions()
    {
        var data = new byte[32771];
        new Random(7).NextBytes(data);
        var audio = new BufferedAudio(data.Length);
        using var input = new PausedStream(data);
        var fill = audio.FillAsync(input, CancellationToken.None);
        Assert.True(await audio.Ready.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(audio.Buffered.IsCompleted);
        Assert.False(fill.IsCompleted);
        using var one = audio.Open();
        using var two = audio.Open();
        var first = new byte[16384];
        await one.ReadExactlyAsync(first);
        Assert.Equal(data[..first.Length], first);
        Assert.Equal(0, two.Position);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one.ReadAsync(first, stop.Token).AsTask());
        input.Resume.SetResult();
        await fill;
        Assert.True(await audio.Buffered);
        using var copy = new MemoryStream();
        await two.CopyToAsync(copy);
        Assert.Equal(data, copy.ToArray());
    }

    [Fact]
    public async Task Truncated_download_unblocks_readers_and_reports_failure()
    {
        var audio = new BufferedAudio(20000);
        await Assert.ThrowsAsync<EndOfStreamException>(() =>
            audio.FillAsync(new MemoryStream(new byte[16384]), CancellationToken.None));
        Assert.True(await audio.Ready);
        using var reader = audio.Open();
        await Assert.ThrowsAsync<MediaStreamException>(() => reader.CopyToAsync(Stream.Null));
    }

    [Fact]
    public async Task Resume_replaces_the_incomplete_chunk_without_duplicating_audio()
    {
        var data = new byte[40000];
        new Random(12).NextBytes(data);
        var audio = new BufferedAudio(data.Length);
        await audio.FillAsync(new MemoryStream(data[..17500]), CancellationToken.None, (offset, _) =>
        {
            Assert.Equal(16384, offset);
            return Task.FromResult<Stream>(new MemoryStream(data[offset..]));
        });
        using var output = new MemoryStream();
        await audio.Open().CopyToAsync(output);
        Assert.Equal(data, output.ToArray());
    }

    [Fact]
    public async Task Empty_download_never_publishes_audio()
    {
        var audio = new BufferedAudio(10);
        await Assert.ThrowsAsync<EndOfStreamException>(() => audio.FillAsync(Stream.Null, CancellationToken.None));
        Assert.False(await audio.Ready);
    }

    [Fact]
    public async Task Opus_writes_one_packet_at_a_time()
    {
        using var input = new OpusPackets([2, 0, 1, 2, 3, 0, 3, 4, 5]);
        using var output = new MemoryStream();
        var offsets = new List<long>();
        await input.SendAsync(output, () => offsets.Add(output.Position), CancellationToken.None);
        Assert.Equal([2L, 5L], offsets);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, output.ToArray());
    }

    private sealed class PausedStream(byte[] data) : MemoryStream(data)
    {
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position > 0) await Resume.Task.WaitAsync(token);
            return await base.ReadAsync(buffer, token);
        }
    }
}
