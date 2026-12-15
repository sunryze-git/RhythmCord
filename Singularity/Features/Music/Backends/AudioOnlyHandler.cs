using System.Net;
using System.Text.Json.Nodes;

namespace Singularity.Features.Music.Backends;

// YoutubeExplode probes every format it sees. Keep only the audio track we would play.
internal sealed class AudioOnlyHandler() : DelegatingHandler(new HttpClientHandler
{
    AutomaticDecompression = DecompressionMethods.All,
    UseCookies = false
})
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var response = await base.SendAsync(request, token);
        if (!response.IsSuccessStatusCode || request.RequestUri?.AbsolutePath != "/youtubei/v1/player")
            return response;

        try
        {
            var content = response.Content;
            var player = JsonNode.Parse(await content.ReadAsStringAsync(token));
            if (player?["streamingData"] is JsonObject streams)
            {
                SelectAudio(streams);
                response.Content = new StringContent(player.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
                content.Dispose();
            }
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    internal static void SelectAudio(JsonObject streams)
    {
        if (streams["adaptiveFormats"] is not JsonArray formats) return;
        var best = formats.OfType<JsonObject>()
            .Where(f => f["mimeType"]?.GetValue<string>().StartsWith("audio/", StringComparison.Ordinal) == true)
            .OrderByDescending(f => f["audioTrack"]?["audioIsDefault"]?.GetValue<bool>() == true)
            .ThenByDescending(f => f["bitrate"]?.GetValue<int>() ?? 0)
            .FirstOrDefault();
        if (best == null) return;
        streams["formats"] = new JsonArray();
        streams["adaptiveFormats"] = new JsonArray(best.DeepClone());
    }
}
