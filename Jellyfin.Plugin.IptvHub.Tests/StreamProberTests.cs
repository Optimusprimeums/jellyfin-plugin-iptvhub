using Jellyfin.Plugin.IptvHub.Configuration;
using Jellyfin.Plugin.IptvHub.Services;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Moq;
using Xunit;
using MediaInfo = MediaBrowser.Model.MediaInfo.MediaInfo;

namespace Jellyfin.Plugin.IptvHub.Tests;

public class StreamProberTests
{
    private static MediaStream Stream(MediaStreamType type, int index, int? height = null)
        => new() { Type = type, Index = index, Height = height, Width = height * 16 / 9, Language = "eng" };

    private static Mock<IMediaEncoder> Encoder(params MediaStream[] streams)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaInfo { MediaStreams = streams, Container = "hls", Bitrate = 5 });
        return encoder;
    }

    [Fact]
    public void Probing_is_off_by_default() => Assert.False(new PluginConfiguration().ProbeStreamsBeforePlayback);

    [Fact]
    public async Task Describes_the_largest_video_and_first_audio()
    {
        var source = new MediaSourceInfo();
        var encoder = Encoder(
            Stream(MediaStreamType.Audio, 0),
            Stream(MediaStreamType.Video, 1, 144),
            Stream(MediaStreamType.Audio, 2),
            Stream(MediaStreamType.Video, 3, 1080));

        await StreamProber.ProbeAsync(encoder.Object, source, null, CancellationToken.None);

        Assert.Equal(new[] { MediaStreamType.Video, MediaStreamType.Audio }, source.MediaStreams.Select(s => s.Type));
        Assert.Equal(1080, source.MediaStreams[0].Height);
        Assert.All(source.MediaStreams, s => Assert.Equal(-1, s.Index));
        Assert.Equal("hls", source.Container);
    }

    [Theory]
    [InlineData(2160, 30_000_000)]
    [InlineData(1080, 20_000_000)]
    [InlineData(720, 8_000_000)]
    [InlineData(432, 2_000_000)]
    public async Task Estimates_a_missing_video_bitrate(int height, int expected)
    {
        var video = Stream(MediaStreamType.Video, 0, height);
        video.IsAVC = false;
        var source = new MediaSourceInfo();

        await StreamProber.ProbeAsync(Encoder(video).Object, source, null, CancellationToken.None);

        Assert.Equal(expected, source.MediaStreams[0].BitRate);
        Assert.Null(source.MediaStreams[0].IsAVC);
        Assert.Equal(expected, source.Bitrate);
    }

    [Fact]
    public async Task Failure_leaves_the_source_unchanged()
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var source = new MediaSourceInfo { Container = "ts", MediaStreams = Array.Empty<MediaStream>() };

        await StreamProber.ProbeAsync(encoder.Object, source, null, CancellationToken.None);

        Assert.Empty(source.MediaStreams);
        Assert.Equal("ts", source.Container);
    }
}
