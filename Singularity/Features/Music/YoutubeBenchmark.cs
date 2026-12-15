using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Singularity.Features.Music.Models;
using Singularity.Features.Music.Services;
using Singularity.Infrastructure;
using Singularity.Observability;

namespace Singularity.Features.Music;

internal static class YoutubeBenchmark
{
    // Exercise the production streaming pipeline without opening Discord or reading bot credentials.
    internal static async Task<int> RunAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new MusicOptions());
        services.AddSingleton(new BotMetrics());
        services.AddMusicFeature();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var source = provider.GetRequiredService<ITrackSource>();
        var audio = scope.ServiceProvider.GetRequiredService<AudioService>();
        var track = new MusicTrackNew
        {
            Title = "Benchmark", Url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            MediaId = "dQw4w9WgXcQ", Source = SongSource.YouTube, Duration = null,
            Query = "", ThumbnailUrl = null, Author = ""
        };

        foreach (var label in new[] { "cold", "repeat", "repeat", "after 8s", "repeat" })
        {
            if (label == "after 8s") await Task.Delay(TimeSpan.FromSeconds(8));
            var timer = Stopwatch.StartNew();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            await using var stream = await source.ResolveStreamAsync(track).WaitAsync(stop.Token);
            var opened = timer.ElapsedMilliseconds;
            long first = -1;
            await audio.StartAudioStreamAsync(stream, Stream.Null, () =>
            {
                first = timer.ElapsedMilliseconds;
                stop.Cancel();
            }, stop.Token);
            if (first < 0) return 1;
            Console.WriteLine($"{label}: {stream.GetType().Name}, open {opened} ms, first PCM frame {first} ms");
        }
        return 0;
    }
}
