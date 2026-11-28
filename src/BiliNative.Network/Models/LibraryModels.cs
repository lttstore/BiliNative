namespace BiliNative.Network.Models;

/// <summary>Position in the watch history; pass it back to load the next page.</summary>
public sealed record HistoryCursor(long Max, long ViewAt, string Business);

/// <summary>A video in the watch history.</summary>
/// <param name="Aid">The video's aid (the history target id).</param>
/// <param name="ProgressSeconds">Seconds already watched; -1 when watched to the end.</param>
public sealed record HistoryItem(
    long Aid,
    string Bvid,
    long Cid,
    string Title,
    string CoverUrl,
    VideoOwner Owner,
    int DurationSeconds,
    DateTimeOffset ViewedAt,
    int ProgressSeconds);

/// <summary>One page of the watch history, newest first.</summary>
/// <param name="Next">Cursor of the following page; null when the history is exhausted.</param>
public sealed record HistoryPage(IReadOnlyList<HistoryItem> Items, HistoryCursor? Next);

/// <summary>One page of watch-history search results.</summary>
public sealed record HistorySearchPage(IReadOnlyList<HistoryItem> Items, bool HasMore);

/// <summary>A favorite folder created by the account.</summary>
public sealed record FavoriteFolder(long Id, string Title, int MediaCount);

/// <summary>A video in a favorite folder.</summary>
/// <param name="Aid">The video's aid, which is also the resource id used to unfavorite it.</param>
/// <param name="Cid">First part of the video; 0 when unknown.</param>
/// <param name="IsInvalid">True when the video was deleted or hidden and can no longer be played.</param>
public sealed record FavoriteItem(
    long Aid,
    string Bvid,
    long Cid,
    string Title,
    string CoverUrl,
    int DurationSeconds,
    DateTimeOffset PublishedAt,
    DateTimeOffset FavoritedAt,
    VideoOwner Owner,
    long PlayCount,
    long DanmakuCount,
    bool IsInvalid);

/// <summary>One page of a favorite folder.</summary>
public sealed record FavoritePage(IReadOnlyList<FavoriteItem> Items, bool HasMore);

/// <summary>What a favorite subscription points at.</summary>
public enum FavoriteSubscriptionKind
{
    /// <summary>A favorite folder created by another user.</summary>
    Folder,

    /// <summary>A video series (合集) of an uploader.</summary>
    Season,
}

/// <summary>A favorite folder or video series the account subscribed to.</summary>
/// <param name="Id">Folder id (media id) or series id (season id), depending on <paramref name="Kind"/>.</param>
/// <param name="IsInvalid">True when the folder or series was deleted or hidden.</param>
public sealed record FavoriteSubscription(
    FavoriteSubscriptionKind Kind,
    long Id,
    string Title,
    string CoverUrl,
    int MediaCount,
    VideoOwner Owner,
    bool IsInvalid);

/// <summary>
/// One page of a subscribed video series. The server may ignore paging and return every video at once.
/// </summary>
/// <param name="MediaCount">Number of videos of the whole series as reported by the server; 0 when unknown.</param>
public sealed record FavoriteSeasonPage(IReadOnlyList<FavoriteItem> Items, int MediaCount);
