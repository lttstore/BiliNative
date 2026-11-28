using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

/// <summary>Archive entry shared by the popular, weekly, precious and ranking lists.</summary>
internal sealed class PopularArchiveDto
{
    [JsonPropertyName("aid")]
    public long Aid { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("cid")]
    public long Cid { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("pic")]
    public string? Pic { get; init; }

    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    [JsonPropertyName("pubdate")]
    public long PubDate { get; init; }

    [JsonPropertyName("owner")]
    public OwnerDto? Owner { get; init; }

    [JsonPropertyName("stat")]
    public CardStatDto? Stat { get; init; }

    /// <summary><c>{ content }</c> in the popular list, a plain string in the weekly list.</summary>
    [JsonPropertyName("rcmd_reason")]
    public JsonElement? RcmdReason { get; init; }

    /// <summary>Achievement line of an 入站必刷 entry.</summary>
    [JsonPropertyName("achievement")]
    public string? Achievement { get; init; }
}

internal sealed class PopularData : BiliPayload
{
    [JsonPropertyName("list")]
    public List<PopularArchiveDto>? List { get; init; }

    [JsonPropertyName("no_more")]
    public bool NoMore { get; init; }

    internal override bool HasContent() => List is not null;
}

internal sealed class WeeklySeriesListData : BiliPayload
{
    [JsonPropertyName("list")]
    public List<WeeklySeriesConfigDto>? List { get; init; }

    internal override bool HasContent() => List is not null;
}

internal sealed class WeeklySeriesConfigDto
{
    [JsonPropertyName("number")]
    public int Number { get; init; }

    [JsonPropertyName("subject")]
    public string? Subject { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>Short issue label such as 第399期(1113更新); only present in the issue detail.</summary>
    [JsonPropertyName("label")]
    public string? Label { get; init; }
}

internal sealed class WeeklySeriesData : BiliPayload
{
    [JsonPropertyName("config")]
    public WeeklySeriesConfigDto? Config { get; init; }

    [JsonPropertyName("reminder")]
    public string? Reminder { get; init; }

    [JsonPropertyName("list")]
    public List<PopularArchiveDto>? List { get; init; }

    internal override bool HasContent() => List is not null;
}

internal sealed class PreciousData : BiliPayload
{
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("explain")]
    public string? Explain { get; init; }

    [JsonPropertyName("list")]
    public List<PopularArchiveDto>? List { get; init; }

    internal override bool HasContent() => List is not null;
}

internal sealed class RankingData : BiliPayload
{
    [JsonPropertyName("note")]
    public string? Note { get; init; }

    [JsonPropertyName("list")]
    public List<PopularArchiveDto>? List { get; init; }

    internal override bool HasContent() => List is not null;
}

/// <summary>Season ranking list; answered under <c>result</c> or <c>data</c> depending on the season type.</summary>
internal sealed class PgcRankData : BiliPayload
{
    [JsonPropertyName("note")]
    public string? Note { get; init; }

    [JsonPropertyName("list")]
    public List<PgcRankItemDto>? List { get; init; }

    internal override bool HasContent() => List is not null;
}

internal sealed class PgcRankItemDto
{
    [JsonPropertyName("season_id")]
    public long SeasonId { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("ss_horizontal_cover")]
    public string? HorizontalCover { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("rating")]
    public string? Rating { get; init; }

    [JsonPropertyName("new_ep")]
    public PgcNewEpisodeDto? NewEpisode { get; init; }

    [JsonPropertyName("badge_info")]
    public PgcBadgeDto? Badge { get; init; }
}
