using BiliNative.Network;
using Microsoft.UI.Xaml;

namespace BiliNative.App.Services;

/// <summary>
/// Adds videos to and removes them from the account's watch-later list, remembering what was added during this run
/// so every card of the same video shows the same state. Used from the UI thread.
/// </summary>
internal static class WatchLaterList
{
    private static readonly HashSet<long> s_added = [];
    private static readonly HashSet<long> s_busy = [];

    static WatchLaterList()
    {
        AccountService.Changed += () =>
        {
            if (!AccountService.IsLoggedIn)
            {
                s_added.Clear();
            }
        };
    }

    public static bool Contains(long aid) => s_added.Contains(aid);

    /// <summary>Drops the remembered state of a video that left the list by other means.</summary>
    public static void Forget(long aid) => s_added.Remove(aid);

    /// <summary>Drops the remembered state of every video after the list was emptied.</summary>
    public static void ForgetAll() => s_added.Clear();

    /// <summary>Removes the video from the list; the user must already be logged in.</summary>
    /// <returns>Null on success, otherwise the message to show.</returns>
    public static async Task<string?> RemoveAsync(long aid)
    {
        if (aid <= 0 || !s_busy.Add(aid))
        {
            return "操作过于频繁，请稍后再试";
        }
        try
        {
            await App.Bili.Account.RemoveWatchLaterAsync(aid);
            s_added.Remove(aid);
            return null;
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            return await ApiErrors.FailureMessageAsync(ex, "移除失败，请重试");
        }
        finally
        {
            s_busy.Remove(aid);
        }
    }

    /// <summary>
    /// Adds the video, or removes it when it was added before, asking for a login first when needed.
    /// </summary>
    /// <returns>The message to show, or null when nothing happened (login cancelled, request already running).</returns>
    public static async Task<string?> ToggleAsync(FrameworkElement anchor, long aid)
    {
        if (aid <= 0 || !s_busy.Add(aid))
        {
            return null;
        }
        try
        {
            if (!await AccountService.RequireLoginAsync(anchor))
            {
                return null;
            }
            var remove = s_added.Contains(aid);
            try
            {
                if (remove)
                {
                    await App.Bili.Account.RemoveWatchLaterAsync(aid);
                    s_added.Remove(aid);
                    return "已从稍后再看列表中移除";
                }
                await App.Bili.Account.AddWatchLaterAsync(aid);
                s_added.Add(aid);
                return "已添加至稍后再看";
            }
            catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
            {
                return await ApiErrors.FailureMessageAsync(ex, remove ? "移除失败，请重试" : "添加失败，请重试");
            }
        }
        finally
        {
            s_busy.Remove(aid);
        }
    }
}
