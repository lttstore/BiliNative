using System.Globalization;
using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>Web home page recommend feed.</summary>
public sealed class HomeFeedApi
{
    private readonly BiliTransport _transport;

    internal HomeFeedApi(BiliTransport transport) => _transport = transport;

    /// <summary>
    /// Fetches the next page for <paramref name="cursor"/> and advances it. Only playable videos are returned
    /// (<c>goto=av</c>, no promoted entries); entries already returned in this refresh round are dropped.
    /// </summary>
    public async Task<HomeFeedPage> GetRecommendAsync(HomeFeedCursor cursor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var pageSize = Math.Clamp(cursor.PageSize, 1, 30);
        var columns = Math.Max(1, cursor.Columns);

        // Parameter order follows the web client.
        var query = new QueryParameters()
            .Add("web_location", WebLocations.HomePage)
            .Add("y_num", columns)
            .Add("fresh_type", 4)
            .Add("feed_version", "V8")
            .Add("fresh_idx_1h", cursor.FreshIndex)
            .Add("fetch_row", cursor.FetchRow)
            .Add("fresh_idx", cursor.FreshIndex)
            .Add("brush", cursor.Brush)
            .Add("homepage_ver", 1)
            .Add("ps", pageSize)
            .Add("last_y_num", columns + 1)
            .Add("screen", string.Create(CultureInfo.InvariantCulture, $"{cursor.ScreenWidth}-{cursor.ScreenHeight}"))
            .Add("seo_info", string.Empty)
            .Add("last_showlist", cursor.LastShowList);

        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.HomeFeed, Query = query, SignWbi = true },
            BiliJsonContext.Default.BiliResponseHomeFeedData,
            cancellationToken).ConfigureAwait(false);

        var raw = data.Items ?? [];
        var items = new List<VideoCard>(raw.Count);
        var shown = new List<string>(raw.Count);
        foreach (var item in raw)
        {
            if (!IsPlayableVideo(item))
            {
                continue;
            }

            shown.Add(item.IsFollowed == 1 ? $"av_n_{item.Id}" : $"av_{item.Id}");
            if (cursor.MarkSeen(item.Id))
            {
                items.Add(ToCard(item));
            }
        }

        cursor.Advance(raw.Count, string.Join(',', shown));
        return new HomeFeedPage(items, raw.Count);
    }

    /// <summary>
    /// Fetches the next page of the 精选 stream for <paramref name="cursor"/> and advances it. This is the request the
    /// desktop client sends for its 精选 page: the recommend feed with <c>feed_version=CLIENT_SELECTED</c>. Only
    /// playable videos with a known cid are returned; entries already returned in this refresh round are dropped.
    /// </summary>
    public async Task<HomeFeedPage> GetSelectedAsync(SelectedFeedCursor cursor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var query = new QueryParameters()
            .Add("fresh_idx", cursor.PageIndex)
            .Add("ps", Math.Clamp(cursor.PageSize, 1, 30))
            .Add("plat", 1)
            .Add("feed_version", "CLIENT_SELECTED")
            .Add("fresh_type", cursor.FreshType)
            .Add("pc_wx_install", 0)
            .Add("pc_wx_gm_install", 0);

        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.HomeFeed, Query = query, SignWbi = true },
            BiliJsonContext.Default.BiliResponseHomeFeedData,
            cancellationToken).ConfigureAwait(false);

        var raw = data.Items ?? [];
        var items = new List<VideoCard>(raw.Count);
        foreach (var item in raw)
        {
            if (IsPlayableVideo(item) && item.Cid > 0 && cursor.MarkSeen(item.Id))
            {
                items.Add(ToCard(item));
            }
        }

        cursor.Advance();
        return new HomeFeedPage(items, raw.Count);
    }

    private static bool IsPlayableVideo(HomeFeedItemDto item) =>
        string.Equals(item.Goto, "av", StringComparison.Ordinal) &&
        !string.IsNullOrEmpty(item.Bvid) &&
        item.Id > 0 &&
        item.BusinessInfo is null or { ValueKind: System.Text.Json.JsonValueKind.Null };

    private static VideoCard ToCard(HomeFeedItemDto item) => new()
    {
        Bvid = item.Bvid!,
        Aid = item.Id,
        Cid = item.Cid,
        Title = item.Title ?? string.Empty,
        CoverUrl = BiliImageUrl.Normalize(item.Pic),
        DurationSeconds = item.Duration,
        PublishedAt = Mapping.FromUnix(item.PubDate),
        Owner = Mapping.ToOwner(item.Owner),
        Stat = Mapping.ToCardStat(item.Stat),
        RecommendReason = string.IsNullOrWhiteSpace(item.RcmdReason?.Content) ? null : item.RcmdReason.Content,
        IsFollowed = item.IsFollowed == 1,
    };
}
