using BiliNative.App.Models;

namespace BiliNative.App.Services;

/// <summary>
/// Outbound actions of the download UI that other parts of the app implement (player window, browser, user space).
/// Raised with the group, task or collection item the user acted on.
/// </summary>
public static class DownloadActions
{
    /// <summary>Play the entry's offline files; for a collection, from its first item.</summary>
    public static event Action<DownloadEntry>? PlayRequested;

    public static event Action<DownloadEntry>? OnlineDetailRequested;

    public static event Action<DownloadEntry>? UpSpaceRequested;

    public static void Play(DownloadEntry entry) => PlayRequested?.Invoke(entry);

    public static void OpenOnlineDetail(DownloadEntry entry) => OnlineDetailRequested?.Invoke(entry);

    public static void OpenUpSpace(DownloadEntry entry) => UpSpaceRequested?.Invoke(entry);
}
