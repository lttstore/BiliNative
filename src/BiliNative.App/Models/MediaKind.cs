using BiliNative.Download;

namespace BiliNative.App.Models;

/// <summary>What a download task fetches: the full video or only its audio track.</summary>
public enum MediaKind
{
    Video,
    AudioOnly,
}

/// <summary>Conversions between the UI kind and the download engine kind.</summary>
public static class MediaKindExtensions
{
    public static DownloadKind ToDownloadKind(this MediaKind kind)
        => kind == MediaKind.AudioOnly ? DownloadKind.AudioOnly : DownloadKind.Video;

    public static MediaKind ToMediaKind(this DownloadKind kind)
        => kind == DownloadKind.AudioOnly ? MediaKind.AudioOnly : MediaKind.Video;
}
