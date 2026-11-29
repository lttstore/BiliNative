using System.Text.Json.Serialization;

namespace BiliNative.Network.Internal.Json;

internal sealed class CommentMainData : BiliPayload
{
    [JsonPropertyName("cursor")]
    public CommentCursorDto? Cursor { get; init; }

    [JsonPropertyName("replies")]
    public List<CommentDto>? Replies { get; init; }

    internal override bool HasContent() => Cursor is not null;
}

internal sealed class CommentReplyData : BiliPayload
{
    [JsonPropertyName("page")]
    public CommentReplyPageDto? Page { get; init; }

    [JsonPropertyName("replies")]
    public List<CommentDto>? Replies { get; init; }

    internal override bool HasContent() => Page is not null;
}

/// <summary><c>reply/add</c> answer.</summary>
internal sealed class CommentAddData : BiliPayload
{
    [JsonPropertyName("rpid")]
    public long Rpid { get; init; }

    /// <summary>The published comment; may be absent.</summary>
    [JsonPropertyName("reply")]
    public CommentDto? Reply { get; init; }

    internal override bool HasContent() => Rpid != 0;
}

/// <summary><c>reply/dialog/cursor</c> answer: one page of a conversation between replies, in chain order.</summary>
internal sealed class CommentDialogData : BiliPayload
{
    [JsonPropertyName("cursor")]
    public CommentFloorRangeDto? Cursor { get; init; }

    /// <summary>Floor range of the whole conversation.</summary>
    [JsonPropertyName("dialog")]
    public CommentFloorRangeDto? Dialog { get; init; }

    [JsonPropertyName("replies")]
    public List<CommentDto>? Replies { get; init; }

    internal override bool HasContent() => Cursor is not null || Replies is not null;
}

internal sealed class CommentFloorRangeDto
{
    [JsonPropertyName("min_floor")]
    public long MinFloor { get; init; }

    [JsonPropertyName("max_floor")]
    public long MaxFloor { get; init; }
}

/// <summary><c>emote/user/panel/web</c> answer.</summary>
internal sealed class EmotePanelData : BiliPayload
{
    [JsonPropertyName("packages")]
    public List<EmotePackageDto>? Packages { get; init; }

    internal override bool HasContent() => Packages is not null;
}

internal sealed class EmotePackageDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    /// <summary>1 normal, 2 subscriber only, 3 purchased, 4 text emoticons.</summary>
    [JsonPropertyName("type")]
    public int Type { get; init; }

    [JsonPropertyName("meta")]
    public CommentEmoteMetaDto? Meta { get; init; }

    [JsonPropertyName("emote")]
    public List<EmoteDto>? Emote { get; init; }
}

internal sealed class EmoteDto
{
    /// <summary>The token written into a comment, e.g. <c>[doge]</c>; the emoticon itself in a text package.</summary>
    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("flags")]
    public EmoteFlagsDto? Flags { get; init; }
}

internal sealed class EmoteFlagsDto
{
    /// <summary>The account may not use the emote.</summary>
    [JsonPropertyName("no_access")]
    public bool NoAccess { get; init; }
}

internal sealed class CommentReplyPageDto
{
    [JsonPropertyName("count")]
    public int Count { get; init; }
}

internal sealed class CommentCursorDto
{
    [JsonPropertyName("all_count")]
    public long AllCount { get; init; }

    [JsonPropertyName("is_end")]
    public bool IsEnd { get; init; }

    [JsonPropertyName("pagination_reply")]
    public CommentPaginationDto? PaginationReply { get; init; }
}

internal sealed class CommentPaginationDto
{
    [JsonPropertyName("next_offset")]
    public string? NextOffset { get; init; }
}

internal sealed class CommentDto
{
    [JsonPropertyName("rpid")]
    public long Rpid { get; init; }

    [JsonPropertyName("ctime")]
    public long Ctime { get; init; }

    [JsonPropertyName("like")]
    public long Like { get; init; }

    /// <summary>The account's attitude to the comment: 0 none, 1 liked, 2 disliked; always 0 when anonymous.</summary>
    [JsonPropertyName("action")]
    public int Action { get; init; }

    [JsonPropertyName("rcount")]
    public int ReplyCount { get; init; }

    /// <summary>Id of the top-level comment; 0 on a top-level comment.</summary>
    [JsonPropertyName("root")]
    public long Root { get; init; }

    /// <summary>Id of the comment this one answers; equals <see cref="Root"/> for a direct reply.</summary>
    [JsonPropertyName("parent")]
    public long Parent { get; init; }

    /// <summary>Id of the reply that started the conversation this one belongs to; 0 on a top-level comment.</summary>
    [JsonPropertyName("dialog")]
    public long Dialog { get; init; }

    [JsonPropertyName("up_action")]
    public CommentUpActionDto? UpAction { get; init; }

    [JsonPropertyName("card_label")]
    public List<CommentLabelDto>? CardLabel { get; init; }

    [JsonPropertyName("reply_control")]
    public CommentReplyControlDto? ReplyControl { get; init; }

    [JsonPropertyName("member")]
    public CommentMemberDto? Member { get; init; }

    [JsonPropertyName("content")]
    public CommentContentDto? Content { get; init; }

    [JsonPropertyName("replies")]
    public List<CommentDto>? Replies { get; init; }
}

internal sealed class CommentMemberDto
{
    [JsonPropertyName("mid")]
    public long Mid { get; init; }

    [JsonPropertyName("uname")]
    public string? Name { get; init; }

    [JsonPropertyName("avatar")]
    public string? Avatar { get; init; }

    [JsonPropertyName("level_info")]
    public CommentLevelDto? LevelInfo { get; init; }

    [JsonPropertyName("is_senior_member")]
    public int IsSeniorMember { get; init; }

    [JsonPropertyName("vip")]
    public CommentVipDto? Vip { get; init; }
}

internal sealed class CommentLevelDto
{
    [JsonPropertyName("current_level")]
    public int CurrentLevel { get; init; }
}

internal sealed class CommentVipDto
{
    [JsonPropertyName("vipStatus")]
    public int VipStatus { get; init; }

    /// <summary>Name colour granted by the subscription (<c>#RRGGBB</c>); empty without one.</summary>
    [JsonPropertyName("nickname_color")]
    public string? NicknameColor { get; init; }
}

internal sealed class CommentUpActionDto
{
    [JsonPropertyName("like")]
    public bool Like { get; init; }
}

internal sealed class CommentLabelDto
{
    [JsonPropertyName("text_content")]
    public string? Text { get; init; }
}

internal sealed class CommentReplyControlDto
{
    /// <summary>Label of the entry to the reply list, e.g. 共5条回复.</summary>
    [JsonPropertyName("sub_reply_entry_text")]
    public string? SubReplyEntryText { get; init; }

    /// <summary>Commenter's IP region, e.g. IP属地：广东; absent for comments posted before the region was shown.</summary>
    [JsonPropertyName("location")]
    public string? Location { get; init; }
}

internal sealed class CommentPictureDto
{
    [JsonPropertyName("img_src")]
    public string? Src { get; init; }

    [JsonPropertyName("img_width")]
    public double Width { get; init; }

    [JsonPropertyName("img_height")]
    public double Height { get; init; }
}

internal sealed class CommentContentDto
{
    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("emote")]
    public Dictionary<string, CommentEmoteDto>? Emote { get; init; }

    [JsonPropertyName("pictures")]
    public List<CommentPictureDto>? Pictures { get; init; }
}

internal sealed class CommentEmoteDto
{
    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("meta")]
    public CommentEmoteMetaDto? Meta { get; init; }
}

internal sealed class CommentEmoteMetaDto
{
    /// <summary>1 for an inline emote, 2 for a large one.</summary>
    [JsonPropertyName("size")]
    public int Size { get; init; }
}
