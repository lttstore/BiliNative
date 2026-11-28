using System.Globalization;
using System.Text.Json;
using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>
/// A user's space: profile, relation and upload counters, and the uploaded videos. The WBI endpoints are risk
/// controlled like the web space page: they are signed, carry the dm_img fingerprint and the space page as Referer.
/// </summary>
public sealed class SpaceApi
{
    /// <summary>Name the server gives a deleted account.</summary>
    private const string DeletedAccountName = "账号已注销";

    private const int OrganizationOfficialType = 1;
    private const int MaxPageSize = 50;

    /// <summary>Further tries of the video list after the transport's own retry has been refused as well.</summary>
    private const int ExtraVideoListAttempts = 1;

    private readonly BiliTransport _transport;

    internal SpaceApi(BiliTransport transport) => _transport = transport;

    /// <summary>
    /// The user's profile (<c>x/space/wbi/acc/info</c>). Fails with <see cref="BiliErrorCodes.NotFound"/> for an
    /// account that does not exist.
    /// </summary>
    public async Task<SpaceProfile> GetProfileAsync(long mid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mid);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.SpaceAccInfo,
                Query = new QueryParameters()
                    .Add("mid", mid)
                    .Add("token", string.Empty)
                    .Add("platform", "web")
                    .Add("web_location", WebLocations.Space),
                SignWbi = true,
                IncludeDmImg = true,
                Referrer = SpaceReferrer(mid),
            },
            BiliJsonContext.Default.BiliResponseSpaceAccInfoData,
            cancellationToken).ConfigureAwait(false);

        var name = data.Name ?? string.Empty;
        var official = data.Official is { Role: > 0 } o ? o : null;
        return new SpaceProfile(
            data.Mid,
            name,
            BiliImageUrl.Normalize(data.Face),
            (data.Sign ?? string.Empty).Trim(),
            data.Level,
            data.IsSeniorMember == 1,
            ToOfficialKind(official),
            OfficialTitle(official),
            ToVipLabel(data.Vip),
            data.IsFollowed,
            name == DeletedAccountName,
            data.Silence == 1,
            ReadNotice(data.SysNotice));
    }

    /// <summary>
    /// The user card (<c>x/web-interface/card</c>): profile, relation counts, like total and upload count in one
    /// request that is not WBI signed. Fails with <see cref="BiliErrorCodes.NotFound"/> for an unknown account.
    /// </summary>
    public async Task<SpaceUserCard> GetUserCardAsync(long mid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mid);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.UserCard,
                Query = new QueryParameters().Add("mid", mid),
                Referrer = SpaceReferrer(mid),
            },
            BiliJsonContext.Default.BiliResponseUserCardData,
            cancellationToken).ConfigureAwait(false);

        var card = data.Card!;
        var name = card.Name ?? string.Empty;
        var official = card.Official is { Role: > 0 } o ? o : null;
        var profile = new SpaceProfile(
            card.Mid > 0 ? card.Mid : mid,
            name,
            BiliImageUrl.Normalize(card.Face),
            (card.Sign ?? string.Empty).Trim(),
            card.LevelInfo?.CurrentLevel ?? 0,
            false,
            ToOfficialKind(official),
            OfficialTitle(official),
            ToVipLabel(card.Vip),
            data.Following,
            name == DeletedAccountName,
            card.SpaceSta == -2,
            null);
        return new SpaceUserCard(
            profile,
            Math.Max(0, card.Attention),
            Math.Max(0, data.Follower > 0 ? data.Follower : card.Fans),
            Math.Max(0, data.LikeNum),
            Math.Max(0, data.ArchiveCount));
    }

    /// <summary>Following and follower counts of the user (<c>x/relation/stat</c>).</summary>
    public async Task<SpaceRelationStat> GetRelationStatAsync(long mid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mid);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.RelationStat,
                Query = new QueryParameters().Add("vmid", mid),
                Referrer = SpaceReferrer(mid),
            },
            BiliJsonContext.Default.BiliResponseRelationStatData,
            cancellationToken).ConfigureAwait(false);
        return new SpaceRelationStat(Math.Max(0, data.Following), Math.Max(0, data.Follower));
    }

    /// <summary>
    /// Like and view totals of the user's uploads (<c>x/space/upstat</c>); null when the server leaves them out,
    /// which it does for anonymous sessions.
    /// </summary>
    public async Task<SpaceUpStat?> GetUpStatAsync(long mid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mid);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.SpaceUpStat,
                Query = new QueryParameters().Add("mid", mid),
                Referrer = SpaceReferrer(mid),
            },
            BiliJsonContext.Default.BiliResponseSpaceUpStatData,
            cancellationToken).ConfigureAwait(false);
        return data.Likes is { } likes ? new SpaceUpStat(Math.Max(0, likes), data.Archive?.View) : null;
    }

    /// <summary>
    /// One page of the user's uploaded videos (<c>x/space/wbi/arc/search</c>). Risk control turns that list away
    /// often, anonymous sessions above all; the newest-first order then falls back to the space's upload search
    /// (<c>x/series/recArchivesByKeywords</c>), which is not signed and lacks the danmaku counts and the
    /// 充电专属 / 合作 marks.
    /// </summary>
    /// <param name="page">1-based page number.</param>
    /// <param name="pageSize">Videos per page, at most 50.</param>
    public async Task<SpaceVideoPage> GetVideosAsync(
        long mid,
        SpaceVideoOrder order = SpaceVideoOrder.PubDate,
        int page = 1,
        int pageSize = 30,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mid);
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await SearchArchivesAsync(mid, order, page, pageSize, cancellationToken).ConfigureAwait(false);
            }
            catch (BiliApiException ex) when (ex.IsRiskControl || ex.Code == BiliErrorCodes.TooFrequent)
            {
                if (order == SpaceVideoOrder.PubDate)
                {
                    return await GetArchivesByKeywordsAsync(mid, page, pageSize, cancellationToken).ConfigureAwait(false);
                }
                if (attempt >= ExtraVideoListAttempts)
                {
                    throw;
                }
            }

            // The list's risk control turns requests away one by one; a newly signed request often passes.
            await Task.Delay(TimeSpan.FromMilliseconds(1500 + Random.Shared.Next(0, 1000)), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<SpaceVideoPage> SearchArchivesAsync(
        long mid, SpaceVideoOrder order, int page, int pageSize, CancellationToken cancellationToken)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.SpaceArcSearch,
                Query = new QueryParameters()
                    .Add("mid", mid)
                    .Add("order", order switch
                    {
                        SpaceVideoOrder.Click => "click",
                        SpaceVideoOrder.Favorite => "stow",
                        _ => "pubdate",
                    })
                    .Add("tid", 0)
                    .Add("keyword", string.Empty)
                    .Add("pn", page)
                    .Add("ps", pageSize)
                    .Add("order_avoided", true)
                    .Add("platform", "web")
                    .Add("web_location", WebLocations.Space),
                SignWbi = true,
                IncludeDmImg = true,
                Referrer = new Uri($"https://space.bilibili.com/{mid}/upload/video"),
            },
            BiliJsonContext.Default.BiliResponseSpaceArcSearchData,
            cancellationToken).ConfigureAwait(false);

        var list = data.List?.VList ?? [];
        if (data.IsRisk && list.Count == 0)
        {
            throw new BiliApiException(
                BiliErrorCodes.RiskControl, "Risk control withheld the upload list", BiliHttp.GetEndpoint(BiliEndpoints.SpaceArcSearch));
        }

        var items = new List<SpaceVideo>(list.Count);
        foreach (var item in list)
        {
            if (string.IsNullOrEmpty(item.Bvid))
            {
                continue;
            }

            var hidden = item.Play.ValueKind == JsonValueKind.String && ReadCount(item.Play) is null;
            var card = new VideoCard
            {
                Bvid = item.Bvid,
                Aid = item.Aid,
                Title = item.Title ?? string.Empty,
                CoverUrl = BiliImageUrl.Normalize(item.Pic),
                DurationSeconds = ParseDuration(item.Length),
                PublishedAt = Mapping.FromUnix(item.Created),
                Owner = new VideoOwner(item.Mid > 0 ? item.Mid : mid, item.Author ?? string.Empty, string.Empty),
                Stat = new VideoCardStat(ReadCount(item.Play) ?? 0, ReadCount(item.VideoReview) ?? 0, 0),
            };
            items.Add(new SpaceVideo(card, hidden, item.IsChargingArc, item.IsUnionVideo == 1, HasDanmakuCount: true));
        }

        var info = data.Page;
        return new SpaceVideoPage(
            items,
            info is { Pn: > 0 } ? info.Pn : page,
            info is { Ps: > 0 } ? info.Ps : pageSize,
            Math.Max(0, info?.Count ?? items.Count));
    }

    private async Task<SpaceVideoPage> GetArchivesByKeywordsAsync(long mid, int page, int pageSize, CancellationToken cancellationToken)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.SeriesArchivesByKeywords,
                Query = new QueryParameters()
                    .Add("mid", mid)
                    .Add("keywords", string.Empty)
                    .Add("ps", pageSize)
                    .Add("pn", page)
                    .Add("orderby", "senddate"),
                Referrer = SpaceReferrer(mid),
            },
            BiliJsonContext.Default.BiliResponseSeriesArchivesData,
            cancellationToken).ConfigureAwait(false);

        var items = new List<SpaceVideo>();
        foreach (var item in data.Archives ?? [])
        {
            if (string.IsNullOrEmpty(item.Bvid))
            {
                continue;
            }

            var card = new VideoCard
            {
                Bvid = item.Bvid,
                Aid = item.Aid,
                Title = item.Title ?? string.Empty,
                CoverUrl = BiliImageUrl.Normalize(item.Pic),
                DurationSeconds = Math.Max(0, item.Duration),
                PublishedAt = Mapping.FromUnix(item.PubDate),
                Owner = new VideoOwner(mid, string.Empty, string.Empty),
                Stat = new VideoCardStat(Math.Max(0, item.Stat?.View ?? 0), 0, 0),
            };
            items.Add(new SpaceVideo(card, false, false, false, HasDanmakuCount: false));
        }

        var info = data.Page;
        return new SpaceVideoPage(
            items,
            info is { Num: > 0 } ? info.Num : page,
            info is { Size: > 0 } ? info.Size : pageSize,
            Math.Max(0, info?.Total ?? items.Count));
    }

    private static Uri SpaceReferrer(long mid) => new($"https://space.bilibili.com/{mid}");

    private static SpaceOfficialKind? ToOfficialKind(SpaceOfficialDto? official) => official is null
        ? null
        : official.Type == OrganizationOfficialType ? SpaceOfficialKind.Organization : SpaceOfficialKind.Personal;

    private static string OfficialTitle(SpaceOfficialDto? official)
        => official is null ? string.Empty : (string.IsNullOrWhiteSpace(official.Title) ? official.Desc ?? string.Empty : official.Title).Trim();

    private static string? ToVipLabel(SpaceVipDto? vip)
    {
        if (vip is not { Status: 1, Type: > 0 })
        {
            return null;
        }
        return string.IsNullOrWhiteSpace(vip.Label?.Text) ? (vip.Type == 2 ? "年度大会员" : "大会员") : vip.Label.Text.Trim();
    }

    private static string? ReadNotice(JsonElement notice)
        => notice.ValueKind == JsonValueKind.Object
            && notice.TryGetProperty("content", out var content)
            && content.ValueKind == JsonValueKind.String
            && content.GetString() is { Length: > 0 } text
                ? text.Trim()
                : null;

    private static long? ReadCount(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt64(out var number) => Math.Max(0, number),
        JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
        _ => null,
    };

    private static int ParseDuration(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return 0;
        }

        var seconds = 0;
        foreach (var part in value.Split(':'))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return 0;
            }

            seconds = seconds * 60 + number;
        }

        return seconds;
    }
}
