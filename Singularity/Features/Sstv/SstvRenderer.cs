using System.Diagnostics;
using System.Text;
using Singularity.Features.Sstv.Dsp;

namespace Singularity.Features.Sstv;

/// <summary>ffmpeg at both ends of a transmission: reading the uploaded image and writing the reveal video.</summary>
internal static class SstvRenderer
{
    private const int VideoScale = 2;
    private const int VideoFps = 15;
    private const double HoldSeconds = 1.0; // keep the finished picture on screen before the video ends

    /// <summary>
    ///     Decodes the first frame of an image to RGB24 at the mode's size. The aspect ratio is kept: transparency is
    ///     flattened onto white and the borders take the top-left colour.
    /// </summary>
    public static async Task<byte[]> LoadImageAsync(byte[] image, SstvMode mode, CancellationToken cancellationToken)
    {
        string[] args =
        [
            "-v", "error", "-max_pixels", "100000000", "-i", "pipe:0", "-frames:v", "1",
            "-vf", $"scale={mode.Width}:{mode.Height}:force_original_aspect_ratio=decrease:flags=lanczos",
            "-f", "image2pipe", "-c:v", "pam", "-pix_fmt", "rgba", "pipe:1"
        ];
        var (exitCode, output, error) = await RunAsync(args, stdin => stdin.WriteAsync(image, cancellationToken).AsTask(), true, cancellationToken);
        if (exitCode != 0 || output.Length == 0)
            throw new SstvInputException("I couldn't read that image.", new InvalidDataException($"ffmpeg exited with {exitCode}: {error}"));

        var (width, height, rgba) = ParsePam(output);
        return Fit(rgba, width, height, mode.Width, mode.Height);
    }

    /// <summary>Writes an mp4 that reveals <paramref name="decoded"/> line by line in time with the audio.</summary>
    public static async Task WriteVideoAsync(SstvMode mode, byte[] decoded, double[] lineReady, float[] audio, int sampleRate,
        string directory, string outputPath, CancellationToken cancellationToken)
    {
        var wavPath = Path.Combine(directory, "transmission.wav");
        var holdSamples = (int)(HoldSeconds * sampleRate);
        await File.WriteAllBytesAsync(wavPath, Wav(audio, sampleRate, holdSamples), cancellationToken);

        int w = mode.Width, h = mode.Height, rowBytes = w * 3;
        var frames = (int)Math.Ceiling((audio.Length + holdSamples) / (double)sampleRate * VideoFps);
        string[] args =
        [
            "-v", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{w}x{h}", "-r", VideoFps.ToString(), "-i", "pipe:0",
            "-i", wavPath,
            "-vf", $"scale=iw*{VideoScale}:ih*{VideoScale}:flags=neighbor",
            "-c:v", "libx264", "-preset", "veryfast", "-tune", "stillimage", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "96k", "-shortest", "-movflags", "+faststart", outputPath
        ];

        async Task WriteFrames(Stream stdin)
        {
            var frame = new byte[decoded.Length];
            var shown = 0;
            for (var k = 0; k < frames; k++)
            {
                var t = k / (double)VideoFps;
                var lines = shown;
                while (lines < h && lineReady[lines] <= t) lines++;
                if (lines > shown)
                {
                    Buffer.BlockCopy(decoded, shown * rowBytes, frame, shown * rowBytes, (lines - shown) * rowBytes);
                    shown = lines;
                }

                await stdin.WriteAsync(frame, cancellationToken);
            }
        }

        var (exitCode, _, error) = await RunAsync(args, WriteFrames, false, cancellationToken);
        if (exitCode != 0)
            throw new InvalidOperationException($"ffmpeg could not write the SSTV video (exit {exitCode}): {error}");
    }

    internal static (int Width, int Height, byte[] Rgba) ParsePam(byte[] pam)
    {
        int width = 0, height = 0, depth = 0, pos = 0;
        while (true)
        {
            var end = Array.IndexOf(pam, (byte)'\n', pos);
            if (end < 0) throw new InvalidDataException("Truncated PAM header.");
            var line = Encoding.ASCII.GetString(pam, pos, end - pos).Trim();
            pos = end + 1;
            if (line == "ENDHDR") break;
            var parts = line.Split(' ', 2);
            if (parts.Length != 2) continue;
            _ = parts[0] switch
            {
                "WIDTH" => width = int.Parse(parts[1]),
                "HEIGHT" => height = int.Parse(parts[1]),
                "DEPTH" => depth = int.Parse(parts[1]),
                _ => 0
            };
        }

        if (depth != 4 || width <= 0 || height <= 0 || pam.Length - pos < width * height * 4)
            throw new InvalidDataException($"Unexpected PAM image {width}x{height}x{depth}.");
        return (width, height, pam.AsSpan(pos, width * height * 4).ToArray());
    }

    /// <summary>Flattens RGBA onto white and centres it on a canvas filled with its top-left colour.</summary>
    internal static byte[] Fit(byte[] rgba, int width, int height, int canvasWidth, int canvasHeight)
    {
        var rgb = new byte[width * height * 3];
        for (var i = 0; i < width * height; i++)
        {
            var a = rgba[i * 4 + 3];
            for (var c = 0; c < 3; c++)
                rgb[i * 3 + c] = (byte)((rgba[i * 4 + c] * a + 255 * (255 - a) + 127) / 255);
        }

        var canvas = new byte[canvasWidth * canvasHeight * 3];
        for (var i = 0; i < canvasWidth * canvasHeight; i++)
            rgb.AsSpan(0, 3).CopyTo(canvas.AsSpan(i * 3, 3));

        int left = (canvasWidth - width) / 2, top = (canvasHeight - height) / 2;
        for (var y = 0; y < height; y++)
            rgb.AsSpan(y * width * 3, width * 3).CopyTo(canvas.AsSpan(((top + y) * canvasWidth + left) * 3));
        return canvas;
    }

    private static byte[] Wav(float[] audio, int sampleRate, int silenceSamples)
    {
        var samples = audio.Length + silenceSamples;
        using var stream = new MemoryStream(44 + samples * 2);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)1); // mono
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
        foreach (var s in audio) writer.Write((short)Math.Clamp(MathF.Round(s * 32767f), -32768, 32767));
        for (var i = 0; i < silenceSamples; i++) writer.Write((short)0);
        writer.Flush();
        return stream.ToArray();
    }

    private static async Task<(int ExitCode, byte[] Output, string Error)> RunAsync(string[] args, Func<Stream, Task> writeInput,
        bool captureOutput, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        try
        {
            var output = new MemoryStream();
            var readOutput = captureOutput
                ? process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken)
                : process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
            var readError = process.StandardError.ReadToEndAsync(cancellationToken);

            try
            {
                await writeInput(process.StandardInput.BaseStream);
            }
            catch (IOException)
            {
                // ffmpeg stopped reading (bad input); its exit code and stderr say why.
            }
            finally
            {
                try { process.StandardInput.Close(); }
                catch (IOException) { }
            }

            await Task.WhenAll(readOutput, readError);
            await process.WaitForExitAsync(cancellationToken);
            var error = (await readError).Trim();
            return (process.ExitCode, output.ToArray(), error.Length > 500 ? error[^500..] : error);
        }
        finally
        {
            // Cancelled or failed part way: don't leave ffmpeg running or unreaped.
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { } // exited meanwhile
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
