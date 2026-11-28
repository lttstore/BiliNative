namespace BiliNative.Network.Models;

/// <summary><c>fnval</c> bit flags of the web playurl API.</summary>
[Flags]
public enum PlayUrlFormat
{
    Mp4 = 1,
    Dash = 16,
    Hdr = 64,
    FourK = 128,
    DolbyAudio = 256,
    DolbyVision = 512,
    EightK = 1024,
    Av1 = 2048,

    /// <summary>4048 = every DASH capability (DASH | HDR | 4K | Dolby audio | Dolby Vision | 8K | AV1).</summary>
    AllDash = Dash | Hdr | FourK | DolbyAudio | DolbyVision | EightK | Av1,
}

/// <summary>Well-known <c>qn</c> quality ids.</summary>
public static class VideoQuality
{
    public const int P240 = 6;
    public const int P360 = 16;
    public const int P480 = 32;
    public const int P720 = 64;
    public const int P720F60 = 74;
    public const int P1080 = 80;
    public const int AiRepair = 100;
    public const int P1080Plus = 112;
    public const int P1080F60 = 116;
    public const int K4 = 120;
    public const int Hdr = 125;
    public const int DolbyVision = 126;
    public const int K8 = 127;
    public const int HdrVivid = 129;
}

/// <summary>Well-known DASH audio ids.</summary>
public static class AudioQuality
{
    public const int K64 = 30216;
    public const int K132 = 30232;
    public const int K192 = 30280;
    public const int DolbyAtmos = 30250;
    public const int HiResLossless = 30251;
}

/// <summary>Video codec ids (<c>codecid</c>).</summary>
public static class VideoCodec
{
    public const int Avc = 7;
    public const int Hevc = 12;
    public const int Av1 = 13;
}

/// <summary>Parameters of a play URL request. Either <see cref="Bvid"/> or <see cref="Aid"/> is required.</summary>
public sealed record PlayUrlRequest
{
    public string? Bvid { get; init; }

    public long? Aid { get; init; }

    public required long Cid { get; init; }

    /// <summary>Preferred quality; with DASH the server still returns every quality the viewer may watch.</summary>
    public int Quality { get; init; } = VideoQuality.P1080;

    public PlayUrlFormat Format { get; init; } = PlayUrlFormat.AllDash;

    /// <summary>Allow 4K (<c>fourk=1</c>).</summary>
    public bool AllowFourK { get; init; } = true;

    /// <summary>
    /// <c>try_look=1</c>: lets anonymous viewers receive 720P/1080P trial streams, as the web player does for guests.
    /// Has no effect once logged in.
    /// </summary>
    public bool TryLook { get; init; }
}

/// <summary>Inclusive byte range inside an m4s file.</summary>
public readonly record struct ByteRange(long Start, long End)
{
    public long Length => End - Start + 1;

    /// <summary>Formats as an HTTP Range header value (<c>bytes=start-end</c>).</summary>
    public string ToRangeHeader() => $"bytes={Start}-{End}";

    public override string ToString() => $"{Start}-{End}";

    internal static ByteRange? Parse(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var dash = value.IndexOf('-');
        if (dash <= 0 ||
            !long.TryParse(value.AsSpan(0, dash), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var start) ||
            !long.TryParse(value.AsSpan(dash + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var end) ||
            end < start)
        {
            return null;
        }

        return new ByteRange(start, end);
    }
}

/// <summary>A DASH representation (video or audio).</summary>
public sealed record DashStream
{
    /// <summary>Quality id: <see cref="VideoQuality"/> for video, <see cref="AudioQuality"/> for audio.</summary>
    public int Id { get; init; }

    public required string BaseUrl { get; init; }

    public required IReadOnlyList<string> BackupUrls { get; init; }

    /// <summary>Required bandwidth as reported by the server.</summary>
    public long Bandwidth { get; init; }

    public string MimeType { get; init; } = string.Empty;

    public string Codecs { get; init; } = string.Empty;

    /// <summary><see cref="VideoCodec"/> id; 0 for audio.</summary>
    public int CodecId { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>Frame rate as sent by the server (e.g. "29.412"); empty for audio.</summary>
    public string FrameRate { get; init; } = string.Empty;

    public string? Sar { get; init; }

    public int StartWithSap { get; init; }

    /// <summary>ftyp + moov range.</summary>
    public ByteRange? Initialization { get; init; }

    /// <summary>sidx range.</summary>
    public ByteRange? IndexRange { get; init; }

    /// <summary>Base URL followed by backup URLs.</summary>
    public IEnumerable<string> AllUrls
    {
        get
        {
            yield return BaseUrl;
            foreach (var url in BackupUrls)
            {
                yield return url;
            }
        }
    }
}

/// <summary>A progressive (MP4) segment, returned only when DASH is unavailable.</summary>
public sealed record ProgressiveSegment(int Order, string Url, IReadOnlyList<string> BackupUrls, long SizeBytes, long LengthMilliseconds);

/// <summary>A selectable quality with its label and available codecs.</summary>
public sealed record QualityOption(int Quality, string Description, string? DisplayName, IReadOnlyList<string> Codecs);

/// <summary>
/// Loudness of a video's soundtrack as the server measured it with the first pass of FFmpeg loudnorm, and the
/// targets its players normalise to. Any value the server leaves out is null.
/// </summary>
public sealed record LoudnessInfo
{
    /// <summary>Integrated loudness, in LUFS.</summary>
    public required double MeasuredIntegrated { get; init; }

    /// <summary>True peak, in dBTP.</summary>
    public double? MeasuredTruePeak { get; init; }

    /// <summary>Loudness range, in LU.</summary>
    public double? MeasuredRange { get; init; }

    /// <summary>Gating threshold of the measurement, in LUFS.</summary>
    public double? MeasuredThreshold { get; init; }

    /// <summary>Default integrated loudness target, in LUFS.</summary>
    public double? TargetIntegrated { get; init; }

    /// <summary>Ceiling for true peaks after normalisation, in dBTP.</summary>
    public double? TargetTruePeak { get; init; }

    /// <summary>Integrated loudness target of the standard scene, in LUFS.</summary>
    public double? NormalTargetIntegrated { get; init; }

    /// <summary>Integrated loudness target of the high dynamic range scene, in LUFS.</summary>
    public double? HighDynamicTargetIntegrated { get; init; }

    /// <summary>Integrated loudness target for small speakers, in LUFS.</summary>
    public double? UndersizedTargetIntegrated { get; init; }
}

/// <summary>Play URL result of the web playurl API.</summary>
public sealed record PlayUrlInfo
{
    /// <summary>Quality the server selected by default.</summary>
    public int Quality { get; init; }

    public string Format { get; init; } = string.Empty;

    public long TimeLengthMilliseconds { get; init; }

    public int VideoCodecId { get; init; }

    /// <summary>accept_quality zipped with accept_description and support_formats.</summary>
    public required IReadOnlyList<QualityOption> AcceptQualities { get; init; }

    public bool IsDash { get; init; }

    public int DashDurationSeconds { get; init; }

    public double MinBufferTimeSeconds { get; init; }

    public required IReadOnlyList<DashStream> Videos { get; init; }

    public required IReadOnlyList<DashStream> Audios { get; init; }

    /// <summary>0 = none, 1 = Dolby audio, 2 = Dolby Atmos.</summary>
    public int DolbyType { get; init; }

    public required IReadOnlyList<DashStream> DolbyAudios { get; init; }

    public DashStream? FlacAudio { get; init; }

    /// <summary>Whether the Hi-Res lossless toggle should be shown.</summary>
    public bool FlacDisplay { get; init; }

    public required IReadOnlyList<ProgressiveSegment> ProgressiveSegments { get; init; }

    /// <summary>Earliest <c>deadline</c> of the stream URLs; request a new play URL before this time.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    public long LastPlayTimeMilliseconds { get; init; }

    public long LastPlayCid { get; init; }

    /// <summary>Measured loudness of the soundtrack; null when the server sends none or leaves out the integrated loudness.</summary>
    public LoudnessInfo? Loudness { get; init; }

    /// <summary>Every media URL in the response (all streams, base and backup).</summary>
    public IEnumerable<string> AllStreamUrls
    {
        get
        {
            foreach (var stream in Videos.Concat(Audios).Concat(DolbyAudios))
            {
                foreach (var url in stream.AllUrls)
                {
                    yield return url;
                }
            }

            if (FlacAudio is not null)
            {
                foreach (var url in FlacAudio.AllUrls)
                {
                    yield return url;
                }
            }

            foreach (var segment in ProgressiveSegments)
            {
                yield return segment.Url;
                foreach (var url in segment.BackupUrls)
                {
                    yield return url;
                }
            }
        }
    }
}
