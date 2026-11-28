using BiliNative.Network;
using BiliNative.Network.Models;

namespace BiliNative.App.Services;

/// <summary>
/// The emote packages offered in the comment boxes, loaded once per account and kept for the session. An anonymous
/// session gets the free packages.
/// </summary>
internal static class EmoteCatalog
{
    private static Task<IReadOnlyList<EmotePackage>>? s_packages;
    private static long s_mid;

    /// <summary>Used from the UI thread. A failed load is not kept, so the next call tries again.</summary>
    public static Task<IReadOnlyList<EmotePackage>> GetAsync()
    {
        var mid = AccountService.Profile?.Mid ?? 0;
        if (s_packages is null || s_packages.IsFaulted || s_packages.IsCanceled || s_mid != mid)
        {
            s_mid = mid;
            s_packages = LoadAsync(mid != 0);
        }
        return s_packages;
    }

    public static bool IsRequestFailure(Exception ex) => ex is BiliApiException or HttpRequestException or TaskCanceledException;

    private static async Task<IReadOnlyList<EmotePackage>> LoadAsync(bool loggedIn)
    {
        var packages = await App.Bili.Comments.GetEmotePackagesAsync();
        if (!loggedIn)
        {
            // Without an account every emote is reported as locked; the free packages are shown as they are.
            return packages;
        }
        return packages
            .Select(package => package with { Emotes = package.Emotes.Where(e => !e.IsLocked).ToList() })
            .Where(package => package.Emotes.Count > 0)
            .ToList();
    }
}
