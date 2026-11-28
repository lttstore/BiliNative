using System.Globalization;
using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>Home 直播 tab (areas and room lists) and live rooms: state, streams and message stream servers.</summary>
public sealed class LiveApi
{
    private readonly BiliTransport _transport;

    internal LiveApi(BiliTransport transport) => _transport = transport;

    /// <summary>Lists the parent areas with their sub-areas; the first group (id 0) is 推荐 with the hot sub-areas.</summary>
    public async Task<IReadOnlyList<LiveAreaGroup>> GetAreasAsync(CancellationToken cancellationToken = default)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.LiveAreaList,
                Query = new QueryParameters().Add("platform", "web"),
                SignWbi = true,
            },
            BiliJsonContext.Default.BiliResponseLiveAreaListData,
            cancellationToken).ConfigureAwait(false);
        return (data.List ?? [])
            .Select(group => new LiveAreaGroup(
                group.Id,
                group.Name ?? string.Empty,
                (group.Areas ?? []).Select(area => new LiveArea(area.Id, area.ParentId, area.Name ?? string.Empty)).ToList()))
            .ToList();
    }

    /// <summary>
    /// Fetches page <paramref name="page"/> (from 1) of the rooms of an area, most popular first. Parent area 0 with
    /// area 0 is the personalised recommend list.
    /// </summary>
    public async Task<LiveRoomPage> GetRoomsAsync(int parentAreaId, int areaId, int page, int pageSize = 20, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 30);
        LiveRoomListData data;
        if (parentAreaId == 0 && areaId == 0)
        {
            var query = new QueryParameters()
                .Add("page", page)
                .Add("page_size", pageSize)
                .Add("platform", "web");
            data = await _transport.GetDataAsync(
                new BiliRequest { Url = BiliEndpoints.LiveRecommendRooms, Query = query, SignWbi = true },
                BiliJsonContext.Default.BiliResponseLiveRoomListData,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var query = new QueryParameters()
                .Add("platform", "web")
                .Add("parent_area_id", parentAreaId)
                .Add("cate_id", 0)
                .Add("area_id", areaId)
                .Add("sort_type", "online")
                .Add("page", page)
                .Add("page_size", pageSize);
            data = await _transport.GetDataAsync(
                new BiliRequest { Url = BiliEndpoints.LiveAreaRooms, Query = query },
                BiliJsonContext.Default.BiliResponseLiveRoomListData,
                cancellationToken).ConfigureAwait(false);
        }

        var raw = data.List ?? [];
        var rooms = raw.Where(room => room.RoomId > 0).Select(ToRoom).ToList();
        var hasMore = data.HasMore is { } more ? more == 1 && raw.Count > 0 : raw.Count >= pageSize;
        return new LiveRoomPage(rooms, hasMore);
    }

    /// <summary>Resolves a short or long room id to the long id with its broadcast and access state.</summary>
    /// <exception cref="BiliApiException">60004 when the room does not exist.</exception>
    public async Task<LiveRoomStatus> GetRoomStatusAsync(long roomId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(roomId);
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.LiveRoomInit, Query = new QueryParameters().Add("id", roomId) },
            BiliJsonContext.Default.BiliResponseLiveRoomInitData,
            cancellationToken).ConfigureAwait(false);
        return new LiveRoomStatus(data.RoomId, data.ShortId, data.Uid, ToStatus(data.LiveStatus), data.IsHidden, data.IsLocked, data.Encrypted);
    }

    /// <summary>Title, area, popularity and covers of a room (short or long id).</summary>
    public async Task<LiveRoomInfo> GetRoomInfoAsync(long roomId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(roomId);
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.LiveRoomInfo, Query = new QueryParameters().Add("room_id", roomId) },
            BiliJsonContext.Default.BiliResponseLiveRoomInfoData,
            cancellationToken).ConfigureAwait(false);
        return new LiveRoomInfo(
            RoomId: data.RoomId,
            ShortId: data.ShortId,
            AnchorUid: data.Uid,
            Title: data.Title ?? string.Empty,
            Description: data.Description ?? string.Empty,
            Status: ToStatus(data.LiveStatus),
            LiveStartedAt: ParseChinaTime(data.LiveTime),
            Online: data.Online,
            Followers: data.Attention,
            IsPortrait: data.IsPortrait,
            AreaId: data.AreaId,
            AreaName: data.AreaName ?? string.Empty,
            ParentAreaId: data.ParentAreaId,
            ParentAreaName: data.ParentAreaName ?? string.Empty,
            CoverUrl: BiliImageUrl.Normalize(data.UserCover),
            KeyframeUrl: BiliImageUrl.Normalize(data.Keyframe),
            Tags: (data.Tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>
    /// Requests the streams of a room from <c>getRoomPlayInfo</c>. Each URL is host + base URL + signed query
    /// (<see cref="LiveStreamLine.Url"/>); they need the bilibili Referer and expire at
    /// <see cref="LivePlayInfo.ExpiresAt"/>. Anonymous viewers are capped at a lower quality than requested.
    /// </summary>
    public async Task<LivePlayInfo> GetPlayInfoAsync(LivePlayRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.RoomId);
        var query = new QueryParameters()
            .Add("room_id", request.RoomId)
            .Add("protocol", JoinCodes(request.Protocols.Select(p => (int)p)))
            .Add("format", JoinCodes(request.Formats.Select(f => (int)f)))
            .Add("codec", JoinCodes(request.Codecs.Select(c => (int)c)))
            .Add("qn", request.Quality)
            .Add("platform", "web")
            .Add("ptype", 8)
            .Add("dolby", 5)
            .Add("panorama", 1);
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.LiveRoomPlayInfo, Query = query },
            BiliJsonContext.Default.BiliResponseLiveRoomPlayInfoData,
            cancellationToken).ConfigureAwait(false);

        var playUrl = data.PlayUrlInfo?.PlayUrl;
        var streams = new List<LiveStream>();
        foreach (var stream in playUrl?.Streams ?? [])
        {
            if (ParseProtocol(stream.ProtocolName) is not { } protocol)
            {
                continue;
            }
            foreach (var format in stream.Formats ?? [])
            {
                if (ParseFormat(format.FormatName) is not { } container)
                {
                    continue;
                }
                foreach (var codec in format.Codecs ?? [])
                {
                    if (ParseCodec(codec.CodecName) is not { } videoCodec || string.IsNullOrEmpty(codec.BaseUrl))
                    {
                        continue;
                    }
                    var lines = (codec.UrlInfo ?? [])
                        .Where(u => !string.IsNullOrEmpty(u.Host))
                        .Select(u => new LiveStreamLine(u.Host!, u.Host + codec.BaseUrl + u.Extra, u.StreamTtl))
                        .ToList();
                    if (lines.Count > 0)
                    {
                        streams.Add(new LiveStream(protocol, container, videoCodec, codec.CurrentQn, codec.AcceptQn ?? [], lines, codec.HdrQn, codec.DolbyType));
                    }
                }
            }
        }

        return new LivePlayInfo(
            RoomId: data.RoomId,
            ShortId: data.ShortId,
            AnchorUid: data.Uid,
            Status: ToStatus(data.LiveStatus),
            LiveStartedAt: data.LiveTime > 0 ? DateTimeOffset.FromUnixTimeSeconds(data.LiveTime) : null,
            IsPortrait: data.IsPortrait,
            IsHidden: data.IsHidden,
            IsLocked: data.IsLocked,
            IsEncrypted: data.Encrypted && !data.PasswordVerified,
            Qualities: (playUrl?.QualityDescriptions ?? []).Select(q => new LiveQualityOption(q.Qn, q.Desc ?? q.Qn.ToString(CultureInfo.InvariantCulture))).ToList(),
            Streams: streams,
            ExpiresAt: GetEarliestExpiry(streams));
    }

    /// <summary>
    /// Fetches the token and servers of a room's message stream (<c>getDanmuInfo</c>, WBI signed). Fetch it again
    /// before every reconnect.
    /// </summary>
    public async Task<LiveDanmakuServerInfo> GetDanmakuServerInfoAsync(long roomId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(roomId);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.LiveDanmakuInfo,
                Query = new QueryParameters().Add("id", roomId).Add("type", 0).Add("web_location", WebLocations.LiveRoom),
                SignWbi = true,
            },
            BiliJsonContext.Default.BiliResponseLiveDanmakuInfoData,
            cancellationToken).ConfigureAwait(false);
        var hosts = (data.Hosts ?? [])
            .Where(h => !string.IsNullOrEmpty(h.Host) && h.WssPort > 0)
            .Select(h => new LiveDanmakuHost(h.Host!, h.Port, h.WssPort, h.WsPort))
            .ToList();
        return new LiveDanmakuServerInfo(data.Token!, hosts);
    }

    private static string JoinCodes(IEnumerable<int> codes) => string.Join(',', codes.Distinct());

    private static LiveStatus ToStatus(int status) => status switch
    {
        1 => LiveStatus.Live,
        2 => LiveStatus.Rotation,
        _ => LiveStatus.Offline,
    };

    private static LiveStreamProtocol? ParseProtocol(string? name) => name switch
    {
        "http_stream" => LiveStreamProtocol.HttpStream,
        "http_hls" => LiveStreamProtocol.HttpHls,
        _ => null,
    };

    private static LiveStreamFormat? ParseFormat(string? name) => name switch
    {
        "flv" => LiveStreamFormat.Flv,
        "ts" => LiveStreamFormat.Ts,
        "fmp4" => LiveStreamFormat.Fmp4,
        _ => null,
    };

    private static LiveStreamCodec? ParseCodec(string? name) => name switch
    {
        "avc" => LiveStreamCodec.Avc,
        "hevc" => LiveStreamCodec.Hevc,
        "av1" => LiveStreamCodec.Av1,
        _ => null,
    };

    private static DateTimeOffset? ParseChinaTime(string? value) =>
        DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? new DateTimeOffset(local, TimeSpan.FromHours(8))
            : null;

    private static DateTimeOffset? GetEarliestExpiry(IEnumerable<LiveStream> streams)
    {
        long? earliest = null;
        foreach (var line in streams.SelectMany(s => s.Lines))
        {
            if (Uri.TryCreate(line.Url, UriKind.Absolute, out var url) &&
                long.TryParse(UrlQuery.GetValue(url, "expires"), NumberStyles.None, CultureInfo.InvariantCulture, out var expires) &&
                expires > 0 &&
                (earliest is null || expires < earliest))
            {
                earliest = expires;
            }
        }
        return earliest is { } value ? DateTimeOffset.FromUnixTimeSeconds(value) : null;
    }

    private static LiveRoom ToRoom(LiveRoomDto room) => new(
        room.RoomId,
        room.Title ?? string.Empty,
        BiliImageUrl.Normalize(string.IsNullOrEmpty(room.UserCover) ? room.SystemCover : room.UserCover),
        room.UserName ?? string.Empty,
        BiliImageUrl.Normalize(room.Face),
        room.Online,
        room.AreaName ?? string.Empty);
}
