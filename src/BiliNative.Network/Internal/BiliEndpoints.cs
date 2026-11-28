namespace BiliNative.Network.Internal;

internal static class BiliEndpoints
{
    public const string Api = "https://api.bilibili.com";

    public const string FingerSpi = Api + "/x/frontend/finger/spi";
    public const string GenWebTicket = Api + "/bapis/bilibili.api.ticket.v1.Ticket/GenWebTicket";
    public const string Nav = Api + "/x/web-interface/nav";
    public const string NavStat = Api + "/x/web-interface/nav/stat";

    public const string Passport = "https://passport.bilibili.com";
    public const string LoginQrGenerate = Passport + "/x/passport-login/web/qrcode/generate";
    public const string LoginQrPoll = Passport + "/x/passport-login/web/qrcode/poll";
    public const string Logout = Passport + "/login/exit/v2";

    public const string WatchLaterAdd = Api + "/x/v2/history/toview/add";
    public const string WatchLaterDelete = Api + "/x/v2/history/toview/del";
    public const string WatchLaterList = Api + "/x/v2/history/toview/web";
    public const string WatchLaterClear = Api + "/x/v2/history/toview/clear";

    public const string HistoryCursor = Api + "/x/web-interface/history/cursor";
    public const string HistorySearch = Api + "/x/web-interface/history/search";
    public const string HistoryDelete = Api + "/x/v2/history/delete";
    public const string HistoryReport = Api + "/x/v2/history/report";

    public const string ArchiveRelation = Api + "/x/web-interface/archive/relation";
    public const string ArchiveLike = Api + "/x/web-interface/archive/like";
    public const string ArchiveTriple = Api + "/x/web-interface/archive/like/triple";
    public const string CoinAdd = Api + "/x/web-interface/coin/add";
    public const string FavoriteDeal = Api + "/x/v3/fav/resource/deal";
    public const string RelationModify = Api + "/x/relation/modify";
    public const string RelationBatch = Api + "/x/relation/relations";

    public const string FavoriteFolders = Api + "/x/v3/fav/folder/created/list-all";
    public const string FavoriteResources = Api + "/x/v3/fav/resource/list";
    public const string FavoriteBatchDelete = Api + "/x/v3/fav/resource/batch-del";
    public const string FavoriteSubscriptions = Api + "/x/v3/fav/folder/collected/list";
    public const string FavoriteSeasonResources = Api + "/x/space/fav/season/list";
    public const string FavoriteSeasonUnsubscribe = Api + "/x/v3/fav/season/unfav";
    public const string FavoriteFolderUnsubscribe = Api + "/x/v3/fav/folder/unfav";

    public const string HomeFeed = Api + "/x/web-interface/wbi/index/top/feed/rcmd";

    public const string Popular = Api + "/x/web-interface/popular";
    public const string PopularSeriesList = Api + "/x/web-interface/popular/series/list";
    public const string PopularSeriesOne = Api + "/x/web-interface/popular/series/one";
    public const string PopularPrecious = Api + "/x/web-interface/popular/precious";
    public const string Ranking = Api + "/x/web-interface/ranking/v2";
    public const string PgcRanking = Api + "/pgc/web/rank/list";
    public const string PgcSeasonRanking = Api + "/pgc/season/rank/web/list";
    public const string PgcBangumiTab = Api + "/pgc/page/pc/bangumi/tab";
    public const string PgcCinemaTab = Api + "/pgc/page/pc/cinema/tab";
    public const string PgcSeason = Api + "/pgc/view/web/season";
    public const string PgcSeasonUserStatus = Api + "/pgc/view/web/season/user/status";
    public const string PgcPlayUrl = Api + "/pgc/player/web/v2/playurl";

    public const string LiveApi = "https://api.live.bilibili.com";
    public const string LiveAreaList = LiveApi + "/xlive/app-interface/v2/index/getAreaList";
    public const string LiveRecommendRooms = LiveApi + "/xlive/web-interface/v1/second/getUserRecommend";
    public const string LiveAreaRooms = LiveApi + "/room/v3/area/getRoomList";
    public const string LiveRoomInit = LiveApi + "/room/v1/Room/room_init";
    public const string LiveRoomInfo = LiveApi + "/room/v1/Room/get_info";
    public const string LiveRoomPlayInfo = LiveApi + "/xlive/web-room/v2/index/getRoomPlayInfo";
    public const string LiveDanmakuInfo = LiveApi + "/xlive/web-room/v1/index/getDanmuInfo";
    public const string ViewDetail = Api + "/x/web-interface/wbi/view/detail";
    public const string PlayUrl = Api + "/x/player/wbi/playurl";
    public const string PlayerInfo = Api + "/x/player/wbi/v2";
    public const string DanmakuSegment = Api + "/x/v2/dm/wbi/web/seg.so";
    public const string DanmakuPost = Api + "/x/v2/dm/post";

    public const string SearchDefault = Api + "/x/web-interface/wbi/search/default";
    public const string SearchSquare = Api + "/x/web-interface/wbi/search/square";
    public const string SearchSuggest = "https://s.search.bilibili.com/main/suggest";
    public const string SearchType = Api + "/x/web-interface/wbi/search/type";
    public const string SearchAll = Api + "/x/web-interface/wbi/search/all/v2";

    public const string SpaceAccInfo = Api + "/x/space/wbi/acc/info";
    public const string SpaceUpStat = Api + "/x/space/upstat";
    public const string SpaceArcSearch = Api + "/x/space/wbi/arc/search";
    public const string SeriesArchivesByKeywords = Api + "/x/series/recArchivesByKeywords";
    public const string RelationStat = Api + "/x/relation/stat";
    public const string UserCard = Api + "/x/web-interface/card";
    public const string DynamicFeedAll = Api + "/x/polymer/web-dynamic/v1/feed/all";
    public const string DynamicFeedSpace = Api + "/x/polymer/web-dynamic/v1/feed/space";
    public const string DynamicPortal = Api + "/x/polymer/web-dynamic/v1/portal";
    public const string DynamicThumb = Api + "/x/dynamic/feed/dyn/thumb";
}

/// <summary><c>web_location</c> values the web client sends from each page.</summary>
internal static class WebLocations
{
    public const string HomePage = "1430650";
    public const string VideoPage = "1315873";
    public const string SearchHeader = "333.1007";
    public const string SearchPage = "1430654";
    public const string WatchLater = "333.881";
    public const string Space = "1550101";
    public const string LiveRoom = "444.8";
    public const string DynamicPage = "333.1365";
    public const string SpaceDynamic = "333.1387";
}

/// <summary>A request description; the transport adds WBI / dm_img parameters at send time.</summary>
internal sealed class BiliRequest
{
    public required string Url { get; init; }

    public HttpMethod Method { get; init; } = HttpMethod.Get;

    public QueryParameters Query { get; init; } = new();

    /// <summary>Form fields of a POST body (<c>application/x-www-form-urlencoded</c>).</summary>
    public QueryParameters? Form { get; init; }

    /// <summary>JSON body of a POST (<c>application/json</c>); used instead of <see cref="Form"/>.</summary>
    public string? JsonBody { get; init; }

    /// <summary>Adds the session's CSRF token to the form under this field name right before sending.</summary>
    public string? CsrfField { get; init; }

    /// <summary>Return the envelope even when its code is not 0, for endpoints whose codes are part of the answer.</summary>
    public bool AcceptNonZeroCode { get; init; }

    /// <summary>Sign with WBI (<c>wts</c> + <c>w_rid</c>).</summary>
    public bool SignWbi { get; init; }

    /// <summary>Attach the dm_img_* fingerprint parameters before signing.</summary>
    public bool IncludeDmImg { get; init; }

    /// <summary>Referer of this request in place of the client's default (the web home page); Origin follows it.</summary>
    public Uri? Referrer { get; init; }

    /// <summary>Adds parameters that depend on the live session (e.g. buvid-derived values) right before sending.</summary>
    public Action<QueryParameters, Session.BiliSession>? ConfigureQuery { get; init; }
}
