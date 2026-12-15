using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Singularity.Features.Music.Resolvers;

internal sealed class SpotifyTrackLookup(HttpClient http)
{
    private readonly ExpiringCache<string> _queries = new(TimeSpan.FromHours(1), TimeProvider.System);

    public async Task<string> GetQueryAsync(string query)
    {
        if (!QueryUtil.TryGetWebUri(query, out var uri) || uri.Host != "open.spotify.com")
            return query;

        var match = Regex.Match(uri.AbsolutePath, @"^/(?:intl-[a-zA-Z-]+/)?(?:embed/)?track/([a-zA-Z0-9]{22})/?$");
        if (!match.Success)
            throw new SearchException("Use a Spotify track link. Albums and playlists aren't supported.");

        var id = match.Groups[1].Value;
        if (_queries.TryGetFresh(id, out var cached)) return cached;
        try
        {
            var html = await http.GetStringAsync($"https://open.spotify.com/embed/track/{id}");
            // Spotify embeds the track and artist names in the page's initial JSON state.
            var script = Regex.Match(html, """<script\b[^>]*\bid="__NEXT_DATA__"[^>]*>(.*?)</script>""",
                RegexOptions.Singleline, TimeSpan.FromSeconds(1));
            if (script.Success)
            {
                var entity = JsonNode.Parse(script.Groups[1].Value)?["props"]?["pageProps"]?["state"]?["data"]?["entity"];
                var title = entity?["title"]?.GetValue<string>();
                var artists = entity?["artists"]?.AsArray();
                var names = artists?.Select(a => a?["name"]?.GetValue<string>()).Where(n => !string.IsNullOrWhiteSpace(n));
                var artist = string.Join(" ", names ?? []);
                if (!string.IsNullOrWhiteSpace(title) && artist.Length > 0)
                {
                    var search = $"{artist} - {title} audio";
                    _queries.Set(id, search);
                    return search;
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException
                                   or InvalidOperationException or RegexMatchTimeoutException)
        {
            throw new LookupFailedException("I couldn't read that Spotify track", ex);
        }

        throw new SearchException("I couldn't find the Spotify track details. Try the song title and artist.");
    }
}
