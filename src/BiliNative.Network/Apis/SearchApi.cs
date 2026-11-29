using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>
/// Search: header box data (placeholder keyword, hot searches, suggestions) and the video, season and user results.
/// </summary>
public sealed partial class SearchApi
{
    private const string VideoType = "video";
    private const string BangumiType = "media_bangumi";
    private const string CinemaType = "media_ft";
    private const string UserType = "bili_user";
    private const int NotVerified = 127;

    private readonly BiliTransport _transport;

    internal SearchApi(BiliTransport transport) => _transport = transport;

    /// <summary>Placeholder keyword shown in the empty search box (<c>wbi/search/default</c>).</summary>
    public async Task<SearchDefaultKeyword> GetDefaultKeywordAsync(CancellationToken cancellationToken = default)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.SearchDefault,
                Query = new QueryParameters().Add("web_location", WebLocations.SearchHeader),
                SignWbi = true,
            },
            BiliJsonContext.Default.BiliResponseSearchDefaultData,
            cancellationToken).ConfigureAwait(false);

        var showName = data.ShowName ?? string.Empty;
        return new SearchDefaultKeyword(
            showName,
            string.IsNullOrEmpty(data.Name) ? showName : data.Name,
            string.IsNullOrEmpty(data.Url) ? null : data.Url,
            data.GotoType,
            string.IsNullOrEmpty(data.GotoValue) ? null : data.GotoValue,
            data.Seid);
    }

    /// <summary>Hot search list (<c>wbi/search/square</c>), 1-50 entries.</summary>
    public async Task<IReadOnlyList<HotSearchItem>> GetHotSearchAsync(int limit = 10, CancellationToken cancellationToken = default)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.SearchSquare,
                Query = new QueryParameters()
                    .Add("limit", Math.Clamp(limit, 1, 50))
                    .Add("platform", "web")
                    .Add("web_location", WebLocations.SearchHeader),
                SignWbi = true,
            },
            BiliJsonContext.Default.BiliResponseSearchSquareData,
            cancellationToken).ConfigureAwait(false);

        var list = data.Trending?.List ?? [];
        var result = new List<HotSearchItem>(list.Count);
        foreach (var item in list)
        {
            if (string.IsNullOrEmpty(item.Keyword))
            {
                continue;
            }

            result.Add(new HotSearchItem(
                result.Count + 1,
                item.Keyword,
                string.IsNullOrEmpty(item.ShowName) ? item.Keyword : item.ShowName,
                string.IsNullOrEmpty(item.Icon) ? null : BiliImageUrl.Normalize(item.Icon),
                item.HeatScore));
        }

        return result;
    }

    /// <summary>Keyword suggestions for partial input (<c>s.search.bilibili.com/main/suggest</c>), up to 10 entries.</summary>
    public async Task<IReadOnlyList<SearchSuggestion>> GetSuggestionsAsync(string term, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return [];
        }

        var query = new QueryParameters()
            .Add("term", term.Trim())
            .Add("main_ver", "v1")
            .Add("func", "suggest")
            .Add("suggest_type", "accurate")
            .Add("sub_type", "tag")
            .Add("tag_num", 10)
            .Add("rnd", Random.Shared.NextDouble().ToString("R", CultureInfo.InvariantCulture));

        var response = await _transport.SendAsync(
            new BiliRequest { Url = BiliEndpoints.SearchSuggest, Query = query },
            BiliJsonContext.Default.SuggestResponse,
            cancellationToken).ConfigureAwait(false);

        // "result" is { "tag": [...] } when there are suggestions and an empty array or object otherwise.
        if (response.Result.ValueKind != JsonValueKind.Object ||
            !response.Result.TryGetProperty("tag", out var tags) ||
            tags.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<SearchSuggestion>();
        foreach (var tag in tags.EnumerateArray())
        {
            var value = GetString(tag, "value");
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            var html = GetString(tag, "name") ?? value;
            result.Add(new SearchSuggestion(value, StripMarkup(html), html, ParseHighlights(html)));
        }

        return result;
    }

    /// <summary>One page of the video tab of the search results (<c>wbi/search/type</c>, <c>search_type=video</c>).</summary>
    public async Task<SearchVideoPage> SearchVideosAsync(SearchVideoQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Keyword);

        var order = query.Order switch
        {
            SearchVideoOrder.Click => "click",
            SearchVideoOrder.PubDate => "pubdate",
            SearchVideoOrder.Danmaku => "dm",
            SearchVideoOrder.Favorite => "stow",
            _ => string.Empty,
        };
        var data = await SearchTypeAsync(
            VideoType, query.Keyword, query.Page, query.PageSize, order, (int)query.Duration, cancellationToken)
            .ConfigureAwait(false);

        var items = new List<SearchVideoResult>();
        foreach (var item in data.Result ?? [])
        {
            if (!string.Equals(item.Type, VideoType, StringComparison.Ordinal) || string.IsNullOrEmpty(item.Bvid))
            {
                continue;
            }

            var titleHtml = item.Title ?? string.Empty;
            var card = new VideoCard
            {
                Bvid = item.Bvid,
                Aid = item.Aid,
                Title = StripMarkup(titleHtml),
                CoverUrl = BiliImageUrl.Normalize(item.Pic),
                DurationSeconds = ParseDuration(item.Duration),
                PublishedAt = Mapping.FromUnix(item.PubDate),
                Owner = new VideoOwner(item.Mid, item.Author ?? string.Empty, BiliImageUrl.Normalize(item.Upic)),
                Stat = new VideoCardStat(ReadCount(item.Play), ReadCount(item.VideoReview), ReadCount(item.Like)),
            };
            items.Add(new SearchVideoResult(card, ParseHighlights(titleHtml)));
        }

        return new SearchVideoPage(items, Math.Max(1, data.Page), Math.Max(0, data.NumResults), Math.Max(0, data.NumPages));
    }

    /// <summary>
    /// One page of the 番剧 or 影视 tab of the search results (<c>wbi/search/type</c>, <c>search_type=media_bangumi</c>
    /// or <c>media_ft</c>).
    /// </summary>
    public async Task<SearchSeasonPage> SearchSeasonsAsync(
        string keyword, SearchSeasonKind kind, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyword);

        var data = await SearchTypeAsync(
            kind == SearchSeasonKind.Bangumi ? BangumiType : CinemaType, keyword, page, pageSize, string.Empty, 0, cancellationToken)
            .ConfigureAwait(false);
        return new SearchSeasonPage(
            ToSeasons(data.Result), Math.Max(1, data.Page), Math.Max(0, data.NumResults), Math.Max(0, data.NumPages));
    }

    /// <summary>One page of the 用户 tab of the search results (<c>wbi/search/type</c>, <c>search_type=bili_user</c>).</summary>
    public async Task<SearchUserPage> SearchUsersAsync(
        string keyword, int page = 1, int pageSize = 36, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyword);

        var data = await SearchTypeAsync(UserType, keyword, page, pageSize, string.Empty, 0, cancellationToken)
            .ConfigureAwait(false);
        var trimmed = keyword.Trim();
        var items = new List<SearchUserResult>();
        foreach (var item in data.Result ?? [])
        {
            if (!string.Equals(item.Type, UserType, StringComparison.Ordinal) || item.Mid <= 0)
            {
                continue;
            }

            var nameHtml = item.Uname ?? string.Empty;
            var name = StripMarkup(nameHtml);
            items.Add(new SearchUserResult(
                item.Mid,
                name,
                // Names usually come without markup; the keyword is then marked here.
                nameHtml.Contains('<') ? ParseHighlights(nameHtml) : HighlightKeyword(name, trimmed),
                BiliImageUrl.Normalize(item.Upic),
                item.Level,
                Math.Max(0, item.Fans),
                Math.Max(0, item.Videos),
                (item.Usign ?? string.Empty).Trim(),
                item.IsLive == 1,
                item.OfficialVerify is { Type: not NotVerified, Description.Length: > 0 } verify ? verify.Description : null));
        }

        return new SearchUserPage(items, Math.Max(1, data.Page), Math.Max(0, data.NumResults), Math.Max(0, data.NumPages));
    }

    /// <summary>
    /// The result counts of the tabs and the seasons of the 综合 page for a keyword (<c>wbi/search/all/v2</c>).
    /// </summary>
    public async Task<SearchOverview> GetOverviewAsync(string keyword, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyword);

        var parameters = CommonParameters(keyword)
            .Add("search_type", string.Empty)
            .Add("page", 1);
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.SearchAll, Query = parameters, SignWbi = true, Referrer = SearchReferrer(keyword) },
            BiliJsonContext.Default.BiliResponseSearchAllData,
            cancellationToken).ConfigureAwait(false);

        int Count(string type) => data.PageInfo is { } info && info.TryGetValue(type, out var value) ? Math.Max(0, value.NumResults) : 0;

        IReadOnlyList<SearchSeasonResult> Seasons(string type)
        {
            foreach (var module in data.Result ?? [])
            {
                if (string.Equals(module.ResultType, type, StringComparison.Ordinal) && module.Data.ValueKind == JsonValueKind.Array)
                {
                    try
                    {
                        return ToSeasons(module.Data.Deserialize(BiliJsonContext.Default.ListSearchResultDto));
                    }
                    catch (JsonException)
                    {
                        return [];
                    }
                }
            }

            return [];
        }

        return new SearchOverview(
            Count(VideoType), Count(BangumiType), Count(CinemaType), Count(UserType), Seasons(BangumiType), Seasons(CinemaType));
    }

    private Task<SearchTypeData> SearchTypeAsync(
        string type, string keyword, int page, int pageSize, string order, int duration, CancellationToken cancellationToken)
    {
        var parameters = CommonParameters(keyword)
            .Add("category_id", string.Empty)
            .Add("search_type", type)
            .Add("page", Math.Max(1, page))
            .Add("page_size", Math.Clamp(pageSize, 1, 50))
            .Add("order", order)
            .Add("duration", duration)
            .Add("from_source", string.Empty)
            .Add("from_spmid", "333.337");
        return _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.SearchType, Query = parameters, SignWbi = true, Referrer = SearchReferrer(keyword) },
            BiliJsonContext.Default.BiliResponseSearchTypeData,
            cancellationToken);
    }

    /// <summary>
    /// The results page of the web search the requests come from. Without it, a logged-out session's result
    /// requests are answered with a v_voucher challenge (-352) instead of results.
    /// </summary>
    private static Uri SearchReferrer(string keyword)
        => new("https://search.bilibili.com/all?keyword=" + Uri.EscapeDataString(keyword.Trim()));

    private static QueryParameters CommonParameters(string keyword) => new QueryParameters()
        .Add("platform", "pc")
        .Add("highlight", 1)
        .Add("single_column", 0)
        .Add("keyword", keyword.Trim())
        .Add("web_location", WebLocations.SearchPage);

    private static List<SearchSeasonResult> ToSeasons(List<SearchResultDto>? results)
    {
        var items = new List<SearchSeasonResult>();
        foreach (var item in results ?? [])
        {
            if (item.Type is not (BangumiType or CinemaType) || item.SeasonId <= 0)
            {
                continue;
            }

            var titleHtml = item.Title ?? string.Empty;
            var badge = item.Badges?.FirstOrDefault(b => !string.IsNullOrEmpty(b.Text));
            items.Add(new SearchSeasonResult(
                item.SeasonId,
                StripMarkup(titleHtml),
                ParseHighlights(titleHtml),
                BiliImageUrl.Normalize(item.Cover),
                item.SeasonTypeName ?? string.Empty,
                item.Areas ?? string.Empty,
                Mapping.FromUnix(item.PubTime),
                item.IndexShow ?? string.Empty,
                item.MediaScore is { Score: > 0 } score ? score.Score : null,
                badge?.Text,
                string.IsNullOrEmpty(badge?.BgColor) ? null : badge.BgColor,
                string.IsNullOrEmpty(item.Url)
                    ? $"https://www.bilibili.com/bangumi/play/ss{item.SeasonId}"
                    : BiliImageUrl.Normalize(item.Url)));
        }

        return items;
    }

    /// <summary>Splits <paramref name="text"/> into runs with every occurrence of <paramref name="keyword"/> highlighted.</summary>
    private static IReadOnlyList<TextSegment> HighlightKeyword(string text, string keyword)
    {
        var segments = new List<TextSegment>();
        if (text.Length == 0)
        {
            return segments;
        }

        var position = 0;
        while (keyword.Length > 0 && position < text.Length)
        {
            var match = text.IndexOf(keyword, position, StringComparison.OrdinalIgnoreCase);
            if (match < 0)
            {
                break;
            }

            if (match > position)
            {
                segments.Add(new TextSegment(text[position..match], false));
            }

            segments.Add(new TextSegment(text.Substring(match, keyword.Length), true));
            position = match + keyword.Length;
        }

        if (position < text.Length)
        {
            segments.Add(new TextSegment(text[position..], false));
        }

        return segments;
    }

    /// <summary>
    /// Splits server markup into runs: text inside <c>&lt;em&gt;</c> (any class) is highlighted, other tags are dropped
    /// and entities are decoded.
    /// </summary>
    public static IReadOnlyList<TextSegment> ParseHighlights(string? html)
    {
        var segments = new List<TextSegment>();
        if (string.IsNullOrEmpty(html))
        {
            return segments;
        }

        var highlighted = false;
        var position = 0;
        foreach (Match tag in MarkupRegex().Matches(html))
        {
            AddSegment(segments, html[position..tag.Index], highlighted);
            if (EmOpenRegex().IsMatch(tag.Value))
            {
                highlighted = true;
            }
            else if (EmCloseRegex().IsMatch(tag.Value))
            {
                highlighted = false;
            }

            position = tag.Index + tag.Length;
        }

        AddSegment(segments, html[position..], highlighted);
        return segments;
    }

    private static void AddSegment(List<TextSegment> segments, string raw, bool highlighted)
    {
        if (raw.Length == 0)
        {
            return;
        }

        var text = WebUtility.HtmlDecode(raw);
        if (segments.Count > 0 && segments[^1].IsHighlighted == highlighted)
        {
            segments[^1] = segments[^1] with { Text = segments[^1].Text + text };
        }
        else
        {
            segments.Add(new TextSegment(text, highlighted));
        }
    }

    private static string StripMarkup(string html) => WebUtility.HtmlDecode(MarkupRegex().Replace(html, string.Empty));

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

    private static long ReadCount(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt64(out var number) => number,
        JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
        _ => 0,
    };

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex MarkupRegex();

    [GeneratedRegex(@"^<em[\s>]", RegexOptions.IgnoreCase)]
    private static partial Regex EmOpenRegex();

    [GeneratedRegex(@"^</em\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex EmCloseRegex();
}
