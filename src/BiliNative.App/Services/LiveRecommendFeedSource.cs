using BiliNative.App.Models;
using BiliNative.Network;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.App.Services;

/// <summary>Home recommend feed backed by the web recommend API.</summary>
public sealed class LiveRecommendFeedSource(BiliClient client) : IRecommendFeedSource
{
    // Covers top out at 344 DIP wide; 672x378 keeps them sharp up to ~200% scaling.
    private const int CoverWidth = 672;
    private const int CoverHeight = 378;

    private readonly HomeFeedCursor _cursor = new() { PageSize = 30 };

    public async Task<IReadOnlyList<VideoCardItem>> LoadAsync(bool refresh, CancellationToken ct)
    {
        if (refresh)
        {
            _cursor.Reset();
        }
        var page = await client.Home.GetRecommendAsync(_cursor, ct).ConfigureAwait(false);
        return page.Items.Select(ToItem).ToList();
    }

    internal static VideoCardItem ToItem(VideoCard card) => new(
        Bvid: card.Bvid,
        Aid: card.Aid,
        Cid: card.Cid,
        Title: card.Title,
        CoverUrl: BiliImageUrl.Resize(card.CoverUrl, CoverWidth, CoverHeight, BiliImageFormat.Jpeg),
        OwnerMid: card.Owner.Mid,
        OwnerName: card.Owner.Name,
        OwnerFace: card.Owner.FaceUrl,
        PlayCount: card.Stat.View,
        DanmakuCount: card.Stat.Danmaku,
        DurationSeconds: card.DurationSeconds,
        PubDate: card.PublishedAt,
        RcmdReason: card.RecommendReason,
        IsFollowed: card.IsFollowed);
}
