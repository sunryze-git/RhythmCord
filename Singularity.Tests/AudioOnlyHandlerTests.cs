using System.Text.Json.Nodes;
using Singularity.Features.Music.Backends;

namespace Singularity.Tests;

public class AudioOnlyHandlerTests
{
    [Fact]
    public void Only_the_highest_bitrate_default_audio_is_probed()
    {
        var streams = JsonNode.Parse("""
            {
              "formats": [{"mimeType":"video/mp4"}],
              "adaptiveFormats": [
                {"mimeType":"video/webm","bitrate":999999},
                {"mimeType":"audio/mp4","bitrate":96000,"audioTrack":{"audioIsDefault":true}},
                {"mimeType":"audio/webm","bitrate":128000,"url":"original","audioTrack":{"audioIsDefault":true}},
                {"mimeType":"audio/webm","bitrate":160000,"audioTrack":{"audioIsDefault":false}}
              ]
            }
            """)!.AsObject();
        AudioOnlyHandler.SelectAudio(streams);
        Assert.Empty(streams["formats"]!.AsArray());
        var audio = Assert.Single(streams["adaptiveFormats"]!.AsArray());
        Assert.Equal("original", audio!["url"]!.GetValue<string>());
    }

    [Fact]
    public void Untagged_audio_is_ranked_by_bitrate()
    {
        var streams = JsonNode.Parse("""
            {"adaptiveFormats":[{"mimeType":"audio/webm","bitrate":64000},{"mimeType":"audio/mp4","bitrate":128000}]}
            """)!.AsObject();
        AudioOnlyHandler.SelectAudio(streams);
        Assert.Equal(128000, Assert.Single(streams["adaptiveFormats"]!.AsArray())!["bitrate"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("""{"hlsManifestUrl":"live"}""")]
    [InlineData("""{"adaptiveFormats":[{"mimeType":"video/mp4"}]}""")]
    public void Missing_audio_leaves_fallback_metadata_intact(string json)
    {
        var streams = JsonNode.Parse(json)!.AsObject();
        AudioOnlyHandler.SelectAudio(streams);
        Assert.Equal(json, streams.ToJsonString());
    }
}
