using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal sealed class DynamicFeedData : BiliPayload
{
    [JsonPropertyName("has_more")]
    public bool HasMore { get; init; }

    [JsonPropertyName("items")]
    public List<DynamicItemDto>? Items { get; init; }

    [JsonPropertyName("offset")]
    public string? Offset { get; init; }

    [JsonPropertyName("update_baseline")]
    public string? UpdateBaseline { get; init; }

    [JsonPropertyName("update_num")]
    public int UpdateNum { get; init; }

    internal override bool HasContent() => Items is not null;
}

internal sealed class DynamicItemDto
{
    [JsonPropertyName("id_str")]
    public string? IdStr { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("visible")]
    public bool Visible { get; init; } = true;

    [JsonPropertyName("basic")]
    public DynamicBasicDto? Basic { get; init; }

    [JsonPropertyName("modules")]
    public DynamicModulesDto? Modules { get; init; }

    [JsonPropertyName("orig")]
    public DynamicItemDto? Orig { get; init; }
}

internal sealed class DynamicBasicDto
{
    [JsonPropertyName("comment_id_str")]
    public string? CommentIdStr { get; init; }

    [JsonPropertyName("comment_type")]
    public int CommentType { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }

    [JsonPropertyName("rid_str")]
    public string? RidStr { get; init; }
}

internal sealed class DynamicModulesDto
{
    [JsonPropertyName("module_author")]
    public DynamicAuthorDto? Author { get; init; }

    [JsonPropertyName("module_dynamic")]
    public DynamicBodyDto? Dynamic { get; init; }

    [JsonPropertyName("module_stat")]
    public DynamicStatDto? Stat { get; init; }
}

internal sealed class DynamicAuthorDto
{
    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("face")]
    public string? Face { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("pub_action")]
    public string? PubAction { get; init; }

    [JsonPropertyName("pub_time")]
    public string? PubTime { get; init; }

    [JsonPropertyName("pub_ts")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? PubTs { get; init; }

    [JsonPropertyName("is_top")]
    public bool IsTop { get; init; }

    [JsonPropertyName("vip")]
    public DynamicVipDto? Vip { get; init; }
}

internal sealed class DynamicVipDto
{
    [JsonPropertyName("status")]
    public int Status { get; init; }

    [JsonPropertyName("nickname_color")]
    public string? NicknameColor { get; init; }
}

internal sealed class DynamicStatDto
{
    [JsonPropertyName("comment")]
    public DynamicStatItemDto? Comment { get; init; }

    [JsonPropertyName("forward")]
    public DynamicStatItemDto? Forward { get; init; }

    [JsonPropertyName("like")]
    public DynamicStatItemDto? Like { get; init; }
}

internal sealed class DynamicStatItemDto
{
    [JsonPropertyName("count")]
    public long Count { get; init; }

    /// <summary>For likes: whether the account liked the dynamic.</summary>
    [JsonPropertyName("status")]
    public bool Status { get; init; }

    [JsonPropertyName("forbidden")]
    public bool Forbidden { get; init; }
}

internal sealed class DynamicBodyDto
{
    [JsonPropertyName("desc")]
    public DynamicDescDto? Desc { get; init; }

    [JsonPropertyName("major")]
    public DynamicMajorDto? Major { get; init; }

    [JsonPropertyName("additional")]
    public DynamicAdditionalDto? Additional { get; init; }

    [JsonPropertyName("topic")]
    public DynamicTopicDto? Topic { get; init; }
}

internal sealed class DynamicDescDto
{
    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("rich_text_nodes")]
    public List<DynamicRichNodeDto>? RichTextNodes { get; init; }

    [JsonPropertyName("has_more")]
    public bool HasMore { get; init; }
}

internal sealed class DynamicRichNodeDto
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("orig_text")]
    public string? OrigText { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }

    [JsonPropertyName("rid")]
    public string? Rid { get; init; }

    [JsonPropertyName("emoji")]
    public DynamicEmojiDto? Emoji { get; init; }

    [JsonPropertyName("pics")]
    public List<DynamicPictureDto>? Pics { get; init; }
}

internal sealed class DynamicEmojiDto
{
    [JsonPropertyName("icon_url")]
    public string? IconUrl { get; init; }

    [JsonPropertyName("webp_url")]
    public string? WebpUrl { get; init; }

    /// <summary>1 inline size, 2 large.</summary>
    [JsonPropertyName("size")]
    public int Size { get; init; }

    [JsonPropertyName("text")]
    public string? Text { get; init; }
}

/// <summary>Picture of an opus (<c>url</c>), an old draw (<c>src</c>) or a picture node (<c>src</c>).</summary>
internal sealed class DynamicPictureDto
{
    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("src")]
    public string? Src { get; init; }

    [JsonPropertyName("width")]
    public double Width { get; init; }

    [JsonPropertyName("height")]
    public double Height { get; init; }
}

internal sealed class DynamicTopicDto
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }
}

internal sealed class DynamicMajorDto
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("archive")]
    public DynamicArchiveDto? Archive { get; init; }

    [JsonPropertyName("ugc_season")]
    public DynamicArchiveDto? UgcSeason { get; init; }

    [JsonPropertyName("opus")]
    public DynamicOpusDto? Opus { get; init; }

    [JsonPropertyName("draw")]
    public DynamicDrawDto? Draw { get; init; }

    [JsonPropertyName("article")]
    public DynamicArticleDto? Article { get; init; }

    [JsonPropertyName("live_rcmd")]
    public DynamicLiveRcmdDto? LiveRcmd { get; init; }

    [JsonPropertyName("live")]
    public DynamicLiveDto? Live { get; init; }

    [JsonPropertyName("pgc")]
    public DynamicPgcDto? Pgc { get; init; }

    [JsonPropertyName("courses")]
    public DynamicCommonDto? Courses { get; init; }

    [JsonPropertyName("common")]
    public DynamicCommonDto? Common { get; init; }

    [JsonPropertyName("music")]
    public DynamicCommonDto? Music { get; init; }

    [JsonPropertyName("medialist")]
    public DynamicCommonDto? Medialist { get; init; }

    [JsonPropertyName("upower_common")]
    public DynamicCommonDto? UpowerCommon { get; init; }

    [JsonPropertyName("none")]
    public DynamicNoneDto? None { get; init; }

    [JsonPropertyName("blocked")]
    public DynamicBlockedDto? Blocked { get; init; }
}

internal sealed class DynamicBadgeDto
{
    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("color")]
    public string? Color { get; init; }

    [JsonPropertyName("bg_color")]
    public string? BgColor { get; init; }
}

internal sealed class DynamicArchiveDto
{
    [JsonPropertyName("aid")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? Aid { get; init; }

    [JsonPropertyName("bvid")]
    public string? Bvid { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("desc")]
    public string? Desc { get; init; }

    [JsonPropertyName("duration_text")]
    public string? DurationText { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }

    [JsonPropertyName("badge")]
    public DynamicBadgeDto? Badge { get; init; }

    [JsonPropertyName("stat")]
    public DynamicPlayStatDto? Stat { get; init; }
}

internal sealed class DynamicPlayStatDto
{
    [JsonPropertyName("play")]
    public string? Play { get; init; }

    [JsonPropertyName("danmaku")]
    public string? Danmaku { get; init; }
}

internal sealed class DynamicOpusDto
{
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }

    [JsonPropertyName("summary")]
    public DynamicDescDto? Summary { get; init; }

    [JsonPropertyName("pics")]
    public List<DynamicPictureDto>? Pics { get; init; }
}

internal sealed class DynamicDrawDto
{
    [JsonPropertyName("items")]
    public List<DynamicPictureDto>? Items { get; init; }
}

internal sealed class DynamicArticleDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("desc")]
    public string? Desc { get; init; }

    [JsonPropertyName("label")]
    public string? Label { get; init; }

    [JsonPropertyName("covers")]
    public List<string>? Covers { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }
}

/// <summary><c>content</c> is a JSON document of its own (<see cref="DynamicLiveContentDto"/>).</summary>
internal sealed class DynamicLiveRcmdDto
{
    [JsonPropertyName("content")]
    public string? Content { get; init; }
}

internal sealed class DynamicLiveContentDto
{
    [JsonPropertyName("live_play_info")]
    public DynamicLivePlayInfoDto? LivePlayInfo { get; init; }
}

internal sealed class DynamicLivePlayInfoDto
{
    [JsonPropertyName("room_id")]
    public long RoomId { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("area_name")]
    public string? AreaName { get; init; }

    [JsonPropertyName("live_status")]
    public int LiveStatus { get; init; }

    [JsonPropertyName("link")]
    public string? Link { get; init; }

    [JsonPropertyName("online")]
    public long Online { get; init; }

    [JsonPropertyName("watched_show")]
    public DynamicWatchedShowDto? WatchedShow { get; init; }
}

internal sealed class DynamicWatchedShowDto
{
    [JsonPropertyName("text_large")]
    public string? TextLarge { get; init; }
}

internal sealed class DynamicLiveDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("desc_first")]
    public string? DescFirst { get; init; }

    [JsonPropertyName("desc_second")]
    public string? DescSecond { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }

    [JsonPropertyName("live_state")]
    public int LiveState { get; init; }
}

internal sealed class DynamicPgcDto
{
    [JsonPropertyName("season_id")]
    public long SeasonId { get; init; }

    [JsonPropertyName("epid")]
    public long EpId { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }

    [JsonPropertyName("badge")]
    public DynamicBadgeDto? Badge { get; init; }

    [JsonPropertyName("stat")]
    public DynamicPlayStatDto? Stat { get; init; }
}

/// <summary>Shared shape of the link-card majors: common, courses, music, medialist and upower_common.</summary>
internal sealed class DynamicCommonDto
{
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("sub_title")]
    public string? SubTitle { get; init; }

    [JsonPropertyName("desc")]
    public string? Desc { get; init; }

    [JsonPropertyName("label")]
    public string? Label { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }

    [JsonPropertyName("badge")]
    public DynamicBadgeDto? Badge { get; init; }
}

internal sealed class DynamicNoneDto
{
    [JsonPropertyName("tips")]
    public string? Tips { get; init; }
}

internal sealed class DynamicBlockedDto
{
    [JsonPropertyName("hint_message")]
    public string? HintMessage { get; init; }
}

internal sealed class DynamicAdditionalDto
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("common")]
    public DynamicAdditionalCommonDto? Common { get; init; }

    [JsonPropertyName("reserve")]
    public DynamicReserveDto? Reserve { get; init; }

    [JsonPropertyName("goods")]
    public DynamicGoodsDto? Goods { get; init; }

    [JsonPropertyName("vote")]
    public DynamicVoteDto? Vote { get; init; }

    [JsonPropertyName("ugc")]
    public DynamicAdditionalUgcDto? Ugc { get; init; }
}

internal sealed class DynamicAdditionalCommonDto
{
    [JsonPropertyName("head_text")]
    public string? HeadText { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("desc1")]
    public string? Desc1 { get; init; }

    [JsonPropertyName("desc2")]
    public string? Desc2 { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }
}

internal sealed class DynamicReserveDto
{
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("desc1")]
    public DynamicReserveTextDto? Desc1 { get; init; }

    [JsonPropertyName("desc2")]
    public DynamicReserveTextDto? Desc2 { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }
}

internal sealed class DynamicReserveTextDto
{
    [JsonPropertyName("text")]
    public string? Text { get; init; }
}

internal sealed class DynamicGoodsDto
{
    [JsonPropertyName("head_text")]
    public string? HeadText { get; init; }

    [JsonPropertyName("items")]
    public List<DynamicGoodsItemDto>? Items { get; init; }
}

internal sealed class DynamicGoodsItemDto
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("brief")]
    public string? Brief { get; init; }

    [JsonPropertyName("price")]
    public string? Price { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }
}

internal sealed class DynamicVoteDto
{
    [JsonPropertyName("desc")]
    public string? Desc { get; init; }

    [JsonPropertyName("join_num")]
    public long JoinNum { get; init; }
}

internal sealed class DynamicAdditionalUgcDto
{
    [JsonPropertyName("head_text")]
    public string? HeadText { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("desc_second")]
    public string? DescSecond { get; init; }

    [JsonPropertyName("duration")]
    public string? Duration { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }
}

/// <summary>Body of <c>dyn/thumb</c>; <see cref="Up"/> is 1 to like and 2 to take the like back.</summary>
internal sealed class DynamicThumbBody
{
    [JsonPropertyName("dyn_id_str")]
    public required string DynamicId { get; init; }

    [JsonPropertyName("up")]
    public int Up { get; init; }
}

internal sealed class DynamicPortalData : BiliPayload
{
    [JsonPropertyName("up_list")]
    public DynamicUpListDto? UpList { get; init; }

    [JsonPropertyName("live_users")]
    public DynamicLiveUsersDto? LiveUsers { get; init; }

    internal override bool HasContent() => UpList is not null || LiveUsers is not null;
}

internal sealed class DynamicUpListDto
{
    [JsonPropertyName("items")]
    public List<DynamicUpDto>? Items { get; init; }
}

internal sealed class DynamicUpDto
{
    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("uname")]
    public string? Uname { get; init; }

    [JsonPropertyName("face")]
    public string? Face { get; init; }

    [JsonPropertyName("has_update")]
    public bool HasUpdate { get; init; }
}

internal sealed class DynamicLiveUsersDto
{
    [JsonPropertyName("count")]
    public int Count { get; init; }

    [JsonPropertyName("items")]
    public List<DynamicLiveUserDto>? Items { get; init; }
}

internal sealed class DynamicLiveUserDto
{
    [JsonPropertyName("mid")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? Mid { get; init; }

    [JsonPropertyName("uname")]
    public string? Uname { get; init; }

    [JsonPropertyName("face")]
    public string? Face { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("room_id")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? RoomId { get; init; }

    [JsonPropertyName("jump_url")]
    public string? JumpUrl { get; init; }
}

/// <summary>Reads ids the server sends as a string or as a number into their text.</summary>
internal sealed class StringOrNumberConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String => reader.GetString(),
        JsonTokenType.Number => System.Text.Encoding.UTF8.GetString(reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan),
        JsonTokenType.Null => null,
        _ => throw new JsonException($"Expected a string or a number, got {reader.TokenType}."),
    };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
