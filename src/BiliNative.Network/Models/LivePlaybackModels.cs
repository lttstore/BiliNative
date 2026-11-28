namespace BiliNative.Network.Models;

/// <summary>Broadcast state of a live room (<c>live_status</c>).</summary>
public enum LiveStatus
{
    Offline = 0,
    Live = 1,

    /// <summary>轮播: the room replays recorded videos while the anchor is offline.</summary>
    Rotation = 2,
}

/// <summary>Light state of a room, resolved from its short or long id.</summary>
/// <param name="RoomId">Long room id; every other live API expects this one.</param>
/// <param name="ShortId">Short (vanity) id; 0 when the room has none.</param>
/// <param name="IsEncrypted">The room needs a password.</param>
public sealed record LiveRoomStatus(long RoomId, long ShortId, long AnchorUid, LiveStatus Status, bool IsHidden, bool IsLocked, bool IsEncrypted);

/// <summary>Room information shown around the player.</summary>
/// <param name="LiveStartedAt">When the current broadcast began; null while offline.</param>
/// <param name="Online">Popularity figure of the room (人气), not a head count.</param>
/// <param name="Followers">Followers of the anchor.</param>
/// <param name="CoverUrl">Room cover (https); empty when none.</param>
/// <param name="KeyframeUrl">Latest key frame (https); empty when none.</param>
public sealed record LiveRoomInfo(
    long RoomId,
    long ShortId,
    long AnchorUid,
    string Title,
    string Description,
    LiveStatus Status,
    DateTimeOffset? LiveStartedAt,
    long Online,
    long Followers,
    bool IsPortrait,
    int AreaId,
    string AreaName,
    int ParentAreaId,
    string ParentAreaName,
    string CoverUrl,
    string KeyframeUrl,
    IReadOnlyList<string> Tags)
{
    public string Url => $"https://live.bilibili.com/{RoomId}";
}

/// <summary>Delivery protocol of a live stream (<c>protocol</c> 0 / 1).</summary>
public enum LiveStreamProtocol
{
    /// <summary><c>http_stream</c>: one long HTTP response (FLV).</summary>
    HttpStream = 0,

    /// <summary><c>http_hls</c>: an HLS playlist of TS or fMP4 segments.</summary>
    HttpHls = 1,
}

/// <summary>Container of a live stream (<c>format</c> 0 / 1 / 2).</summary>
public enum LiveStreamFormat
{
    Flv = 0,
    Ts = 1,
    Fmp4 = 2,
}

/// <summary>Video codec of a live stream (<c>codec</c> 0 / 1 / 2).</summary>
public enum LiveStreamCodec
{
    Avc = 0,
    Hevc = 1,
    Av1 = 2,
}

/// <summary>Well-known live <c>qn</c> values.</summary>
public static class LiveQuality
{
    public const int Smooth = 80;
    public const int High = 150;
    public const int Ultra = 250;
    public const int BluRay = 400;
    public const int Original = 10000;
    public const int K2 = 15000;
    public const int K4 = 20000;
    public const int Dolby = 30000;
}

/// <summary>A quality the room offers, e.g. 10000 原画.</summary>
public sealed record LiveQualityOption(int Qn, string Description);

/// <summary>One CDN line of a stream.</summary>
/// <param name="Host">Scheme and host, e.g. <c>https://d1--cn-gotcha04.bilivideo.com</c>.</param>
/// <param name="Url">Full stream URL: host, base URL and signed query joined.</param>
public sealed record LiveStreamLine(string Host, string Url, int StreamTtl);

/// <summary>A stream of one protocol, container and codec at <see cref="CurrentQn"/>.</summary>
/// <param name="CurrentQn">Quality the URLs deliver; may be lower than requested.</param>
/// <param name="AcceptQn">Qualities this protocol / container / codec can be requested in.</param>
/// <param name="Lines">CDN lines, preferred first.</param>
/// <param name="HdrQn">Quality delivered in HDR; null when none.</param>
public sealed record LiveStream(
    LiveStreamProtocol Protocol,
    LiveStreamFormat Format,
    LiveStreamCodec Codec,
    int CurrentQn,
    IReadOnlyList<int> AcceptQn,
    IReadOnlyList<LiveStreamLine> Lines,
    int? HdrQn,
    int DolbyType);

/// <summary>Parameters of a live stream request.</summary>
public sealed record LivePlayRequest
{
    public required long RoomId { get; init; }

    /// <summary>Requested quality; the server falls back to the best it allows the viewer.</summary>
    public int Quality { get; init; } = LiveQuality.Original;

    public IReadOnlyList<LiveStreamProtocol> Protocols { get; init; } = [LiveStreamProtocol.HttpStream, LiveStreamProtocol.HttpHls];

    public IReadOnlyList<LiveStreamFormat> Formats { get; init; } = [LiveStreamFormat.Flv, LiveStreamFormat.Ts, LiveStreamFormat.Fmp4];

    public IReadOnlyList<LiveStreamCodec> Codecs { get; init; } = [LiveStreamCodec.Avc, LiveStreamCodec.Hevc, LiveStreamCodec.Av1];
}

/// <summary>Streams of a live room.</summary>
/// <param name="Streams">Every protocol / container / codec combination offered; empty while offline.</param>
/// <param name="ExpiresAt">Earliest <c>expires</c> of the stream URLs; request new ones before this time.</param>
public sealed record LivePlayInfo(
    long RoomId,
    long ShortId,
    long AnchorUid,
    LiveStatus Status,
    DateTimeOffset? LiveStartedAt,
    bool IsPortrait,
    bool IsHidden,
    bool IsLocked,
    bool IsEncrypted,
    IReadOnlyList<LiveQualityOption> Qualities,
    IReadOnlyList<LiveStream> Streams,
    DateTimeOffset? ExpiresAt)
{
    /// <summary>The stream of a protocol, container and codec; null when not offered.</summary>
    public LiveStream? Find(LiveStreamProtocol protocol, LiveStreamFormat format, LiveStreamCodec codec) =>
        Streams.FirstOrDefault(s => s.Protocol == protocol && s.Format == format && s.Codec == codec);
}

/// <summary>A danmaku (message stream) server.</summary>
public sealed record LiveDanmakuHost(string Host, int Port, int WssPort, int WsPort)
{
    /// <summary>The secure WebSocket endpoint, <c>wss://host:wss_port/sub</c>.</summary>
    public Uri WebSocketUri => new($"wss://{Host}:{WssPort}/sub");
}

/// <summary>Credentials and servers of a room's message stream.</summary>
/// <param name="Token">Key of the authentication packet; valid for one connection attempt window.</param>
public sealed record LiveDanmakuServerInfo(string Token, IReadOnlyList<LiveDanmakuHost> Hosts);
