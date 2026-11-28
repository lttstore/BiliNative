using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal sealed class LiveRoomInitData : BiliPayload
{
    [JsonPropertyName("room_id")]
    public long RoomId { get; init; }

    [JsonPropertyName("short_id")]
    public long ShortId { get; init; }

    [JsonPropertyName("uid")]
    public long Uid { get; init; }

    [JsonPropertyName("live_status")]
    public int LiveStatus { get; init; }

    [JsonPropertyName("is_hidden")]
    public bool IsHidden { get; init; }

    [JsonPropertyName("is_locked")]
    public bool IsLocked { get; init; }

    [JsonPropertyName("encrypted")]
    public bool Encrypted { get; init; }

    internal override bool HasContent() => RoomId > 0;
}

internal sealed class LiveRoomInfoData : BiliPayload
{
    [JsonPropertyName("room_id")]
    public long RoomId { get; init; }

    [JsonPropertyName("short_id")]
    public long ShortId { get; init; }

    [JsonPropertyName("uid")]
    public long Uid { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("live_status")]
    public int LiveStatus { get; init; }

    /// <summary>Start time as <c>yyyy-MM-dd HH:mm:ss</c> in China time; <c>0000-00-00 00:00:00</c> while offline.</summary>
    [JsonPropertyName("live_time")]
    public string? LiveTime { get; init; }

    [JsonPropertyName("online")]
    public long Online { get; init; }

    [JsonPropertyName("attention")]
    public long Attention { get; init; }

    [JsonPropertyName("is_portrait")]
    public bool IsPortrait { get; init; }

    [JsonPropertyName("area_id")]
    public int AreaId { get; init; }

    [JsonPropertyName("area_name")]
    public string? AreaName { get; init; }

    [JsonPropertyName("parent_area_id")]
    public int ParentAreaId { get; init; }

    [JsonPropertyName("parent_area_name")]
    public string? ParentAreaName { get; init; }

    [JsonPropertyName("user_cover")]
    public string? UserCover { get; init; }

    [JsonPropertyName("keyframe")]
    public string? Keyframe { get; init; }

    [JsonPropertyName("tags")]
    public string? Tags { get; init; }

    internal override bool HasContent() => RoomId > 0;
}

internal sealed class LiveRoomPlayInfoData : BiliPayload
{
    [JsonPropertyName("room_id")]
    public long RoomId { get; init; }

    [JsonPropertyName("short_id")]
    public long ShortId { get; init; }

    [JsonPropertyName("uid")]
    public long Uid { get; init; }

    [JsonPropertyName("live_status")]
    public int LiveStatus { get; init; }

    [JsonPropertyName("live_time")]
    public long LiveTime { get; init; }

    [JsonPropertyName("is_portrait")]
    public bool IsPortrait { get; init; }

    [JsonPropertyName("is_hidden")]
    public bool IsHidden { get; init; }

    [JsonPropertyName("is_locked")]
    public bool IsLocked { get; init; }

    [JsonPropertyName("encrypted")]
    public bool Encrypted { get; init; }

    [JsonPropertyName("pwd_verified")]
    public bool PasswordVerified { get; init; }

    [JsonPropertyName("playurl_info")]
    public LivePlayUrlInfoDto? PlayUrlInfo { get; init; }

    internal override bool HasContent() => RoomId > 0;
}

internal sealed class LivePlayUrlInfoDto
{
    [JsonPropertyName("playurl")]
    public LivePlayUrlDto? PlayUrl { get; init; }
}

internal sealed class LivePlayUrlDto
{
    [JsonPropertyName("g_qn_desc")]
    public List<LiveQualityDescDto>? QualityDescriptions { get; init; }

    [JsonPropertyName("stream")]
    public List<LiveStreamDto>? Streams { get; init; }
}

internal sealed class LiveQualityDescDto
{
    [JsonPropertyName("qn")]
    public int Qn { get; init; }

    [JsonPropertyName("desc")]
    public string? Desc { get; init; }
}

internal sealed class LiveStreamDto
{
    /// <summary><c>http_stream</c> or <c>http_hls</c>.</summary>
    [JsonPropertyName("protocol_name")]
    public string? ProtocolName { get; init; }

    [JsonPropertyName("format")]
    public List<LiveFormatDto>? Formats { get; init; }
}

internal sealed class LiveFormatDto
{
    /// <summary><c>flv</c>, <c>ts</c> or <c>fmp4</c>.</summary>
    [JsonPropertyName("format_name")]
    public string? FormatName { get; init; }

    [JsonPropertyName("codec")]
    public List<LiveCodecDto>? Codecs { get; init; }
}

internal sealed class LiveCodecDto
{
    /// <summary><c>avc</c>, <c>hevc</c> or <c>av1</c>.</summary>
    [JsonPropertyName("codec_name")]
    public string? CodecName { get; init; }

    [JsonPropertyName("current_qn")]
    public int CurrentQn { get; init; }

    [JsonPropertyName("accept_qn")]
    public List<int>? AcceptQn { get; init; }

    [JsonPropertyName("base_url")]
    public string? BaseUrl { get; init; }

    [JsonPropertyName("url_info")]
    public List<LiveUrlInfoDto>? UrlInfo { get; init; }

    [JsonPropertyName("hdr_qn")]
    public int? HdrQn { get; init; }

    [JsonPropertyName("dolby_type")]
    public int DolbyType { get; init; }
}

internal sealed class LiveUrlInfoDto
{
    [JsonPropertyName("host")]
    public string? Host { get; init; }

    [JsonPropertyName("extra")]
    public string? Extra { get; init; }

    [JsonPropertyName("stream_ttl")]
    public int StreamTtl { get; init; }
}

internal sealed class LiveDanmakuInfoData : BiliPayload
{
    [JsonPropertyName("token")]
    public string? Token { get; init; }

    [JsonPropertyName("host_list")]
    public List<LiveDanmakuHostDto>? Hosts { get; init; }

    [JsonPropertyName("max_delay")]
    public int MaxDelay { get; init; }

    internal override bool HasContent() => !string.IsNullOrEmpty(Token);
}

internal sealed class LiveDanmakuHostDto
{
    [JsonPropertyName("host")]
    public string? Host { get; init; }

    [JsonPropertyName("port")]
    public int Port { get; init; }

    [JsonPropertyName("wss_port")]
    public int WssPort { get; init; }

    [JsonPropertyName("ws_port")]
    public int WsPort { get; init; }
}
