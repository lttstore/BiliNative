namespace BiliNative.Network.Models;

/// <summary>A QR code to scan with the bilibili mobile app.</summary>
/// <param name="Url">Content of the QR code.</param>
/// <param name="Key">Identifies this login attempt when polling; valid for 180 seconds.</param>
public sealed record LoginQrCode(string Url, string Key);

public enum LoginQrState
{
    WaitingForScan,

    /// <summary>Scanned; waiting for the confirmation tap on the phone.</summary>
    WaitingForConfirm,
    Expired,

    /// <summary>Confirmed: the session now carries the login cookies.</summary>
    Confirmed,
}

/// <summary>The logged-in account as the navigation bar shows it.</summary>
/// <param name="VipExpiresAt">When the active big-member subscription ends; null without one.</param>
public sealed record AccountProfile(
    long Mid,
    string Name,
    string? FaceUrl,
    int Level,
    bool IsVip,
    DateTimeOffset? VipExpiresAt,
    double Coins,
    double BCoins);

/// <summary>Relation and dynamic counters of the logged-in account.</summary>
public sealed record AccountStat(long Following, long Follower, long DynamicCount);

/// <summary>One page of the watch-later list.</summary>
/// <param name="Count">Number of videos in the whole list.</param>
public sealed record WatchLaterPage(int Count, IReadOnlyList<WatchLaterItem> Items);

/// <summary>A video in the watch-later list.</summary>
/// <param name="ProgressSeconds">Seconds already watched; 0 when unwatched, -1 when watched to the end.</param>
public sealed record WatchLaterItem(
    long Aid,
    string Bvid,
    long Cid,
    string Title,
    string CoverUrl,
    int DurationSeconds,
    DateTimeOffset PublishedAt,
    DateTimeOffset AddedAt,
    int ProgressSeconds,
    VideoOwner Owner,
    VideoCardStat Stat);
