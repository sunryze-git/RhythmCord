using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Singularity.Features.Sstv.Dsp;
using Singularity.Infrastructure;

namespace Singularity.Features.Sstv;

public enum SstvNoise { Light, Normal, Heavy }

public sealed record SstvRequest(SstvModeKind Mode, SstvSignal Signal, SstvNoise Noise);

/// <summary>A problem with what the user sent, shown to them as is.</summary>
public sealed class SstvInputException(string message, Exception? inner = null) : UserFacingException(message, inner);

/// <summary>Runs SSTV transmissions: image in, reveal video with the transmission audio out.</summary>
public sealed class SstvService(SstvOptions options, IHttpClientFactory httpClientFactory, ILogger<SstvService> logger)
{
    private readonly SemaphoreSlim _slots = new(Math.Max(1, options.MaxConcurrent));

    /// <summary>Where each job's scratch directory goes; tests point it somewhere they can inspect.</summary>
    internal string TempRoot { get; init; } = Path.GetTempPath();

    /// <summary>Takes one of the <see cref="SstvOptions.MaxConcurrent" /> job slots, or returns null when all are busy.</summary>
    public IDisposable? TryReserve() => _slots.Wait(0) ? new Slot(_slots) : null;

    /// <summary>Rejects attachments that are not images or are over the size limit, before anything is downloaded.</summary>
    public void CheckAttachment(string? contentType, long size)
    {
        if (contentType is null || !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new SstvInputException("That isn't an image. Attach a PNG, JPEG, GIF or WebP.");
        if (size > options.MaxImageBytes)
            throw new SstvInputException($"That image is too big. The limit is {options.MaxImageBytes / (1024 * 1024)} MiB.");
    }

    public async Task<byte[]> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        using var client = httpClientFactory.CreateClient();
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > options.MaxImageBytes)
                throw new SstvInputException($"That image is too big. The limit is {options.MaxImageBytes / (1024 * 1024)} MiB.");
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>
    ///     Encodes, sends through the simulated channel, decodes and renders. Returns the mp4 bytes. The caller sets the
    ///     deadline (<see cref="SstvOptions.JobTimeout" />) through <paramref name="token" />.
    /// </summary>
    public async Task<byte[]> TransmitAsync(byte[] image, SstvRequest request, CancellationToken token, int? seed = null)
    {
        var mode = SstvMode.Get(request.Mode);
        // Private to the bot's user: it holds someone's upload while the job runs.
        var directory = Path.Combine(TempRoot, $"singularity-sstv-{Guid.NewGuid():N}");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var started = Stopwatch.GetTimestamp();
        try
        {
            var rgb = await SstvRenderer.LoadImageAsync(image, mode, token);
            // Cancellation is checked between DSP stages, not inside them, so a cancelled job holds its slot until the
            // current stage (at most a couple of seconds) ends. That is deliberate: the slot caps memory, and freeing it
            // while the stage still runs would let another job start alongside it.
            var (tx, decoded) = await Task.Run(() =>
            {
                var tx = SstvEncoder.Encode(mode, rgb);
                token.ThrowIfCancellationRequested();
                var received = SstvChannel.Apply(tx.Audio, Settings(request), seed ?? Random.Shared.Next());
                token.ThrowIfCancellationRequested();
                return (tx with { Audio = received }, SstvDecoder.Decode(mode, tx, received));
            }, token);

            var output = Path.Combine(directory, "sstv.mp4");
            await SstvRenderer.WriteVideoAsync(mode, decoded, SstvDecoder.LineReadyTimes(mode, tx), tx.Audio, tx.SampleRate,
                directory, output, token);
            var video = await File.ReadAllBytesAsync(output, token);

            logger.LogDebug("SSTV {Mode} over {Signal} took {ElapsedMs} ms ({Bytes} bytes).", mode.Name, request.Signal,
                (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, video.Length);
            return video;
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "Could not remove the SSTV scratch directory {Directory}.", directory);
            }
        }
    }

    internal static SstvChannelSettings Settings(SstvRequest request)
    {
        var (snr, crackle) = request.Noise switch
        {
            SstvNoise.Light => (16.0, 1.5),
            SstvNoise.Heavy => (4.0, 6.0),
            _ => (10.0, 3.0)
        };
        return new SstvChannelSettings(request.Signal, snr, crackle);
    }

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) slots.Release();
        }
    }
}
