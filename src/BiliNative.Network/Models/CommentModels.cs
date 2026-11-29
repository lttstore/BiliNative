namespace BiliNative.Network.Models;

/// <summary>Sort order of a comment list.</summary>
public enum CommentOrder
{
    /// <summary>By popularity (最热).</summary>
    Hot,

    /// <summary>By post time, newest first (最新).</summary>
    Newest,
}

/// <summary>The logged-in account's attitude to a comment.</summary>
public enum CommentAttitude
{
    None,
    Liked,
    Disliked,
}

/// <summary>Commenter profile.</summary>
/// <param name="Level">Account level, 0-6.</param>
/// <param name="IsVip">Holds an active big-member subscription.</param>
public sealed record CommentUser(long Mid, string Name, string AvatarUrl, int Level, bool IsVip)
{
    /// <summary>Name colour granted by the subscription (<c>#RRGGBB</c>); null for the default colour.</summary>
    public string? NameColor { get; init; }

    /// <summary>Senior member (硬核会员), marked with a lightning bolt on the level badge.</summary>
    public bool IsSenior { get; init; }
}

/// <summary>An emote referenced in a comment as <c>[name]</c>.</summary>
/// <param name="IsLarge">A large emote (<c>meta.size</c> 2) rather than an inline one.</param>
public sealed record CommentEmote(string Text, string ImageUrl, bool IsLarge = false);

/// <summary>A picture attached to a comment; the size is that of the original image in pixels.</summary>
public sealed record CommentPicture(string Url, int Width, int Height);

/// <summary>One page of the replies under a top-level comment.</summary>
public sealed record CommentReplyPage
{
    /// <summary>Total number of replies under the comment.</summary>
    public int TotalCount { get; init; }

    public required IReadOnlyList<Comment> Items { get; init; }

    public bool HasMore { get; init; }
}

/// <summary>A top-level comment or one of its replies.</summary>
public sealed record Comment
{
    public long Id { get; init; }

    public required CommentUser User { get; init; }

    /// <summary>Plain text; emotes appear as <c>[name]</c> placeholders listed in <see cref="Emotes"/>.</summary>
    public string Message { get; init; } = string.Empty;

    public IReadOnlyList<CommentEmote> Emotes { get; init; } = [];

    public long LikeCount { get; init; }

    /// <summary>Whether the logged-in account liked or disliked the comment; always none when anonymous.</summary>
    public CommentAttitude Attitude { get; init; }

    public DateTimeOffset PostedAt { get; init; }

    /// <summary>Total number of replies under a top-level comment; 0 for a reply.</summary>
    public int ReplyCount { get; init; }

    /// <summary>The few replies the list returns inline; empty for a reply.</summary>
    public IReadOnlyList<Comment> Replies { get; init; } = [];

    /// <summary>Label of the entry to the full reply list (e.g. 共5条回复); null when the response has none.</summary>
    public string? ReplyEntryText { get; init; }

    /// <summary>The commenter's IP region as the server words it (e.g. IP属地：广东); null when the response has none.</summary>
    public string? Location { get; init; }

    public IReadOnlyList<CommentPicture> Pictures { get; init; } = [];

    /// <summary>Label chips shown under the comment, e.g. UP主觉得很赞.</summary>
    public IReadOnlyList<string> Labels { get; init; } = [];

    /// <summary>Id of the top-level comment; 0 for a top-level comment.</summary>
    public long RootId { get; init; }

    /// <summary>Id of the comment this one answers; equals <see cref="RootId"/> for a direct reply.</summary>
    public long ParentId { get; init; }

    /// <summary>Id of the reply that started the conversation this one belongs to; 0 for a top-level comment.</summary>
    public long DialogId { get; init; }
}

/// <summary>One page of a conversation between replies, in chain order.</summary>
public sealed record CommentDialogPage
{
    public required IReadOnlyList<Comment> Items { get; init; }

    /// <summary>Floor to continue from; null on the last page.</summary>
    public long? NextMinFloor { get; init; }
}

/// <summary>A set of emotes offered in the comment box.</summary>
/// <param name="IsText">Text emoticons, inserted as they are, rather than pictures.</param>
/// <param name="IsLarge">Large emotes, shown bigger in the panel and in comments.</param>
public sealed record EmotePackage(long Id, string Name, string IconUrl, bool IsText, bool IsLarge, IReadOnlyList<Emote> Emotes);

/// <summary>An emote of a package.</summary>
/// <param name="Text">What is written into the comment: <c>[name]</c>, or the emoticon itself.</param>
/// <param name="ImageUrl">Empty for a text emoticon.</param>
/// <param name="IsLocked">The account may not use it.</param>
public sealed record Emote(string Text, string ImageUrl, bool IsLocked);

/// <summary>A comment the account has just published.</summary>
/// <param name="Id">Id (<c>rpid</c>) of the new comment.</param>
/// <param name="Comment">The comment as the server stored it; null when the response carries only the id.</param>
public sealed record PostedComment(long Id, Comment? Comment);

/// <summary>One page of the main comment list.</summary>
public sealed record CommentListPage
{
    /// <summary>Number of comments (including replies) of the subject.</summary>
    public long TotalCount { get; init; }

    public required IReadOnlyList<Comment> Items { get; init; }

    /// <summary>Opaque token for the next page; pass it back unchanged. Null on the last page.</summary>
    public string? NextOffset { get; init; }

    public bool IsEnd { get; init; }
}
