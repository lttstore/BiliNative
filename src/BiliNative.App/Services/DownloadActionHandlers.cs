using BiliNative.App.Models;
using BiliNative.App.Player;

namespace BiliNative.App.Services;

/// <summary>Implements <see cref="DownloadActions"/>: offline playback, the online detail and the uploader's space.</summary>
internal static class DownloadActionHandlers
{
    private static bool s_registered;

    /// <summary>Subscribes the handlers; called once at launch.</summary>
    public static void Register()
    {
        if (s_registered)
        {
            return;
        }
        s_registered = true;
        DownloadActions.PlayRequested += Play;
        DownloadActions.OnlineDetailRequested += OpenOnlineDetail;
        DownloadActions.UpSpaceRequested += OpenUpSpace;
    }

    /// <summary>Plays the exported file of a completed item; a collection starts with its first item.</summary>
    private static void Play(DownloadEntry entry)
    {
        if (FirstItem(entry) is not { } item)
        {
            return;
        }

        // An item without a file still opens offline, so the player reports it as damaged instead of streaming.
        PlayerWindowManager.Open(new PlayerLaunchRequest(item.Bvid, item.Cid, entry.Title, entry.CoverUri)
        {
            LocalFile = item.FilePath ?? string.Empty,
            LocalQuality = item.Quality,
        });
    }

    private static void OpenOnlineDetail(DownloadEntry entry)
    {
        if (string.IsNullOrEmpty(entry.Bvid))
        {
            return;
        }
        PlayerWindowManager.Open(new PlayerLaunchRequest(entry.Bvid, FirstItem(entry)?.Cid ?? 0, entry.Title, entry.CoverUri));
    }

    private static void OpenUpSpace(DownloadEntry entry) => Navigation.SpaceNavigation.Open(entry.UpId);

    private static DownloadTask? FirstItem(DownloadEntry entry) => entry switch
    {
        DownloadTask task => task,
        DownloadGroup group => group.Items.FirstOrDefault(),
        _ => null,
    };
}
