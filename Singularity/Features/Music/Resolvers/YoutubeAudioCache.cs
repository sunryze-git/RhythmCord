using Microsoft.Extensions.Logging;
using Singularity.Infrastructure;

namespace Singularity.Features.Music.Resolvers;

// Readers share the download but have independent positions. Publish only complete chunks.
internal sealed class BufferedAudio(int length)
{
    private const int Chunk = 16384;
    private readonly byte[] _bytes = new byte[length];
    private readonly TaskCompletionSource<bool>[] _ready = Enumerable.Range(0, (length + Chunk - 1) / Chunk)
        .Select(_ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();

    internal async Task FillAsync(Stream source, CancellationToken token,
        Func<int, CancellationToken, Task<Stream>>? resume = null)
    {
        var stalled = CancellationTokenSource.CreateLinkedTokenSource(token);
        Stream? replacement = null;
        try
        {
            for (var i = 0; i < _ready.Length; i++)
            {
                var offset = i * Chunk;
                var chunk = _bytes.AsMemory(offset, Math.Min(Chunk, length - offset));
                try
                {
                    stalled.CancelAfter(TimeSpan.FromSeconds(15));
                    await (replacement ?? source).ReadExactlyAsync(chunk, stalled.Token);
                }
                catch (Exception ex) when (resume != null && replacement == null && !token.IsCancellationRequested &&
                                            ex is IOException or HttpRequestException or OperationCanceledException)
                {
                    // Resume at the last published boundary. Another provider may have different encoded bytes.
                    stalled.Dispose();
                    stalled = CancellationTokenSource.CreateLinkedTokenSource(token);
                    stalled.CancelAfter(TimeSpan.FromSeconds(15));
                    replacement = await resume(offset, stalled.Token);
                    await replacement.ReadExactlyAsync(chunk, stalled.Token);
                }
                _ready[i].SetResult(true);
            }
        }
        finally
        {
            stalled.Dispose();
            foreach (var chunk in _ready) chunk.TrySetResult(false);
            if (replacement != null) await replacement.DisposeAsync();
        }
    }

    private volatile byte[]? _packets;

    internal async Task PrepareOpusAsync(CancellationToken token) =>
        _packets = await OpusPackets.ExtractAsync(_bytes, token);

    internal Task<bool> Ready => _ready[0].Task;

    // FFmpeg probing and normalization can consume several seconds of compressed audio.
    internal Task<bool> Buffered => _ready[Math.Min(7, _ready.Length - 1)].Task;

    internal Stream Open() => _packets is { } packets ? new OpusPackets(packets) : new Reader(this);

    private sealed class Reader(BufferedAudio audio) : Stream
    {
        private int _offset;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => audio._bytes.Length;
        public override long Position { get => _offset; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (_offset == Length || buffer.IsEmpty) return 0;
            if (!await audio._ready[_offset / Chunk].Task.WaitAsync(token))
                throw new MediaStreamException("YouTube stopped sending audio.");
            var size = Math.Min(Math.Min(buffer.Length, Chunk - _offset % Chunk), audio._bytes.Length - _offset);
            audio._bytes.AsMemory(_offset, size).CopyTo(buffer);
            _offset += size;
            return size;
        }
    }
}

internal sealed class YoutubeAudioCache(YoutubeWorker worker, MusicOptions options, ILogger<YoutubeAudioCache> logger) : IDisposable
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly Dictionary<string, (Task<BufferedAudio?> Download, DateTimeOffset Until)> _items = [];
    private readonly SemaphoreSlim _slots = new(3);

    internal bool Enabled => worker.Enabled;

    internal bool Contains(string id)
    {
        lock (_items)
            return _items.TryGetValue(id, out var item) && item.Until > DateTimeOffset.UtcNow &&
                   item.Download.IsCompletedSuccessfully && item.Download.Result?.Buffered is { IsCompletedSuccessfully: true, Result: true };
    }

    internal Task<BufferedAudio?> Prepare(string id)
    {
        lock (_items)
        {
            var now = DateTimeOffset.UtcNow;
            if (_items.TryGetValue(id, out var entry) && entry.Until > now &&
                !(entry.Download.IsCompletedSuccessfully && entry.Download.Result == null))
                return entry.Download;
            if (!_slots.Wait(0)) return Task.FromResult<BufferedAudio?>(null);
            if (_items.Count >= 8) _items.Remove(_items.Keys.First());
            var ready = new TaskCompletionSource<BufferedAudio?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _items[id] = (ready.Task, now.AddMinutes(20));
            DownloadAsync(id, ready).Observe(logger, "YouTube audio download");
            return ready.Task;
        }
    }

    private async Task DownloadAsync(string id, TaskCompletionSource<BufferedAudio?> ready)
    {
        try
        {
            var url = await worker.ResolveAsync(id);
            if (url == null) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is not (> 0 and <= 8388608) ||
                response.StatusCode != System.Net.HttpStatusCode.OK) return;
            var audio = new BufferedAudio((int)response.Content.Headers.ContentLength.Value);
            var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var retry = new HttpRequestMessage(HttpMethod.Get, url);
            HttpResponseMessage? resumed = null;
            async Task<Stream> Resume(int offset, CancellationToken token)
            {
                retry.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, null);
                resumed = await _http.SendAsync(retry, HttpCompletionOption.ResponseHeadersRead, token);
                if (resumed.StatusCode != System.Net.HttpStatusCode.PartialContent ||
                    resumed.Content.Headers.ContentRange?.From != offset ||
                    resumed.Content.Headers.ContentRange?.Length != response.Content.Headers.ContentLength)
                    throw new IOException("YouTube could not resume the download.");
                return await resumed.Content.ReadAsStreamAsync(token);
            }
            var fill = audio.FillAsync(input, timeout.Token, Resume);
            if (await audio.Ready)
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(12));
                ready.TrySetResult(audio);
            }
            try { await fill; }
            finally { resumed?.Dispose(); }
            if (!options.Normalize)
            {
                try { await audio.PrepareOpusAsync(timeout.Token); }
                catch (Exception ex) { logger.LogDebug("Keeping original audio ({Error}).", ex.GetType().Name); }
            }
        }
        catch (Exception ex)
        {
            worker.Invalidate(id);
            lock (_items)
                if (_items.TryGetValue(id, out var entry) && entry.Download == ready.Task) _items.Remove(id);
            logger.LogDebug("YouTube audio download failed ({Error}).", ex.GetType().Name);
        }
        finally
        {
            ready.TrySetResult(null);
            _slots.Release();
        }
    }

    public void Dispose() => _http.Dispose();
}
