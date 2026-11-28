namespace BiliNative.App.Models;

/// <summary>Data shown by a video card in feed lists.</summary>
/// <param name="CoverUrl">Cover image URL; null or empty keeps the placeholder.</param>
/// <param name="RcmdReason">Recommendation reason text such as "1.2万点赞"; shown as a tag when present.</param>
/// <param name="IsFollowed">True when the uploader is followed; shown as an "已关注" tag.</param>
/// <param name="BadgeText">Status badge at the top right of the cover; null or empty hides it.</param>
/// <param name="ShowStats">False hides the play and danmaku counts of the cover strip.</param>
/// <param name="IsUnavailable">True for a video that can no longer be played: the cover is dimmed and the card cannot be opened.</param>
/// <param name="ShowDanmakuCount">False hides only the danmaku count of the cover strip, for lists that do not report it.</param>
/// <param name="TitleSegments">The title split into runs whose keyword matches are highlighted (search results); null shows <paramref name="Title"/>.</param>
public sealed record VideoCardItem(
    string Bvid,
    long Aid,
    long Cid,
    string Title,
    string? CoverUrl,
    long OwnerMid,
    string OwnerName,
    string? OwnerFace,
    long PlayCount,
    long DanmakuCount,
    int DurationSeconds,
    DateTimeOffset PubDate,
    string? RcmdReason = null,
    bool IsFollowed = false,
    string? BadgeText = null,
    bool ShowStats = true,
    bool IsUnavailable = false,
    IReadOnlyList<BiliNative.Network.Models.TextSegment>? TitleSegments = null,
    bool ShowDanmakuCount = true);
