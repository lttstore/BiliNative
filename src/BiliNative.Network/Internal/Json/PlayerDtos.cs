using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal class PlayUrlData : BiliPayload
{
    [JsonPropertyName("quality")]
    public int Quality { get; init; }

    [JsonPropertyName("format")]
    public string? Format { get; init; }

    [JsonPropertyName("timelength")]
    public long TimeLength { get; init; }

    [JsonPropertyName("accept_description")]
    public List<string>? AcceptDescription { get; init; }

    [JsonPropertyName("accept_quality")]
    public List<int>? AcceptQuality { get; init; }

    [JsonPropertyName("video_codecid")]
    public int VideoCodecId { get; init; }

    [JsonPropertyName("dash")]
    public DashDto? Dash { get; init; }

    [JsonPropertyName("durl")]
    public List<DurlDto>? Durl { get; init; }

    [JsonPropertyName("support_formats")]
    public List<SupportFormatDto>? SupportFormats { get; init; }

    [JsonPropertyName("last_play_time")]
    public long LastPlayTime { get; init; }

    [JsonPropertyName("last_play_cid")]
    public long LastPlayCid { get; init; }

    /// <summary>Sent when the request asks for <c>voice_balance</c>; absent for videos the server has not measured.</summary>
    [JsonPropertyName("volume")]
    public VolumeDto? Volume { get; init; }

    internal override bool HasContent() => Dash is not null || Durl is { Count: > 0 };
}

/// <summary>
/// Loudness measured by the first pass of FFmpeg loudnorm. Values arrive as numbers or as strings (the scene
/// targets always as strings), so every field is read as text and parsed when mapped.
/// </summary>
internal sealed class VolumeDto
{
    [JsonPropertyName("measured_i")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? MeasuredI { get; init; }

    [JsonPropertyName("measured_lra")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? MeasuredLra { get; init; }

    [JsonPropertyName("measured_tp")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? MeasuredTp { get; init; }

    [JsonPropertyName("measured_threshold")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? MeasuredThreshold { get; init; }

    [JsonPropertyName("target_offset")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? TargetOffset { get; init; }

    [JsonPropertyName("target_i")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? TargetI { get; init; }

    [JsonPropertyName("target_tp")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? TargetTp { get; init; }

    [JsonPropertyName("multi_scene_args")]
    public VolumeSceneDto? MultiSceneArgs { get; init; }
}

internal sealed class VolumeSceneDto
{
    [JsonPropertyName("normal_target_i")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? NormalTargetI { get; init; }

    [JsonPropertyName("high_dynamic_target_i")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? HighDynamicTargetI { get; init; }

    [JsonPropertyName("undersized_target_i")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? UndersizedTargetI { get; init; }
}

internal sealed class DashDto
{
    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    [JsonPropertyName("min_buffer_time")]
    public double MinBufferTime { get; init; }

    [JsonPropertyName("video")]
    public List<DashStreamDto>? Video { get; init; }

    [JsonPropertyName("audio")]
    public List<DashStreamDto>? Audio { get; init; }

    [JsonPropertyName("dolby")]
    public DolbyDto? Dolby { get; init; }

    [JsonPropertyName("flac")]
    public FlacDto? Flac { get; init; }
}

internal sealed class DashStreamDto
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("baseUrl")]
    public string? BaseUrlCamel { get; init; }

    [JsonPropertyName("base_url")]
    public string? BaseUrlSnake { get; init; }

    [JsonPropertyName("backupUrl")]
    public List<string>? BackupUrlCamel { get; init; }

    [JsonPropertyName("backup_url")]
    public List<string>? BackupUrlSnake { get; init; }

    [JsonPropertyName("bandwidth")]
    public long Bandwidth { get; init; }

    [JsonPropertyName("mimeType")]
    public string? MimeTypeCamel { get; init; }

    [JsonPropertyName("mime_type")]
    public string? MimeTypeSnake { get; init; }

    [JsonPropertyName("codecs")]
    public string? Codecs { get; init; }

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("frameRate")]
    public string? FrameRateCamel { get; init; }

    [JsonPropertyName("frame_rate")]
    public string? FrameRateSnake { get; init; }

    [JsonPropertyName("sar")]
    public string? Sar { get; init; }

    [JsonPropertyName("startWithSap")]
    public int StartWithSap { get; init; }

    [JsonPropertyName("segment_base")]
    public SegmentBaseDto? SegmentBase { get; init; }

    [JsonPropertyName("SegmentBase")]
    public SegmentBaseCamelDto? SegmentBaseCamel { get; init; }

    [JsonPropertyName("codecid")]
    public int CodecId { get; init; }
}

internal sealed class SegmentBaseDto
{
    [JsonPropertyName("initialization")]
    public string? Initialization { get; init; }

    [JsonPropertyName("index_range")]
    public string? IndexRange { get; init; }
}

internal sealed class SegmentBaseCamelDto
{
    [JsonPropertyName("Initialization")]
    public string? Initialization { get; init; }

    [JsonPropertyName("indexRange")]
    public string? IndexRange { get; init; }
}

internal sealed class DolbyDto
{
    [JsonPropertyName("type")]
    public int Type { get; init; }

    [JsonPropertyName("audio")]
    public List<DashStreamDto>? Audio { get; init; }
}

internal sealed class FlacDto
{
    [JsonPropertyName("display")]
    public bool Display { get; init; }

    [JsonPropertyName("audio")]
    public DashStreamDto? Audio { get; init; }
}

internal sealed class DurlDto
{
    [JsonPropertyName("order")]
    public int Order { get; init; }

    [JsonPropertyName("length")]
    public long Length { get; init; }

    [JsonPropertyName("size")]
    public long Size { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("backup_url")]
    public List<string>? BackupUrl { get; init; }
}

internal sealed class SupportFormatDto
{
    [JsonPropertyName("quality")]
    public int Quality { get; init; }

    [JsonPropertyName("format")]
    public string? Format { get; init; }

    [JsonPropertyName("new_description")]
    public string? NewDescription { get; init; }

    [JsonPropertyName("display_desc")]
    public string? DisplayDesc { get; init; }

    [JsonPropertyName("superscript")]
    public string? Superscript { get; init; }

    [JsonPropertyName("codecs")]
    public List<string>? Codecs { get; init; }
}

internal sealed class PlayerInfoData : BiliPayload
{
    /// <summary>Absent when the part has no danmaku mask.</summary>
    [JsonPropertyName("dm_mask")]
    public DanmakuMaskDto? DmMask { get; init; }

    /// <summary>Empty when the part has no chapters.</summary>
    [JsonPropertyName("view_points")]
    public List<ViewPointDto>? ViewPoints { get; init; }
}

internal sealed class ViewPointDto
{
    [JsonPropertyName("type")]
    public int Type { get; init; }

    /// <summary>Seconds.</summary>
    [JsonPropertyName("from")]
    public double From { get; init; }

    /// <summary>Seconds.</summary>
    [JsonPropertyName("to")]
    public double To { get; init; }

    [JsonPropertyName("content")]
    public string? Content { get; init; }

    [JsonPropertyName("imgUrl")]
    public string? ImageUrl { get; init; }
}

internal sealed class DanmakuMaskDto
{
    [JsonPropertyName("cid")]
    public long Cid { get; init; }

    [JsonPropertyName("plat")]
    public int Plat { get; init; }

    [JsonPropertyName("fps")]
    public int Fps { get; init; }

    [JsonPropertyName("mask_url")]
    public string? MaskUrl { get; init; }
}