using System.Globalization;
using BiliNative.Network.Models;

namespace BiliNative.Network.Playback;

/// <summary>One stream the automatic quality mode may play: a quality tier in the codec that would be used.</summary>
public sealed record QualityCandidate
{
    /// <summary><see cref="VideoQuality"/> id.</summary>
    public required int Qn { get; init; }

    /// <summary><see cref="VideoCodec"/> id.</summary>
    public int CodecId { get; init; }

    public long Pixels { get; init; }

    public double Fps { get; init; }

    /// <summary>Bitrate of the video plus the audio played with it, in Mbit/s.</summary>
    public double Mbps { get; init; }

    /// <summary>Pixels decoded per second: the cost of the stream to this machine.</summary>
    public double PixelRate => Pixels * Math.Max(Fps, 1);
}

/// <summary>
/// The order of the quality tiers for the automatic mode, and how the frame rate / resolution preference bends it.
/// A stream is worth its pixel count in octaves relative to 1080P, plus a bonus for 60 fps whose size the
/// preference sets, plus a small bonus for the high-bitrate tier.
/// </summary>
public static class QualityLadder
{
    /// <summary>Positions of the preference: 0 = frame rate first … 4 = resolution first.</summary>
    public const int PreferenceSteps = 5;

    /// <summary>Leans to frame rate: 1080P 60 outranks 4K 30.</summary>
    public const int DefaultPreference = 1;

    private const double ReferencePixels = 1920 * 1080;

    /// <summary>
    /// What 60 fps is worth, in octaves of pixel count, per preference step. 720P→1080P is 1.17 octaves and
    /// 1080P→4K is 2, so the resulting orders are, best first:
    /// 0: 1080P60 &gt; 720P60 &gt; 4K &gt; 1080P+ &gt; 1080P;
    /// 1: 1080P60 &gt; 4K &gt; 720P60 &gt; 1080P+ &gt; 1080P;
    /// 2: 4K &gt; 1080P60 &gt; 1080P+ &gt; 720P60 &gt; 1080P;
    /// 3: 4K &gt; 1080P60 &gt; 1080P+ &gt; 1080P &gt; 720P60;
    /// 4: 4K &gt; 1080P+ &gt; 1080P60 &gt; 1080P &gt; 720P60.
    /// Below these always come 720P, 480P, 360P, 240P.
    /// </summary>
    private static readonly double[] FrameRateWorth = [3.5, 2.5, 1.6, 0.9, 0.2];

    /// <summary>
    /// Every tier with its nominal picture (used when a stream does not state its own). HDR, Dolby Vision, 8K and
    /// AI repair are never chosen automatically: they depend on the display or cost far more to decode.
    /// </summary>
    private static readonly Tier[] Tiers =
    [
        new(VideoQuality.P240, 426, 240, 30),
        new(VideoQuality.P360, 640, 360, 30),
        new(VideoQuality.P480, 854, 480, 30),
        new(VideoQuality.P720, 1280, 720, 30),
        new(VideoQuality.P720F60, 1280, 720, 60),
        new(VideoQuality.P1080, 1920, 1080, 30),
        new(VideoQuality.AiRepair, 1920, 1080, 30, Automatic: false),
        new(VideoQuality.P1080Plus, 1920, 1080, 30, Fidelity: 0.5),
        new(VideoQuality.P1080F60, 1920, 1080, 60),
        new(VideoQuality.K4, 3840, 2160, 30),
        new(VideoQuality.Hdr, 3840, 2160, 30, Automatic: false),
        new(VideoQuality.DolbyVision, 3840, 2160, 30, Automatic: false),
        new(VideoQuality.K8, 7680, 4320, 30, Automatic: false),
        new(VideoQuality.HdrVivid, 3840, 2160, 30, Automatic: false),
    ];

    public static int ClampPreference(int preference) => Math.Clamp(preference, 0, PreferenceSteps - 1);

    /// <summary>True when the automatic mode may choose the tier.</summary>
    public static bool IsAutomatic(int qn) => Find(qn) is { Automatic: true };

    /// <summary>
    /// True when the automatic mode may choose the stream while the app saves power: no more than 1080P and below
    /// 60 fps, so that decoding and drawing it stays light.
    /// </summary>
    public static bool SuitsPowerSaving(QualityCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var height = Find(candidate.Qn)?.Height ?? Math.Sqrt(candidate.Pixels * 9.0 / 16);
        return candidate.Fps < 50 && height <= 1080;
    }

    /// <summary>Rank of a stream under <paramref name="preference"/>; higher is better.</summary>
    public static double Score(QualityCandidate candidate, int preference)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var score = Math.Log2(Math.Max(candidate.Pixels, 1) / ReferencePixels) + (Find(candidate.Qn)?.Fidelity ?? 0);
        return candidate.Fps >= 50 ? score + FrameRateWorth[ClampPreference(preference)] : score;
    }

    /// <summary>The best candidate under <paramref name="preference"/>, or null when there is none.</summary>
    public static QualityCandidate? Best(IEnumerable<QualityCandidate> candidates, int preference) =>
        candidates.OrderByDescending(c => Score(c, preference)).ThenBy(c => c.Mbps).FirstOrDefault();

    /// <summary>
    /// The streams of <paramref name="playUrl"/> the automatic mode chooses from: one per tier, in the first codec
    /// of <paramref name="codecOrder"/> that <paramref name="avoid"/> does not rule out. A tier whose every codec is
    /// ruled out is left out, unless that would leave nothing.
    /// </summary>
    public static List<QualityCandidate> Candidates(PlayUrlInfo playUrl, IReadOnlyList<int> codecOrder, Func<QualityCandidate, bool>? avoid = null)
    {
        ArgumentNullException.ThrowIfNull(playUrl);
        ArgumentNullException.ThrowIfNull(codecOrder);
        var audioMbps = playUrl.Audios.Count == 0 ? 0 : playUrl.Audios.Max(a => a.Bandwidth) / 1_000_000.0;
        var all = playUrl.Videos.Where(v => IsAutomatic(v.Id)).Select(v => Describe(v, audioMbps)).ToList();
        var result = Pick(all, codecOrder, avoid);
        return result.Count > 0 || avoid is null ? result : Pick(all, codecOrder, null).OrderBy(c => c.PixelRate).Take(1).ToList();
    }

    /// <summary>Describes a video stream, filling in the nominal picture of its tier where the stream states none.</summary>
    public static QualityCandidate Describe(DashStream video, double audioMbps)
    {
        ArgumentNullException.ThrowIfNull(video);
        var tier = Find(video.Id);
        var pixels = video.Width > 0 && video.Height > 0 ? (long)video.Width * video.Height : (long)(tier?.Width ?? 1920) * (tier?.Height ?? 1080);
        var fps = double.TryParse(video.FrameRate, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : tier?.Fps ?? 30;
        return new QualityCandidate
        {
            Qn = video.Id,
            CodecId = video.CodecId,
            Pixels = pixels,
            Fps = fps,
            Mbps = video.Bandwidth / 1_000_000.0 + audioMbps,
        };
    }

    private static List<QualityCandidate> Pick(List<QualityCandidate> all, IReadOnlyList<int> codecOrder, Func<QualityCandidate, bool>? avoid)
    {
        var result = new List<QualityCandidate>();
        foreach (var tier in all.GroupBy(c => c.Qn))
        {
            var usable = tier.Where(c => avoid is null || !avoid(c)).ToList();
            var pick = codecOrder.Select(codec => usable.FirstOrDefault(c => c.CodecId == codec)).FirstOrDefault(c => c is not null)
                ?? usable.FirstOrDefault();
            if (pick is not null)
            {
                result.Add(pick);
            }
        }

        return result;
    }

    private static Tier? Find(int qn) => Array.Find(Tiers, t => t.Qn == qn);

    private sealed record Tier(int Qn, int Width, int Height, int Fps, double Fidelity = 0, bool Automatic = true);
}
