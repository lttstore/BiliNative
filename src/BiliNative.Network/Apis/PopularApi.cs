using System.Text.Json;
using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>Home 热门 lists: 综合热门, 每周必看, 入站必刷 and the rankings.</summary>
public sealed class PopularApi
{
    private const string ScoreColor = "#FFB112";

    private readonly BiliTransport _transport;

    internal PopularApi(BiliTransport transport) => _transport = transport;

    /// <summary>Fetches page <paramref name="page"/> (from 1) of 综合热门.</summary>
    public async Task<PopularPage> GetPopularAsync(int page, int pageSize = 40, CancellationToken cancellationToken = default)
    {
        var query = new QueryParameters()
            .Add("ps", Math.Clamp(pageSize, 1, 50))
            .Add("pn", Math.Max(1, page));
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.Popular, Query = query, SignWbi = true },
            BiliJsonContext.Default.BiliResponsePopularData,
            cancellationToken).ConfigureAwait(false);
        return new PopularPage(ToCards(data.List), data.NoMore);
    }

    /// <summary>Lists the 每周必看 issues, newest first.</summary>
    public async Task<IReadOnlyList<WeeklyIssue>> GetWeeklyIssuesAsync(CancellationToken cancellationToken = default)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.PopularSeriesList, SignWbi = true },
            BiliJsonContext.Default.BiliResponseWeeklySeriesListData,
            cancellationToken).ConfigureAwait(false);
        return (data.List ?? [])
            .Select(issue => new WeeklyIssue(issue.Number, issue.Subject ?? string.Empty, issue.Name ?? string.Empty))
            .ToList();
    }

    /// <summary>Fetches the videos of 每周必看 issue <paramref name="number"/>.</summary>
    public async Task<WeeklyIssueDetail> GetWeeklyIssueAsync(int number, CancellationToken cancellationToken = default)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.PopularSeriesOne,
                Query = new QueryParameters().Add("number", number),
                SignWbi = true,
            },
            BiliJsonContext.Default.BiliResponseWeeklySeriesData,
            cancellationToken).ConfigureAwait(false);
        var videos = ToNoted(data.List, item => ReadReason(item.RcmdReason));
        return new WeeklyIssueDetail(number, data.Config?.Label ?? string.Empty, NullIfEmpty(data.Reminder), videos);
    }

    /// <summary>Fetches the 入站必刷 collection.</summary>
    public async Task<PreciousCollection> GetPreciousAsync(CancellationToken cancellationToken = default)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.PopularPrecious, SignWbi = true },
            BiliJsonContext.Default.BiliResponsePreciousData,
            cancellationToken).ConfigureAwait(false);
        var videos = ToNoted(data.List, item => NullIfEmpty(item.Achievement));
        return new PreciousCollection(data.Title ?? string.Empty, data.Explain ?? string.Empty, videos);
    }

    /// <summary>Fetches the video ranking of region <paramref name="regionId"/> (0 for 全站).</summary>
    public async Task<VideoRanking> GetRankingAsync(int regionId, CancellationToken cancellationToken = default)
    {
        var query = new QueryParameters()
            .Add("rid", regionId)
            .Add("type", "all");
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.Ranking, Query = query, SignWbi = true },
            BiliJsonContext.Default.BiliResponseRankingData,
            cancellationToken).ConfigureAwait(false);
        return new VideoRanking(NullIfEmpty(data.Note), ToCards(data.List));
    }

    /// <summary>
    /// Fetches the three-day ranking of season type <paramref name="seasonType"/>
    /// (1 番剧, 2 电影, 3 纪录片, 4 国创, 5 电视剧).
    /// </summary>
    public async Task<SeasonRanking> GetSeasonRankingAsync(int seasonType, CancellationToken cancellationToken = default)
    {
        var query = new QueryParameters()
            .Add("day", 3)
            .Add("season_type", seasonType);

        // 番剧 is served by the older endpoint, which answers under `result`; the other types answer under `data`.
        PgcRankData data;
        if (seasonType == 1)
        {
            var response = await _transport.SendAsync(
                new BiliRequest { Url = BiliEndpoints.PgcRanking, Query = query, SignWbi = true },
                BiliJsonContext.Default.PgcResponsePgcRankData,
                cancellationToken).ConfigureAwait(false);
            data = response.Result!;
        }
        else
        {
            data = await _transport.GetDataAsync(
                new BiliRequest { Url = BiliEndpoints.PgcSeasonRanking, Query = query, SignWbi = true },
                BiliJsonContext.Default.BiliResponsePgcRankData,
                cancellationToken).ConfigureAwait(false);
        }

        var seasons = (data.List ?? [])
            .Where(item => item.SeasonId > 0)
            .Select(ToSeasonCard)
            .ToList();
        return new SeasonRanking(NullIfEmpty(data.Note), seasons);
    }

    private static PgcCard ToSeasonCard(PgcRankItemDto item) => new(
        SeasonId: item.SeasonId,
        Title: item.Title ?? string.Empty,
        CoverUrl: BiliImageUrl.Normalize(string.IsNullOrEmpty(item.HorizontalCover) ? item.Cover : item.HorizontalCover),
        Subtitle: item.NewEpisode?.IndexShow ?? string.Empty,
        BadgeText: NullIfEmpty(item.Badge?.Text),
        BadgeImageUrl: null,
        BadgeColor: NullIfEmpty(item.Badge?.BgColor),
        CornerText: NullIfEmpty(item.Rating?.TrimEnd('分')),
        CornerTextColor: ScoreColor,
        Url: string.IsNullOrEmpty(item.Url) ? $"https://www.bilibili.com/bangumi/play/ss{item.SeasonId}" : BiliImageUrl.Normalize(item.Url));

    private static List<VideoCard> ToCards(List<PopularArchiveDto>? items)
        => (items ?? []).Where(IsPlayable).Select(ToCard).ToList();

    private static List<NotedVideo> ToNoted(List<PopularArchiveDto>? items, Func<PopularArchiveDto, string?> note)
        => (items ?? []).Where(IsPlayable).Select(item => new NotedVideo(ToCard(item), note(item))).ToList();

    private static bool IsPlayable(PopularArchiveDto item) => !string.IsNullOrEmpty(item.Bvid);

    private static VideoCard ToCard(PopularArchiveDto item) => new()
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
        RecommendReason = ReadReason(item.RcmdReason),
    };

    // rcmd_reason is `{ content }` in the popular list and a plain string in the weekly list.
    private static string? ReadReason(JsonElement? reason) => reason switch
    {
        { ValueKind: JsonValueKind.String } value => NullIfEmpty(value.GetString()),
        { ValueKind: JsonValueKind.Object } value when value.TryGetProperty("content", out var content)
            && content.ValueKind == JsonValueKind.String => NullIfEmpty(content.GetString()),
        _ => null,
    };

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
