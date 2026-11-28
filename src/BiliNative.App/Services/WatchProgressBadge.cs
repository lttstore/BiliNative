using BiliNative.App.Controls;

namespace BiliNative.App.Services;

/// <summary>The cover badge that tells how far a video was watched.</summary>
internal static class WatchProgressBadge
{
    public const string Watched = "已看完";

    /// <summary>"已看完" for a video watched to the end (-1), "看到 mm:ss" for a partly watched one, null for an unwatched one.</summary>
    public static string? Format(int progressSeconds) => progressSeconds switch
    {
        < 0 => Watched,
        0 => null,
        _ => $"看到 {VideoCard.FormatDuration(progressSeconds)}",
    };
}
