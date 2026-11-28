namespace BiliNative.Network.Models;

/// <summary>Kind of an official verification.</summary>
public enum SpaceOfficialKind
{
    /// <summary>A person (知名UP主, 专业领域认证 ...).</summary>
    Personal,

    /// <summary>An organization (企业, 媒体, 政府 ...).</summary>
    Organization,
}

/// <summary>A user's public profile as their space shows it.</summary>
/// <param name="FaceUrl">Avatar (https); empty when the account has none.</param>
/// <param name="IsSeniorMember">Passed the 硬核会员 test.</param>
/// <param name="OfficialKind">Kind of the official verification; null when the account is not verified.</param>
/// <param name="OfficialTitle">Title of the official verification; empty when not verified.</param>
/// <param name="VipLabel">大会员 label such as 年度大会员; null when the account has no active membership.</param>
/// <param name="IsFollowed">The logged-in account follows this user (always false while anonymous).</param>
/// <param name="IsDeleted">The account was deleted (注销).</param>
/// <param name="IsBanned">The account is banned.</param>
/// <param name="Notice">Notice the space shows for special accounts (deleted, banned, memorial); null when none.</param>
public sealed record SpaceProfile(
    long Mid,
    string Name,
    string FaceUrl,
    string Signature,
    int Level,
    bool IsSeniorMember,
    SpaceOfficialKind? OfficialKind,
    string OfficialTitle,
    string? VipLabel,
    bool IsFollowed,
    bool IsDeleted,
    bool IsBanned,
    string? Notice);

/// <summary>Following and follower counts of a user.</summary>
public sealed record SpaceRelationStat(long Following, long Follower);

/// <summary>Like and view totals of a user's uploads.</summary>
/// <param name="VideoViews">Total views of the videos; null when the server does not report it (anonymous sessions).</param>
public sealed record SpaceUpStat(long Likes, long? VideoViews);

/// <summary>
/// The user card: a lighter profile than <see cref="SpaceProfile"/> that answers under looser risk control and
/// also carries the counters of the space header.
/// </summary>
public sealed record SpaceUserCard(SpaceProfile Profile, long Following, long Follower, long Likes, long VideoCount);

/// <summary>Sort order of a user's uploads (最新发布 / 最多播放 / 最多收藏).</summary>
public enum SpaceVideoOrder
{
    PubDate,
    Click,
    Favorite,
}

/// <summary>One upload of a user.</summary>
/// <param name="Card">The video; <see cref="VideoCard.Cid"/> is not known from the list and stays 0.</param>
/// <param name="IsViewCountHidden">The uploader hides the view count; <see cref="VideoCardStat.View"/> is then 0.</param>
/// <param name="IsChargingOnly">Only 充电 supporters can watch the whole video.</param>
/// <param name="IsCooperation">A 合作 video published together with other uploaders.</param>
/// <param name="HasDanmakuCount">The list reported the danmaku count; otherwise <see cref="VideoCardStat.Danmaku"/> is 0.</param>
public sealed record SpaceVideo(VideoCard Card, bool IsViewCountHidden, bool IsChargingOnly, bool IsCooperation, bool HasDanmakuCount);

/// <summary>One page of a user's uploads.</summary>
/// <param name="TotalCount">Number of uploads in the whole list.</param>
public sealed record SpaceVideoPage(IReadOnlyList<SpaceVideo> Items, int Page, int PageSize, int TotalCount)
{
    /// <summary>No page follows this one.</summary>
    public bool IsLast => Items.Count == 0 || Page * PageSize >= TotalCount;
}
