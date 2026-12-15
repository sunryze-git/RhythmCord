using System.Buffers.Binary;
using System.Diagnostics;

namespace Singularity.Features.Music.Resolvers;

// Only fully validated, 20 ms stereo Opus packets can bypass the PCM encoder.
internal sealed class OpusPackets(byte[] frames) : MemoryStream(frames, writable: false)
{
    internal static async Task<byte[]?> ExtractAsync(byte[] bytes, CancellationToken token)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("SINGULARITY_PYTHON")!)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, ArgumentList = { Environment.GetEnvironmentVariable("SINGULARITY_WORKER")!, "--opus" }
        };
        using var process = Process.Start(info)!;
        process.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(bytes, timeout.Token);
            process.StandardInput.Close();
            using var output = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 && output.Length > 0 ? output.ToArray() : null;
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    internal async Task SendAsync(Stream voice, Action sent, CancellationToken token)
    {
        var header = new byte[2];
        var packet = new byte[1275];
        while (Position < Length)
        {
            token.ThrowIfCancellationRequested();
            ReadExactly(header);
            var size = BinaryPrimitives.ReadUInt16LittleEndian(header);
            if (size is 0 or > 1275) throw new InvalidDataException("Invalid Opus frame size.");
            ReadExactly(packet.AsSpan(0, size));
            await voice.WriteAsync(packet.AsMemory(0, size), token);
            sent();
        }
        await voice.FlushAsync(token);
    }
}
