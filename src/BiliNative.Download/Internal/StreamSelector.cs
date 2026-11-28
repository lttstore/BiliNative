using BiliNative.Network.Models;

namespace BiliNative.Download.Internal;

/// <summary>A stream chosen for a job, with its source in the play URL response.</summary>
internal sealed record SelectedStream(StreamRole Role, int StreamId, int CodecId, DashStream Source)
{
    public bool Matches(StreamState state) => state.Role == Role && state.StreamId == StreamId && state.CodecId == CodecId;
}

/// <summary>Picks the streams a job downloads from a play URL response.</summary>
internal static class StreamSelector
{
    /// <summary>
    /// Video: the highest qn at or below the requested one (else the lowest offered), AVC before HEVC before AV1.
    /// Audio: the AAC track with the highest bandwidth.
    /// </summary>
    public static SelectedStream? ChooseVideo(PlayUrlInfo playUrl, int requestedQuality)
    {
        if (playUrl.Videos.Count == 0)
        {
            return null;
        }

        var qualities = playUrl.Videos.Select(v => v.Id).Distinct().ToList();
        var atOrBelow = qualities.Where(q => q <= requestedQuality).ToList();
        var quality = atOrBelow.Count > 0 ? atOrBelow.Max() : qualities.Min();
        var stream = playUrl.Videos.Where(v => v.Id == quality).OrderBy(v => CodecRank(v.CodecId)).ThenByDescending(v => v.Bandwidth).First();
        return new SelectedStream(StreamRole.Video, stream.Id, stream.CodecId, stream);
    }

    public static SelectedStream? ChooseAudio(PlayUrlInfo playUrl)
    {
        var stream = playUrl.Audios.MaxBy(a => a.Bandwidth);
        return stream is null ? null : new SelectedStream(StreamRole.Audio, stream.Id, 0, stream);
    }

    /// <summary>Finds the stream with the identity of <paramref name="state"/> in a newer response.</summary>
    public static SelectedStream? FindSame(PlayUrlInfo playUrl, StreamState state)
    {
        var source = state.Role switch
        {
            StreamRole.Video => playUrl.Videos.FirstOrDefault(v => v.Id == state.StreamId && v.CodecId == state.CodecId),
            StreamRole.Audio => playUrl.Audios.FirstOrDefault(a => a.Id == state.StreamId),
            _ => ProgressiveAsStream(playUrl) is { } progressive && playUrl.Quality == state.StreamId ? progressive : null,
        };
        return source is null ? null : new SelectedStream(state.Role, state.StreamId, state.CodecId, source);
    }

    /// <summary>The single progressive MP4 segment as a stream, or null when there is none or more than one.</summary>
    public static DashStream? ProgressiveAsStream(PlayUrlInfo playUrl)
    {
        if (playUrl.ProgressiveSegments.Count != 1 || !IsMp4(playUrl))
        {
            return null;
        }

        var segment = playUrl.ProgressiveSegments[0];
        return new DashStream
        {
            Id = playUrl.Quality,
            BaseUrl = segment.Url,
            BackupUrls = segment.BackupUrls,
            MimeType = "video/mp4",
        };
    }

    private static bool IsMp4(PlayUrlInfo playUrl) =>
        playUrl.Format.StartsWith("mp4", StringComparison.OrdinalIgnoreCase) ||
        (Uri.TryCreate(playUrl.ProgressiveSegments[0].Url, UriKind.Absolute, out var url) &&
         url.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));

    private static int CodecRank(int codecId) => codecId switch
    {
        VideoCodec.Avc => 0,
        VideoCodec.Hevc => 1,
        VideoCodec.Av1 => 2,
        _ => 3,
    };
}
