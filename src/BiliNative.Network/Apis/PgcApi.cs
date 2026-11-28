using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>Home 追番 / 影视 tabs, season details and episode streams.</summary>
public sealed class PgcApi
{
    private readonly BiliTransport _transport;

    internal PgcApi(BiliTransport transport) => _transport = transport;

    /// <summary>
    /// Fetches the sections of a PGC home tab. Without <paramref name="cursor"/> every section is returned; with the
    /// <see cref="PgcTabPage.NextCursor"/> of a previous answer only the next 猜你喜欢 page is.
    /// </summary>
    public async Task<PgcTabPage> GetTabAsync(PgcTabKind kind, string? cursor = null, CancellationToken cancellationToken = default)
    {
        var query = new QueryParameters();
        if (cursor is null)
        {
            query.Add("is_refresh", 0);
        }
        else
        {
            query.Add("cursor", cursor).Add("is_refresh", 1);
        }

        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = kind == PgcTabKind.Bangumi ? BiliEndpoints.PgcBangumiTab : BiliEndpoints.PgcCinemaTab,
                Query = query,
            },
            BiliJsonContext.Default.BiliResponsePgcTabData,
            cancellationToken).ConfigureAwait(false);

        var modules = new List<PgcModule>();
        foreach (var module in data.Modules ?? [])
        {
            if (ParseStyle(module.Style) is not { } style)
            {
                continue;
            }
            var items = (module.Items ?? [])
                .Where(item => item.SeasonId > 0)
                .Select(item => ToCard(item, style))
                .ToList();
            modules.Add(new PgcModule(module.ModuleId, module.Title ?? string.Empty, style, items));
        }
        return new PgcTabPage(modules, data.HasNext == 1, data.NextCursor ?? string.Empty);
    }

    /// <summary>Fetches a season with its episodes, sections and the viewer's status in it.</summary>
    /// <exception cref="BiliApiException">-404 when the season does not exist.</exception>
    public Task<PgcSeason> GetSeasonAsync(long seasonId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seasonId);
        return FetchSeasonAsync(new QueryParameters().Add("season_id", seasonId), cancellationToken);
    }

    /// <summary>Fetches the season an episode belongs to; the episode is found with <see cref="PgcSeason.FindEpisode"/>.</summary>
    /// <exception cref="BiliApiException">-404 when the episode does not exist.</exception>
    public Task<PgcSeason> GetSeasonByEpisodeAsync(long episodeId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(episodeId);
        return FetchSeasonAsync(new QueryParameters().Add("ep_id", episodeId), cancellationToken);
    }

    /// <summary>The viewer's follow state and watch progress in a season, without the episode list.</summary>
    public async Task<PgcUserStatus> GetUserStatusAsync(long seasonId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seasonId);
        var response = await _transport.SendAsync(
            new BiliRequest { Url = BiliEndpoints.PgcSeasonUserStatus, Query = new QueryParameters().Add("season_id", seasonId) },
            BiliJsonContext.Default.PgcResponsePgcUserStatusData,
            cancellationToken).ConfigureAwait(false);
        return ToUserStatus(response.Result);
    }

    /// <summary>
    /// Requests the streams of an episode from <c>/pgc/player/web/v2/playurl</c>. Stream URLs need the bilibili
    /// Referer and expire at <see cref="PlayUrlInfo.ExpiresAt"/>. Viewers without the right to the whole episode
    /// receive a preview (<see cref="PgcPlayUrl.IsPreview"/>).
    /// </summary>
    /// <exception cref="BiliApiException">
    /// <see cref="BiliErrorCodes.PgcPlaybackDenied"/> when the region or the account may not play the episode at all.
    /// </exception>
    public async Task<PgcPlayUrl> GetPlayUrlAsync(PgcPlayUrlRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.EpisodeId);

        var query = new QueryParameters().Add("ep_id", request.EpisodeId);
        if (request.Cid > 0)
        {
            query.Add("cid", request.Cid);
        }
        query.Add("qn", request.Quality)
            .Add("fnver", 0)
            .Add("fnval", (int)request.Format)
            .Add("fourk", request.AllowFourK ? 1 : 0)
            .Add("from_client", "BROWSER")
            .Add("drm_tech_type", 2);

        var response = await _transport.SendAsync(
            new BiliRequest { Url = BiliEndpoints.PgcPlayUrl, Query = query },
            BiliJsonContext.Default.PgcResponsePgcPlayUrlData,
            cancellationToken).ConfigureAwait(false);
        var data = response.Result!;
        if (data.VideoInfo is not { } video || !video.HasContent())
        {
            // Outside the licensed region the answer is code 0 with play_detail PLAY_NONE and the reason.
            throw new BiliApiException(
                data.PlayCheck?.PlayDetail == "PLAY_NONE" ? BiliErrorCodes.PgcPlaybackDenied : BiliErrorCodes.InvalidResponse,
                data.PlayCheck?.LimitPlayReason ?? data.PlayCheck?.PlayDetail ?? "Response has no video_info",
                BiliHttp.GetEndpoint(BiliEndpoints.PgcPlayUrl));
        }

        var episode = data.Business?.Episode;
        var user = data.Business?.UserStatus;
        var clips = (video.Clips ?? [])
            .Where(c => c.End > c.Start)
            .Select(c => new PgcClip(
                c.ClipType switch
                {
                    "CLIP_TYPE_OP" => PgcClipKind.Opening,
                    "CLIP_TYPE_ED" => PgcClipKind.Ending,
                    _ => PgcClipKind.Other,
                },
                new PgcTimeRange(c.Start, c.End),
                c.ToastText ?? string.Empty))
            .ToList();
        return new PgcPlayUrl(
            Stream: PlayerApi.Map(video),
            EpisodeId: episode?.EpisodeId is > 0 ? episode.EpisodeId : request.EpisodeId,
            SeasonId: data.Business?.Season?.SeasonId ?? 0,
            SeasonType: ToSeasonType(data.Business?.Season?.SeasonType ?? 0),
            Aid: episode?.Aid ?? 0,
            Bvid: episode?.Bvid ?? string.Empty,
            Cid: episode?.Cid is > 0 ? episode.Cid : request.Cid,
            IsPreview: video.IsPreview == 1 || data.PlayCheck?.PlayDetail == "PLAY_PREVIEW",
            EpisodeStatus: episode?.Status ?? video.Status,
            IsDrm: video.IsDrm,
            IsVipViewer: user?.VipInfo?.RealVip ?? false,
            Clips: clips,
            LastEpisodeId: user?.WatchProgress?.LastEpisodeId ?? 0,
            LastPositionMilliseconds: user?.WatchProgress?.LastTime ?? 0);
    }

    private async Task<PgcSeason> FetchSeasonAsync(QueryParameters query, CancellationToken cancellationToken)
    {
        var response = await _transport.SendAsync(
            new BiliRequest { Url = BiliEndpoints.PgcSeason, Query = query },
            BiliJsonContext.Default.PgcResponsePgcSeasonData,
            cancellationToken).ConfigureAwait(false);
        var data = response.Result!;
        var stat = data.Stat;
        var rights = data.Rights;
        return new PgcSeason(
            SeasonId: data.SeasonId,
            MediaId: data.MediaId,
            Type: ToSeasonType(data.Type),
            Title: data.Title ?? string.Empty,
            SeasonTitle: data.SeasonTitle ?? string.Empty,
            CoverUrl: BiliImageUrl.Normalize(data.Cover),
            Evaluate: data.Evaluate ?? string.Empty,
            Styles: data.Styles ?? [],
            Areas: (data.Areas ?? []).Select(a => a.Name ?? string.Empty).Where(n => n.Length > 0).ToList(),
            Score: data.Rating?.Score ?? 0,
            IsFinished: data.Publish?.IsFinish == 1,
            UpdateNote: data.NewEpisode?.Desc ?? string.Empty,
            PaymentTip: string.IsNullOrWhiteSpace(data.Payment?.Tip) ? null : data.Payment.Tip,
            Stat: new PgcSeasonStat(
                stat?.Views ?? 0,
                stat?.Danmakus ?? 0,
                stat?.Coins ?? 0,
                stat?.Likes ?? 0,
                stat?.Reply ?? 0,
                stat?.Share ?? 0,
                stat?.Favorites ?? 0,
                stat?.FollowText ?? string.Empty),
            Rights: new PgcSeasonRights(
                CanWatch: rights?.CanWatch == 1,
                AllowDownload: rights?.AllowDownload == 1,
                OnlyVipDownload: rights?.OnlyVipDownload == 1,
                AllowComments: rights?.AllowReview == 1),
            UserStatus: ToUserStatus(data.UserStatus),
            Episodes: (data.Episodes ?? []).Where(e => e.EpisodeId > 0).Select(ToEpisode).ToList(),
            Sections: (data.Sections ?? [])
                .Select(s => new PgcSection(s.Id, s.Title ?? string.Empty, s.Type, (s.Episodes ?? []).Where(e => e.EpisodeId > 0).Select(ToEpisode).ToList()))
                .Where(s => s.Episodes.Count > 0)
                .ToList(),
            Series: (data.Seasons ?? [])
                .Where(s => s.SeasonId > 0)
                .Select(s => new PgcSeriesSeason(
                    s.SeasonId,
                    s.SeasonTitle ?? string.Empty,
                    BiliImageUrl.Normalize(s.Cover),
                    string.IsNullOrWhiteSpace(s.Badge) ? null : s.Badge))
                .ToList(),
            Publisher: data.UpInfo is { Mid: > 0 } up ? new VideoOwner(up.Mid, up.Name ?? string.Empty, BiliImageUrl.Normalize(up.Avatar)) : null);
    }

    private static PgcEpisode ToEpisode(PgcEpisodeDto e) => new(
        EpisodeId: e.EpisodeId,
        Aid: e.Aid,
        Bvid: e.Bvid ?? string.Empty,
        Cid: e.Cid,
        Title: e.Title ?? string.Empty,
        LongTitle: e.LongTitle ?? string.Empty,
        ShowTitle: e.ShowTitle ?? e.LongTitle ?? e.Title ?? string.Empty,
        CoverUrl: BiliImageUrl.Normalize(e.Cover),
        DurationSeconds: (int)(e.Duration / 1000),
        PublishedAt: Mapping.FromUnix(e.PubTime),
        Status: e.Status,
        BadgeText: string.IsNullOrWhiteSpace(e.BadgeInfo?.Text) ? null : e.BadgeInfo.Text,
        BadgeColor: string.IsNullOrWhiteSpace(e.BadgeInfo?.Text) || string.IsNullOrWhiteSpace(e.BadgeInfo.BgColor) ? null : e.BadgeInfo.BgColor,
        Width: e.Dimension?.Width ?? 0,
        Height: e.Dimension?.Height ?? 0)
    {
        Opening = e.Skip?.Opening is { } op ? new PgcTimeRange(op.Start, op.End) : default,
        Ending = e.Skip?.Ending is { } ed ? new PgcTimeRange(ed.Start, ed.End) : default,
        AllowDanmaku = e.Rights?.AllowDanmaku != 0,
    };

    private static PgcUserStatus ToUserStatus(PgcUserStatusData? status) => new(
        IsLoggedIn: status?.Login == 1,
        IsFollowing: status?.Follow == 1,
        FollowStatus: status?.Follow == 1 ? status.FollowStatus : 0,
        HasPaid: status?.Pay == 1,
        IsAreaLimited: status?.AreaLimit is > 0,
        LastEpisodeId: status?.Progress?.LastEpisodeId ?? 0,
        LastPositionSeconds: status?.Progress?.LastTime ?? 0);

    private static PgcSeasonType ToSeasonType(int type) =>
        Enum.IsDefined((PgcSeasonType)type) ? (PgcSeasonType)type : PgcSeasonType.Unknown;

    private static PgcModuleStyle? ParseStyle(string? style) => style switch
    {
        "follow" => PgcModuleStyle.Follow,
        "v_card" => PgcModuleStyle.VerticalCard,
        "card" => PgcModuleStyle.Card,
        "double_feed" => PgcModuleStyle.Feed,
        _ => null,
    };

    // Followed seasons show the latest episode in the corner; other cards show the corner badge, else the follow count.
    private static PgcCard ToCard(PgcTabItemDto item, PgcModuleStyle style)
    {
        string? corner;
        string? cornerColor = null;
        if (style == PgcModuleStyle.Follow)
        {
            corner = item.NewEpisode?.IndexShow;
        }
        else if (item.BottomRightBadge is { } badge)
        {
            corner = badge.Text;
            cornerColor = badge.TextColor;
        }
        else
        {
            corner = item.Stat?.FollowView;
        }

        return new PgcCard(
            SeasonId: item.SeasonId,
            Title: item.Title ?? string.Empty,
            CoverUrl: BiliImageUrl.Normalize(item.Cover),
            Subtitle: item.Desc ?? string.Empty,
            BadgeText: string.IsNullOrWhiteSpace(item.Badge?.Text) ? null : item.Badge.Text,
            BadgeImageUrl: string.IsNullOrWhiteSpace(item.Badge?.Img) ? null : BiliImageUrl.Normalize(item.Badge.Img),
            BadgeColor: string.IsNullOrWhiteSpace(item.Badge?.BgColor) ? null : item.Badge.BgColor,
            CornerText: string.IsNullOrWhiteSpace(corner) ? null : corner,
            CornerTextColor: string.IsNullOrWhiteSpace(cornerColor) ? null : cornerColor,
            Url: string.IsNullOrWhiteSpace(item.Link)
                ? $"https://www.bilibili.com/bangumi/play/ss{item.SeasonId}"
                : BiliImageUrl.Normalize(item.Link));
    }
}
