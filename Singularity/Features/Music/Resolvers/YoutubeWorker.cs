using System.Diagnostics;
using System.Web;
using Microsoft.Extensions.Logging;

namespace Singularity.Features.Music.Resolvers;

internal sealed class YoutubeWorker(ILogger<YoutubeWorker> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Dictionary<string, (Uri Url, DateTimeOffset Until)> _urls = [];
    private readonly string? _python = Environment.GetEnvironmentVariable("SINGULARITY_PYTHON");
    private readonly string? _script = Environment.GetEnvironmentVariable("SINGULARITY_WORKER");
    private Process? _process;
    private bool _disposed;

    internal bool Enabled => _python != null && _script != null;

    internal void WarmUp()
    {
        if (!Enabled) return;
        try
        {
            lock (_urls)
                if (!_disposed) _process ??= Start();
        }
        catch (Exception ex)
        {
            logger.LogDebug("YouTube worker warm-up failed ({Error}).", ex.GetType().Name);
        }
    }

    private Process Start()
    {
        var info = new ProcessStartInfo(_python!)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, ArgumentList = { "-u", _script! }
        };
        var process = Process.Start(info)!;
        process.BeginErrorReadLine();
        return process;
    }

    internal async Task<Uri?> ResolveAsync(string id)
    {
        if (!Enabled || !await _gate.WaitAsync(TimeSpan.FromSeconds(2))) return null;
        try
        {
            lock (_urls)
            {
                if (_disposed) return null;
                if (_urls.TryGetValue(id, out var cached) && cached.Until > DateTimeOffset.UtcNow)
                    return cached.Url;
                _process ??= Start();
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await _process.StandardInput.WriteLineAsync(id.AsMemory(), timeout.Token);
            var line = await _process.StandardOutput.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException();
            if (!Uri.TryCreate(line, UriKind.Absolute, out var url) || url.Scheme != "https" ||
                !url.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase)) return null;

            var until = DateTimeOffset.UtcNow.AddMinutes(20);
            if (long.TryParse(HttpUtility.ParseQueryString(url.Query)["expire"], out var expiry))
                until = DateTimeOffset.FromUnixTimeSeconds(Math.Min(until.ToUnixTimeSeconds(), expiry - 60));
            lock (_urls)
            {
                if (_urls.Count >= 128) _urls.Remove(_urls.Keys.First());
                _urls[id] = (url, until);
            }
            return url;
        }
        catch (Exception ex)
        {
            logger.LogDebug("YouTube worker unavailable ({Error}).", ex.GetType().Name);
            lock (_urls) Stop();
            return null;
        }
        finally { _gate.Release(); }
    }

    internal void Invalidate(string id)
    {
        lock (_urls) _urls.Remove(id);
    }

    private void Stop()
    {
        if (_process == null) return;
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        _process.Dispose();
        _process = null;
    }

    public void Dispose()
    {
        lock (_urls)
        {
            _disposed = true;
            Stop();
        }
    }
}
