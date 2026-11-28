namespace BiliNative.Network.Models;

/// <summary>Placeholder keyword of the header search box.</summary>
/// <param name="ShowName">Text to display in the box.</param>
/// <param name="Keyword">Keyword to search when the user submits the placeholder.</param>
/// <param name="Url">Target page the web client opens on submit.</param>
public sealed record SearchDefaultKeyword(string ShowName, string Keyword, string? Url, int GotoType, string? GotoValue, string? Seid);

/// <summary>One hot search entry.</summary>
public sealed record HotSearchItem(int Position, string Keyword, string ShowName, string? IconUrl, long HeatScore);

/// <summary>One search suggestion.</summary>
/// <param name="Value">Keyword to search.</param>
/// <param name="Text">Display text without markup.</param>
/// <param name="HighlightedHtml">Display text with the server's <c>&lt;em class="suggest_high_light"&gt;</c> markup.</param>
/// <param name="Segments"><paramref name="Text"/> split into plain and matched (highlighted) runs.</param>
public sealed record SearchSuggestion(string Value, string Text, string HighlightedHtml, IReadOnlyList<TextSegment> Segments);

/// <summary>A run of display text; <paramref name="IsHighlighted"/> marks the part that matched the search keyword.</summary>
public sealed record TextSegment(string Text, bool IsHighlighted);

/// <summary>Sort order of the video search (综合排序 / 最多点击 / 最新发布 / 最多弹幕 / 最多收藏).</summary>
public enum SearchVideoOrder
{
    TotalRank,
    Click,
    PubDate,
    Danmaku,
    Favorite,
}

/// <summary>Duration filter of the video search.</summary>
public enum SearchVideoDuration
{
    All = 0,
    Under10Minutes = 1,
    From10To30Minutes = 2,
    From30To60Minutes = 3,
    Over60Minutes = 4,
}

/// <summary>One page request of the video search.</summary>
public sealed record SearchVideoQuery(string Keyword)
{
    /// <summary>1-based page number.</summary>
    public int Page { get; init; } = 1;

    /// <summary>Results per page; the web client asks for 36 on the video tab.</summary>
    public int PageSize { get; init; } = 36;

    public SearchVideoOrder Order { get; init; } = SearchVideoOrder.TotalRank;

    public SearchVideoDuration Duration { get; init; } = SearchVideoDuration.All;
}

/// <summary>One video search result.</summary>
/// <param name="Card">The video; its title is plain text.</param>
/// <param name="TitleSegments">The title split into plain and keyword-matched runs.</param>
public sealed record SearchVideoResult(VideoCard Card, IReadOnlyList<TextSegment> TitleSegments);

/// <summary>Season kind of a search: 番剧 (<c>media_bangumi</c>) or 影视 (<c>media_ft</c>).</summary>
public enum SearchSeasonKind
{
    Bangumi,
    Cinema,
}

/// <summary>One season (番剧 / 影视) search result.</summary>
/// <param name="Title">Plain title.</param>
/// <param name="TitleSegments">The title split into plain and keyword-matched runs.</param>
/// <param name="CoverUrl">Vertical poster (https).</param>
/// <param name="TypeName">Kind label such as 番剧, 国创 or 电影; empty when unknown.</param>
/// <param name="Areas">Regions as the server words them; empty when unknown.</param>
/// <param name="PublishedAt">First air date; <see cref="DateTimeOffset.MinValue"/> when unknown.</param>
/// <param name="EpisodeNote">Episode note such as 全12话; empty when none.</param>
/// <param name="Score">Rating out of 10; null when the season has none yet.</param>
/// <param name="BadgeText">Corner badge text such as 独家 or 大会员; null when none.</param>
/// <param name="BadgeColor">Badge background as #RRGGBB; null when none.</param>
/// <param name="Url">Web page of the season (https).</param>
public sealed record SearchSeasonResult(
    long SeasonId,
    string Title,
    IReadOnlyList<TextSegment> TitleSegments,
    string CoverUrl,
    string TypeName,
    string Areas,
    DateTimeOffset PublishedAt,
    string EpisodeNote,
    double? Score,
    string? BadgeText,
    string? BadgeColor,
    string Url);

/// <summary>One page of season search results.</summary>
public sealed record SearchSeasonPage(IReadOnlyList<SearchSeasonResult> Items, int Page, int TotalResults, int TotalPages);

/// <summary>One user search result.</summary>
/// <param name="NameSegments">The name split into plain and keyword-matched runs.</param>
/// <param name="Videos">Number of published videos.</param>
/// <param name="VerifyDescription">Official verification title; null when the account is not verified.</param>
public sealed record SearchUserResult(
    long Mid,
    string Name,
    IReadOnlyList<TextSegment> NameSegments,
    string FaceUrl,
    int Level,
    long Fans,
    long Videos,
    string Signature,
    bool IsLive,
    string? VerifyDescription);

/// <summary>One page of user search results.</summary>
public sealed record SearchUserPage(IReadOnlyList<SearchUserResult> Items, int Page, int TotalResults, int TotalPages);

/// <summary>
/// What a keyword finds across the result tabs: the result count of each tab and the seasons the 综合 page lists.
/// </summary>
/// <param name="Bangumi">番剧 results of the 综合 page (the leading ones, not paged).</param>
/// <param name="Cinema">影视 results of the 综合 page (the leading ones, not paged).</param>
public sealed record SearchOverview(
    int VideoCount,
    int BangumiCount,
    int CinemaCount,
    int UserCount,
    IReadOnlyList<SearchSeasonResult> Bangumi,
    IReadOnlyList<SearchSeasonResult> Cinema);

/// <summary>One page of video search results.</summary>
/// <param name="TotalResults">Server-side result count (capped by the server, usually at 1000).</param>
/// <param name="TotalPages">Number of pages available for this query.</param>
public sealed record SearchVideoPage(IReadOnlyList<SearchVideoResult> Items, int Page, int TotalResults, int TotalPages);
