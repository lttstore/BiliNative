using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal sealed class ViewDetailData : BiliPayload
{
    [JsonPropertyName("View")]
    public ViewDto? View { get; init; }

    [JsonPropertyName("Card")]
    public CardWrapDto? Card { get; init; }

    [JsonPropertyName("Tags")]
    public List<TagDto>? Tags { get; init; }

    [JsonPropertyName("Related")]
    public List<RelatedDto>? Related { get; init; }

    internal override bool HasContent() => View is not null;
}

internal sealed class ViewDto
{
    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("aid")]
    public long Aid { get; init; }

    [JsonPropertyName("cid")]
    public long Cid { get; init; }

    [JsonPropertyName("videos")]
    public int Videos { get; init; }

    [JsonPropertyName("tid")]
    public int Tid { get; init; }

    [JsonPropertyName("tname")]
    public string? TypeName { get; init; }

    [JsonPropertyName("copyright")]
    public int Copyright { get; init; }

    [JsonPropertyName("pic")]
    public string? Pic { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("pubdate")]
    public long PubDate { get; init; }

    [JsonPropertyName("desc")]
    public string? Desc { get; init; }

    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    [JsonPropertyName("owner")]
    public OwnerDto? Owner { get; init; }

    [JsonPropertyName("stat")]
    public ViewStatDto? Stat { get; init; }

    [JsonPropertyName("dynamic")]
    public string? Dynamic { get; init; }

    [JsonPropertyName("dimension")]
    public DimensionDto? Dimension { get; init; }

    [JsonPropertyName("pages")]
    public List<PageDto>? Pages { get; init; }

    [JsonPropertyName("ugc_season")]
    public UgcSeasonDto? UgcSeason { get; init; }
}

internal sealed class ViewStatDto
{
    [JsonPropertyName("view")]
    public long View { get; init; }

    [JsonPropertyName("danmaku")]
    public long Danmaku { get; init; }

    [JsonPropertyName("reply")]
    public long Reply { get; init; }

    [JsonPropertyName("favorite")]
    public long Favorite { get; init; }

    [JsonPropertyName("coin")]
    public long Coin { get; init; }

    [JsonPropertyName("share")]
    public long Share { get; init; }

    [JsonPropertyName("like")]
    public long Like { get; init; }

    [JsonPropertyName("his_rank")]
    public int HisRank { get; init; }
}

internal sealed class PageDto
{
    [JsonPropertyName("cid")]
    public long Cid { get; init; }

    [JsonPropertyName("page")]
    public int Page { get; init; }

    [JsonPropertyName("part")]
    public string? Part { get; init; }

    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    [JsonPropertyName("dimension")]
    public DimensionDto? Dimension { get; init; }

    [JsonPropertyName("first_frame")]
    public string? FirstFrame { get; init; }
}

internal sealed class UgcSeasonDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("intro")]
    public string? Intro { get; init; }

    [JsonPropertyName("ep_count")]
    public int EpisodeCount { get; init; }

    [JsonPropertyName("is_pay_season")]
    public bool IsPaySeason { get; init; }

    [JsonPropertyName("stat")]
    public UgcSeasonStatDto? Stat { get; init; }

    [JsonPropertyName("sections")]
    public List<UgcSectionDto>? Sections { get; init; }
}

internal sealed class UgcSeasonStatDto
{
    [JsonPropertyName("view")]
    public long View { get; init; }

    [JsonPropertyName("danmaku")]
    public long Danmaku { get; init; }

    [JsonPropertyName("fav")]
    public long Favorite { get; init; }

    [JsonPropertyName("like")]
    public long Like { get; init; }
}

internal sealed class UgcSectionDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("episodes")]
    public List<UgcEpisodeDto>? Episodes { get; init; }
}

internal sealed class UgcEpisodeDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("aid")]
    public long Aid { get; init; }

    [JsonPropertyName("cid")]
    public long Cid { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("arc")]
    public UgcArcDto? Arc { get; init; }
}

internal sealed class UgcArcDto
{
    [JsonPropertyName("pic")]
    public string? Pic { get; init; }

    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    [JsonPropertyName("pubdate")]
    public long PubDate { get; init; }

    [JsonPropertyName("stat")]
    public CardStatDto? Stat { get; init; }
}

internal sealed class CardWrapDto
{
    [JsonPropertyName("card")]
    public CardDto? Card { get; init; }

    [JsonPropertyName("follower")]
    public long Follower { get; init; }

    [JsonPropertyName("following")]
    public bool Following { get; init; }

    [JsonPropertyName("like_num")]
    public long LikeNum { get; init; }

    [JsonPropertyName("archive_count")]
    public long ArchiveCount { get; init; }
}

internal sealed class CardDto
{
    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("face")]
    public string? Face { get; init; }

    [JsonPropertyName("sign")]
    public string? Sign { get; init; }
}

internal sealed class TagDto
{
    [JsonPropertyName("tag_id")]
    public long TagId { get; init; }

    [JsonPropertyName("tag_name")]
    public string? TagName { get; init; }

    [JsonPropertyName("tag_type")]
    public string? TagType { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }
}

internal sealed class RelatedDto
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

    [JsonPropertyName("is_ogv")]
    public bool IsOgv { get; init; }

    [JsonPropertyName("rcmd_reason")]
    public string? RcmdReason { get; init; }
}
