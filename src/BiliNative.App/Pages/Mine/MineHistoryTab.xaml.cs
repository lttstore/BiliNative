using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Mine;

/// <summary>历史记录 tab: the account's watch history, newest first, or the search results within it.</summary>
public sealed partial class MineHistoryTab : UserControl, IMineSearchable
{
    private const int PageSize = 20;

    // Covers top out at 344 DIP wide; 672x378 keeps them sharp up to ~200% scaling.
    private const int CoverWidth = 672;
    private const int CoverHeight = 378;

    private readonly HashSet<long> _deleting = [];
    private string _query = "";

    public MineHistoryTab()
    {
        InitializeComponent();
        Videos.LogName = "history";
        Videos.LoginText = "登录后即可查看历史记录";
        Videos.MenuItems = item => [new BiliMenuItem("删除", () => _ = DeleteAsync(item))];
        Videos.PagerFactory = CreatePager;
    }

    public void Search(string query)
    {
        query = query.Trim();
        if (query == _query)
        {
            return;
        }
        _query = query;
        Videos.EmptyText = query.Length > 0 ? "没有找到相关的历史记录" : null;
        if (IsLoaded)
        {
            Videos.Reload();
        }
    }

    private MineGridPager CreatePager()
    {
        if (_query.Length > 0)
        {
            var keyword = _query;
            var page = 1;
            return async cancellationToken =>
            {
                var result = await App.Bili.Library.SearchHistoryAsync(keyword, page, cancellationToken);
                page++;
                return new MineGridPage(result.Items.Select(ToCardItem).ToList(), !result.HasMore);
            };
        }

        HistoryCursor? cursor = null;
        return async cancellationToken =>
        {
            var result = await App.Bili.Library.GetHistoryAsync(cursor, PageSize, cancellationToken);
            cursor = result.Next;
            return new MineGridPage(result.Items.Select(ToCardItem).ToList(), result.Next is null);
        };
    }

    private static VideoCardItem ToCardItem(HistoryItem item) => new(
        Bvid: item.Bvid,
        Aid: item.Aid,
        Cid: item.Cid,
        Title: item.Title,
        CoverUrl: BiliImageUrl.Resize(item.CoverUrl, CoverWidth, CoverHeight, BiliImageFormat.Jpeg),
        OwnerMid: item.Owner.Mid,
        OwnerName: item.Owner.Name,
        OwnerFace: null,
        PlayCount: 0,
        DanmakuCount: 0,
        DurationSeconds: item.DurationSeconds,
        PubDate: item.ViewedAt,
        BadgeText: WatchProgressBadge.Format(item.ProgressSeconds),
        ShowStats: false);

    private async Task DeleteAsync(VideoCardItem item)
    {
        if (!_deleting.Add(item.Aid))
        {
            return;
        }
        try
        {
            await App.Bili.Library.DeleteHistoryAsync(item.Aid);
            Videos.RemoveCards(card => card.Aid == item.Aid);
            BiliToast.Show(this, "已删除该条历史记录");
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            BiliToast.Show(this, await ApiErrors.FailureMessageAsync(ex, "删除失败，请重试"));
        }
        finally
        {
            _deleting.Remove(item.Aid);
        }
    }
}
