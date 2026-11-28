using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal sealed class SearchDefaultData : BiliPayload
{
    [JsonPropertyName("seid")]
    public string? Seid { get; init; }

    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("show_name")]
    public string? ShowName { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("goto_type")]
    public int GotoType { get; init; }

    [JsonPropertyName("goto_value")]
    public string? GotoValue { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    internal override bool HasContent() => ShowName is not null;
}

internal sealed class SearchSquareData : BiliPayload
{
    [JsonPropertyName("trending")]
    public TrendingDto? Trending { get; init; }

    internal override bool HasContent() => Trending is not null;
}

internal sealed class TrendingDto
{
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("trackid")]
    public string? TrackId { get; init; }

    [JsonPropertyName("list")]
    public List<HotWordDto>? List { get; init; }
}

internal sealed class SearchTypeData : BiliPayload
{
    [JsonPropertyName("seid")]
    public string? Seid { get; init; }

    [JsonPropertyName("page")]
    public int Page { get; init; }

    [JsonPropertyName("numResults")]
    public int NumResults { get; init; }

    [JsonPropertyName("numPages")]
    public int NumPages { get; init; }

    /// <summary>Absent or an empty array when nothing matches.</summary>
    [JsonPropertyName("result")]
    public List<SearchResultDto>? Result { get; init; }

    internal override bool HasContent() => Page > 0 || Result is not null;
}

/// <summary><c>wbi/search/all/v2</c>: per-type result counts and the modules of the 综合 page.</summary>
internal sealed class SearchAllData : BiliPayload
{
    /// <summary>Keyed by search type (<c>video</c>, <c>media_bangumi</c>, <c>media_ft</c>, <c>bili_user</c>, ...).</summary>
    [JsonPropertyName("pageinfo")]
    public Dictionary<string, SearchPageInfoDto>? PageInfo { get; init; }

    [JsonPropertyName("result")]
    public List<SearchModuleDto>? Result { get; init; }

    internal override bool HasContent() => PageInfo is not null || Result is not null;
}

internal sealed class SearchPageInfoDto
{
    [JsonPropertyName("numResults")]
    public int NumResults { get; init; }

    [JsonPropertyName("pages")]
    public int Pages { get; init; }
}

internal sealed class SearchModuleDto
{
    [JsonPropertyName("result_type")]
    public string? ResultType { get; init; }

    /// <summary>An array of result entries of <see cref="ResultType"/>; kept raw because a few modules answer otherwise.</summary>
    [JsonPropertyName("data")]
    public JsonElement Data { get; init; }
}

/// <summary>
/// One search result. The entry kinds share this class: <c>type</c> tells which fields are filled (video, season
/// or user); fields of the other kinds stay at their defaults.
/// </summary>
internal sealed class SearchResultDto
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    #region Season (media_bangumi / media_ft)

    [JsonPropertyName("season_id")]
    public long SeasonId { get; init; }

    /// <summary>Vertical poster.</summary>
    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    /// <summary>Kind label such as 番剧, 国创, 电影.</summary>
    [JsonPropertyName("season_type_name")]
    public string? SeasonTypeName { get; init; }

    [JsonPropertyName("areas")]
    public string? Areas { get; init; }

    [JsonPropertyName("styles")]
    public string? Styles { get; init; }

    /// <summary>First air date, unix seconds.</summary>
    [JsonPropertyName("pubtime")]
    public long PubTime { get; init; }

    /// <summary>Episode note such as 全12话.</summary>
    [JsonPropertyName("index_show")]
    public string? IndexShow { get; init; }

    [JsonPropertyName("desc")]
    public string? Description { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    /// <summary>Null when the season has no score yet.</summary>
    [JsonPropertyName("media_score")]
    public SearchMediaScoreDto? MediaScore { get; init; }

    [JsonPropertyName("badges")]
    public List<SearchBadgeDto>? Badges { get; init; }

    #endregion

    #region User (bili_user)

    [JsonPropertyName("uname")]
    public string? Uname { get; init; }

    [JsonPropertyName("usign")]
    public string? Usign { get; init; }

    [JsonPropertyName("fans")]
    public long Fans { get; init; }

    [JsonPropertyName("videos")]
    public long Videos { get; init; }

    [JsonPropertyName("level")]
    public int Level { get; init; }

    [JsonPropertyName("is_live")]
    public int IsLive { get; init; }

    [JsonPropertyName("official_verify")]
    public SearchOfficialVerifyDto? OfficialVerify { get; init; }

    #endregion

    [JsonPropertyName("aid")]
    public long Aid { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    /// <summary>Title with <c>&lt;em class="keyword"&gt;</c> around the matched parts.</summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("pic")]
    public string? Pic { get; init; }

    [JsonPropertyName("author")]
    public string? Author { get; init; }

    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("upic")]
    public string? Upic { get; init; }

    /// <summary>Usually a number; kept raw because some entries carry placeholder strings.</summary>
    [JsonPropertyName("play")]
    public JsonElement Play { get; init; }

    [JsonPropertyName("video_review")]
    public JsonElement VideoReview { get; init; }

    [JsonPropertyName("like")]
    public JsonElement Like { get; init; }

    /// <summary><c>m:ss</c> with minutes above 59 (e.g. <c>218:41</c>) or <c>h:mm:ss</c>.</summary>
    [JsonPropertyName("duration")]
    public string? Duration { get; init; }

    [JsonPropertyName("pubdate")]
    public long PubDate { get; init; }
}

internal sealed class SearchMediaScoreDto
{
    [JsonPropertyName("score")]
    public double Score { get; init; }

    [JsonPropertyName("user_count")]
    public long UserCount { get; init; }
}

internal sealed class SearchBadgeDto
{
    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("bg_color")]
    public string? BgColor { get; init; }
}

internal sealed class SearchOfficialVerifyDto
{
    /// <summary>127: none, 0: personal, 1: organisation.</summary>
    [JsonPropertyName("type")]
    public int Type { get; init; }

    [JsonPropertyName("desc")]
    public string? Description { get; init; }
}

internal sealed class HotWordDto
{
    [JsonPropertyName("keyword")]
    public string? Keyword { get; init; }

    [JsonPropertyName("show_name")]
    public string? ShowName { get; init; }

    [JsonPropertyName("icon")]
    public string? Icon { get; init; }

    [JsonPropertyName("heat_score")]
    public long HeatScore { get; init; }
}
