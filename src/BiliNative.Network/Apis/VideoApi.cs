using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>Video detail page data.</summary>
public sealed class VideoApi
{
    private readonly BiliTransport _transport;

    internal VideoApi(BiliTransport transport) => _transport = transport;

    /// <summary>Archive info, parts, tags, collection and related videos in one request (<c>wbi/view/detail</c>).</summary>
    public Task<VideoDetail> GetDetailAsync(string bvid, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bvid);
        return GetDetailCoreAsync(new QueryParameters().Add("bvid", bvid), cancellationToken);
    }

    /// <inheritdoc cref="GetDetailAsync(string, CancellationToken)"/>
    public Task<VideoDetail> GetDetailAsync(long aid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        return GetDetailCoreAsync(new QueryParameters().Add("aid", aid), cancellationToken);
    }

    private async Task<VideoDetail> GetDetailCoreAsync(QueryParameters id, CancellationToken cancellationToken)
    {
        var query = new QueryParameters().Add("platform", "web");
        foreach (var (key, value) in id.Items)
        {
            query.Add(key, value);
        }

        query.Add("need_view", 1).Add("web_location", WebLocations.VideoPage);

        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.ViewDetail, Query = query, SignWbi = true },
            BiliJsonContext.Default.BiliResponseViewDetailData,
            cancellationToken).ConfigureAwait(false);

        var view = data.View!;
        var stat = view.Stat;
        return new VideoDetail
        {
            Bvid = view.Bvid ?? string.Empty,
            Aid = view.Aid,
            Cid = view.Cid,
            Title = view.Title ?? string.Empty,
            CoverUrl = BiliImageUrl.Normalize(view.Pic),
            Description = view.Desc ?? string.Empty,
            PublishedAt = Mapping.FromUnix(view.PubDate),
            DurationSeconds = view.Duration,
            CategoryName = string.IsNullOrEmpty(view.TypeName) ? null : view.TypeName,
            Copyright = view.Copyright,
            Width = view.Dimension?.Width ?? 0,
            Height = view.Dimension?.Height ?? 0,
            Owner = Mapping.ToOwner(view.Owner),
            OwnerFollowerCount = data.Card?.Follower ?? 0,
            OwnerLikeCount = data.Card?.LikeNum ?? 0,
            Stat = new VideoStatistics(
                stat?.View ?? 0, stat?.Danmaku ?? 0, stat?.Reply ?? 0, stat?.Favorite ?? 0, stat?.Coin ?? 0, stat?.Share ?? 0, stat?.Like ?? 0),
            Pages = (view.Pages ?? []).Select(p => new VideoPage(
                p.Cid, p.Page, p.Part ?? string.Empty, p.Duration, p.Dimension?.Width ?? 0, p.Dimension?.Height ?? 0, p.Dimension?.Rotate ?? 0)
            {
                FirstFrameUrl = BiliImageUrl.Normalize(p.FirstFrame),
            }).ToList(),
            Tags = (data.Tags ?? [])
                .Where(t => !string.IsNullOrEmpty(t.TagName))
                .Select(t => new VideoTag(t.TagId, t.TagName!, t.TagType, string.IsNullOrEmpty(t.JumpUrl) ? null : t.JumpUrl))
                .ToList(),
            UgcSeason = ToSeason(view.UgcSeason),
            Related = (data.Related ?? [])
                .Where(r => !r.IsOgv && !string.IsNullOrEmpty(r.Bvid))
                .Select(ToCard)
                .ToList(),
        };
    }

    private static UgcSeasonSummary? ToSeason(UgcSeasonDto? season)
    {
        if (season is null || season.Id == 0)
        {
            return null;
        }

        return new UgcSeasonSummary
        {
            Id = season.Id,
            Title = season.Title ?? string.Empty,
            CoverUrl = BiliImageUrl.Normalize(season.Cover),
            Intro = season.Intro ?? string.Empty,
            EpisodeCount = season.EpisodeCount,
            View = season.Stat?.View ?? 0,
            IsPaid = season.IsPaySeason,
            Sections = (season.Sections ?? []).Select(s => new UgcSeasonSection(
                s.Id,
                s.Title ?? string.Empty,
                (s.Episodes ?? []).Select(e => new UgcSeasonEpisode(
                    e.Id, e.Aid, e.Cid, e.Bvid ?? string.Empty, e.Title ?? string.Empty,
                    BiliImageUrl.Normalize(e.Arc?.Pic), e.Arc?.Duration ?? 0)).ToList())).ToList(),
        };
    }

    private static VideoCard ToCard(RelatedDto item) => new()
    {
        Bvid = item.Bvid!,
        Aid = item.Aid,
        Cid = item.Cid,
        Title = item.Title ?? string.Empty,
        CoverUrl = BiliImageUrl.Normalize(item.Pic),
        DurationSeconds = item.Duration,
        PublishedAt = Mapping.FromUnix(item.PubDate),
        Owner = Mapping.ToOwner(item.Owner),
        Stat = Mapping.ToCardStat(item.Stat),
        RecommendReason = string.IsNullOrWhiteSpace(item.RcmdReason) ? null : item.RcmdReason,
    };
}
