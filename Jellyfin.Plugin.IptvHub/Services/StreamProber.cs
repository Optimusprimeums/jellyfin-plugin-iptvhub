using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.IptvHub.Services;

/// <summary>
/// Reads a stream's codecs before playback. Without them Jellyfin cannot decide to copy the streams
/// and starts ffmpeg without any codec options, which re-encodes the video.
/// </summary>
public static class StreamProber
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Fills in the media streams of a live source. The source is left unchanged if probing fails.
    /// </summary>
    /// <param name="encoder">Jellyfin's media encoder.</param>
    /// <param name="source">The source to describe.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public static async Task ProbeAsync(IMediaEncoder encoder, MediaSourceInfo source, ILogger? logger, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            var info = await encoder.GetMediaInfo(
                new MediaInfoRequest { MediaSource = source, MediaType = DlnaProfileType.Video, ExtractChapters = false },
                timeout.Token).ConfigureAwait(false);

            // One video and one audio stream, like Jellyfin's own live streams. Adaptive playlists list
            // every variant; ffmpeg picks the largest picture, so describe that one.
            var video = info.MediaStreams.Where(s => s.Type == MediaStreamType.Video)
                .OrderByDescending(s => (long)(s.Width ?? 0) * (s.Height ?? 0))
                .FirstOrDefault();
            if (video is null)
            {
                logger?.LogWarning("IPTV Hub: no video stream found while probing {Name}", source.Name);
                return;
            }

            var streams = new List<MediaStream> { video };
            var audio = info.MediaStreams.FirstOrDefault(s => s.Type == MediaStreamType.Audio);
            if (audio is not null)
            {
                streams.Add(audio);
            }

            // Index -1: the numbers may differ next time, so leave the choice of streams to ffmpeg.
            foreach (var stream in streams)
            {
                stream.Index = -1;
                stream.Language = null;
            }

            // Jellyfin copies video only when it knows its bitrate, which live streams rarely report.
            // Same estimates as Jellyfin's own live streams, plus one for small pictures.
            video.BitRate ??= video.Width switch
            {
                >= 3000 => 30_000_000,
                null or >= 1900 => 20_000_000,
                >= 1200 => 8_000_000,
                _ => 2_000_000
            };

            // As Jellyfin does for live streams: the probed value wrongly rules out copying.
            video.IsAVC = null;

            source.MediaStreams = streams;
            source.Container = info.Container;
            source.Formats = info.Formats;
            source.Bitrate = info.Bitrate;
            source.InferTotalBitrate(true);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // The exception can contain the stream address (and its credentials), so only name its type.
            logger?.LogWarning("IPTV Hub: probing {Name} failed ({Error})", source.Name, ex.GetType().Name);
        }
    }
}
