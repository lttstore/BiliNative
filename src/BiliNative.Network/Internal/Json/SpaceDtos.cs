using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

/// <summary><c>x/space/wbi/acc/info</c>: the user's public profile.</summary>
internal sealed class SpaceAccInfoData : BiliPayload
{
    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("face")]
    public string? Face { get; init; }

    [JsonPropertyName("sign")]
    public string? Sign { get; init; }

    [JsonPropertyName("level")]
    public int Level { get; init; }

    /// <summary>1 while the account is banned.</summary>
    [JsonPropertyName("silence")]
    public int Silence { get; init; }

    [JsonPropertyName("is_senior_member")]
    public int IsSeniorMember { get; init; }

    [JsonPropertyName("is_followed")]
    public bool IsFollowed { get; init; }

    [JsonPropertyName("official")]
    public SpaceOfficialDto? Official { get; init; }

    [JsonPropertyName("vip")]
    public SpaceVipDto? Vip { get; init; }

    [JsonPropertyName("top_photo")]
    public string? TopPhoto { get; init; }

    /// <summary>
    /// Banner the space shows for special accounts (deleted, banned, memorial): an object with <c>content</c>, or an
    /// empty object or array when there is none.
    /// </summary>
    [JsonPropertyName("sys_notice")]
    public JsonElement SysNotice { get; init; }

    internal override bool HasContent() => Mid > 0;
}

internal sealed class SpaceOfficialDto
{
    /// <summary>0 for none.</summary>
    [JsonPropertyName("role")]
    public int Role { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("desc")]
    public string? Desc { get; init; }

    /// <summary>-1 none, 0 personal, 1 organization.</summary>
    [JsonPropertyName("type")]
    public int Type { get; init; }
}

internal sealed class SpaceVipDto
{
    /// <summary>0 none, 1 monthly, 2 annual.</summary>
    [JsonPropertyName("type")]
    public int Type { get; init; }

    /// <summary>1 while active.</summary>
    [JsonPropertyName("status")]
    public int Status { get; init; }

    [JsonPropertyName("label")]
    public SpaceVipLabelDto? Label { get; init; }
}

internal sealed class SpaceVipLabelDto
{
    [JsonPropertyName("text")]
    public string? Text { get; init; }
}

/// <summary><c>x/relation/stat</c>: following and follower counts.</summary>
internal sealed class RelationStatData : BiliPayload
{
    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("following")]
    public long Following { get; init; }

    [JsonPropertyName("follower")]
    public long Follower { get; init; }
}

/// <summary><c>x/space/upstat</c>: like and view totals; an empty object for anonymous sessions.</summary>
internal sealed class SpaceUpStatData : BiliPayload
{
    [JsonPropertyName("archive")]
    public SpaceUpStatViewDto? Archive { get; init; }

    [JsonPropertyName("article")]
    public SpaceUpStatViewDto? Article { get; init; }

    [JsonPropertyName("likes")]
    public long? Likes { get; init; }
}

internal sealed class SpaceUpStatViewDto
{
    [JsonPropertyName("view")]
    public long View { get; init; }
}

/// <summary><c>x/web-interface/card</c>: the user card, a lighter profile that also carries the like total.</summary>
internal sealed class UserCardData : BiliPayload
{
    [JsonPropertyName("card")]
    public UserCardDto? Card { get; init; }

    [JsonPropertyName("following")]
    public bool Following { get; init; }

    [JsonPropertyName("archive_count")]
    public long ArchiveCount { get; init; }

    [JsonPropertyName("follower")]
    public long Follower { get; init; }

    [JsonPropertyName("like_num")]
    public long LikeNum { get; init; }

    internal override bool HasContent() => Card is not null;
}

internal sealed class UserCardDto
{
    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("face")]
    public string? Face { get; init; }

    [JsonPropertyName("sign")]
    public string? Sign { get; init; }

    [JsonPropertyName("attention")]
    public long Attention { get; init; }

    [JsonPropertyName("fans")]
    public long Fans { get; init; }

    [JsonPropertyName("spacesta")]
    public int SpaceSta { get; init; }

    [JsonPropertyName("level_info")]
    public NavLevelDto? LevelInfo { get; init; }

    [JsonPropertyName("Official")]
    public SpaceOfficialDto? Official { get; init; }

    [JsonPropertyName("vip")]
    public SpaceVipDto? Vip { get; init; }
}

/// <summary><c>x/space/wbi/arc/search</c>: one page of the user's uploads.</summary>
internal sealed class SpaceArcSearchData : BiliPayload
{
    [JsonPropertyName("list")]
    public SpaceArcListDto? List { get; init; }

    [JsonPropertyName("page")]
    public SpaceArcPageDto? Page { get; init; }

    /// <summary>True when risk control withheld the list although the code is 0.</summary>
    [JsonPropertyName("is_risk")]
    public bool IsRisk { get; init; }

    internal override bool HasContent() => List is not null || Page is not null;
}

internal sealed class SpaceArcListDto
{
    [JsonPropertyName("vlist")]
    public List<SpaceArcDto>? VList { get; init; }
}

internal sealed class SpaceArcPageDto
{
    [JsonPropertyName("pn")]
    public int Pn { get; init; }

    [JsonPropertyName("ps")]
    public int Ps { get; init; }

    [JsonPropertyName("count")]
    public int Count { get; init; }
}

internal sealed class SpaceArcDto
{
    [JsonPropertyName("aid")]
    public long Aid { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("pic")]
    public string? Pic { get; init; }

    [JsonPropertyName("author")]
    public string? Author { get; init; }

    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    /// <summary>Publish time, unix seconds.</summary>
    [JsonPropertyName("created")]
    public long Created { get; init; }

    /// <summary>Duration as <c>mm:ss</c> or <c>h:mm:ss</c>.</summary>
    [JsonPropertyName("length")]
    public string? Length { get; init; }

    /// <summary>A number, or <c>"--"</c> when the uploader hides the count.</summary>
    [JsonPropertyName("play")]
    public JsonElement Play { get; init; }

    /// <summary>Danmaku count.</summary>
    [JsonPropertyName("video_review")]
    public JsonElement VideoReview { get; init; }

    [JsonPropertyName("is_union_video")]
    public int IsUnionVideo { get; init; }

    [JsonPropertyName("is_charging_arc")]
    public bool IsChargingArc { get; init; }

    [JsonPropertyName("is_live_playback")]
    public int IsLivePlayback { get; init; }
}

/// <summary><c>x/series/recArchivesByKeywords</c>: the uploads as the space search lists them, newest first.</summary>
internal sealed class SeriesArchivesData : BiliPayload
{
    [JsonPropertyName("archives")]
    public List<SeriesArchiveDto>? Archives { get; init; }

    [JsonPropertyName("page")]
    public SeriesArchivesPageDto? Page { get; init; }

    internal override bool HasContent() => Archives is not null || Page is not null;
}

internal sealed class SeriesArchivesPageDto
{
    [JsonPropertyName("num")]
    public int Num { get; init; }

    [JsonPropertyName("size")]
    public int Size { get; init; }

    [JsonPropertyName("total")]
    public int Total { get; init; }
}

internal sealed class SeriesArchiveDto
{
    [JsonPropertyName("aid")]
    public long Aid { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("pic")]
    public string? Pic { get; init; }

    /// <summary>Publish time, unix seconds.</summary>
    [JsonPropertyName("pubdate")]
    public long PubDate { get; init; }

    /// <summary>Duration in seconds.</summary>
    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    [JsonPropertyName("stat")]
    public SeriesArchiveStatDto? Stat { get; init; }
}

internal sealed class SeriesArchiveStatDto
{
    [JsonPropertyName("view")]
    public long View { get; init; }
}
